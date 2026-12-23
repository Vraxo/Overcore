using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore.Core;

/// <summary>
/// Depth of field (§4.5): a single-pass gather over the scene colour driven by the §4.4 prepass depth —
/// the Veldrid twin of the OpenGL postprocessor's <c>dof.frag</c> pass. The circle of confusion grows
/// with distance from the focus plane; twelve ring taps plus the centre average the colour. A cheap
/// gather bleeds foreground over background at silhouettes — the accepted v1 trade.
/// </summary>
public class DofRenderer : IDisposable
{
    /// <summary>Shader uniform block (raw CPU matrices, the transpose convention GtaoRenderer documents).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DofParams
    {
        public Matrix4x4 InvProjection;
        public Vector4 Misc; // focus distance (m), aperture (CoC gain), unused, unused
    }

    private readonly DeviceBuffer _vertexBuffer;
    private Pipeline? _pipeline;
    private readonly ResourceLayout _textureLayout;
    private readonly ResourceLayout _paramsLayout;
    private readonly DeviceBuffer _paramsBuffer;
    private readonly GraphicsDevice _graphicsDevice;
    private readonly Shader _vertexShader;
    private readonly Shader _fragmentShader;
    private readonly Sampler _depthSampler;

    public DofRenderer(GraphicsDevice gd)
    {
        _graphicsDevice = gd;
        ResourceFactory factory = gd.ResourceFactory;

        Vector3[] quadVertices =
        {
            new(-1.0f, -1.0f, 0.0f), new(1.0f, -1.0f, 0.0f),
            new(-1.0f, 1.0f, 0.0f), new(1.0f, 1.0f, 0.0f)
        };

        _vertexBuffer = factory.CreateBuffer(new BufferDescription((uint)(sizeof(float) * 3 * quadVertices.Length), BufferUsage.VertexBuffer));
        gd.UpdateBuffer(_vertexBuffer, 0, quadVertices);

        _textureLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("ColorTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("ColorSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("DepthTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("DepthSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

        _paramsLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params", ResourceKind.UniformBuffer, ShaderStages.Fragment)));

        _paramsBuffer = factory.CreateBuffer(new BufferDescription(80, BufferUsage.UniformBuffer));

        // Depth is compared, never filtered (linear filtering across a silhouette invents depths).
        _depthSampler = factory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Clamp,
            AddressModeV = SamplerAddressMode.Clamp,
            AddressModeW = SamplerAddressMode.Clamp,
            Filter = SamplerFilter.MinNearest_MagNearest_MipPoint
        });

        (_vertexShader, _fragmentShader) = LoadShaders(factory);
    }

    public void SetFramebuffer(Framebuffer targetFramebuffer)
    {
        _pipeline?.Dispose();
        ResourceFactory factory = _graphicsDevice.ResourceFactory;
        var shaderSet = new ShaderSetDescription(
            new[] { new VertexLayoutDescription(new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)) },
            new[] { _vertexShader, _fragmentShader });
        _pipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = DepthStencilStateDescription.Disabled,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, false, false),
            PrimitiveTopology = PrimitiveTopology.TriangleStrip,
            ResourceLayouts = new[] { _textureLayout, _paramsLayout },
            ShaderSet = shaderSet,
            Outputs = targetFramebuffer.OutputDescription
        });
    }

    /// <summary>Gathers the DOF-blurred colour into the framebuffer set above.</summary>
    public void Render(
        CommandList cl,
        TextureView colorView,
        TextureView depthView,
        Matrix4x4 projection,
        float focusDistance,
        float aperture)
    {
        if (_pipeline is null)
        {
            return;
        }

        _ = Matrix4x4.Invert(projection, out Matrix4x4 invProjection);
        var parameters = new DofParams
        {
            InvProjection = invProjection,
            Misc = new Vector4(focusDistance, aperture, 0f, 0f),
        };
        cl.UpdateBuffer(_paramsBuffer, 0, parameters);

        ResourceSet textureSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            _textureLayout, colorView, _graphicsDevice.LinearSampler, depthView, _depthSampler));
        ResourceSet paramsSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            _paramsLayout, _paramsBuffer));

        cl.SetVertexBuffer(0, _vertexBuffer);
        cl.SetPipeline(_pipeline);
        cl.SetGraphicsResourceSet(0, textureSet);
        cl.SetGraphicsResourceSet(1, paramsSet);
        cl.Draw(4, 1, 0, 0);

        textureSet.Dispose();
        paramsSet.Dispose();
    }

    private (Shader, Shader) LoadShaders(ResourceFactory factory)
    {
        const string vertexCode = @"
#version 450
layout(location = 0) in vec3 Position;
layout(location = 0) out vec2 fsin_TexCoord;
void main() {
gl_Position = vec4(Position.xy, 0, 1);
vec2 uv = (Position.xy + vec2(1.0, 1.0)) / 2.0;
uv.y = 1.0 - uv.y; // Flip Y-coordinate
fsin_TexCoord = uv;
}";
        const string fragmentCode = @"
#version 450
layout(location = 0) in vec2 fsin_TexCoord;
layout(location = 0) out vec4 fsout_Color;
layout(set = 0, binding = 0) uniform texture2D ColorTexture;
layout(set = 0, binding = 1) uniform sampler ColorSampler;
layout(set = 0, binding = 2) uniform texture2D DepthTexture;
layout(set = 0, binding = 3) uniform sampler DepthSampler;
layout(set = 1, binding = 0) uniform Params { mat4 InvProjection; vec4 Misc; };
float hash12(vec2 p) {
vec3 p3 = fract(vec3(p.xyx) * 0.1031);
p3 += dot(p3, p3.yzx + 33.33);
return fract((p3.x + p3.y) * p3.z);
}
float linearDistance(vec2 uv) {
float d = texture(sampler2D(DepthTexture, DepthSampler), uv).r;
vec4 clip = vec4(uv * 2.0 - 1.0, d * 2.0 - 1.0, 1.0);
vec4 v = InvProjection * clip;
return -(v.xyz / max(v.w, 1e-6)).z;
}
void main() {
vec2 uv = fsin_TexCoord;
vec3 center = texture(sampler2D(ColorTexture, ColorSampler), uv).rgb;
float z = linearDistance(uv);
float coc = clamp(abs(z - Misc.x) / max(z, 0.1) * Misc.y, 0.0, 1.0);
if (coc <= 0.001) {
fsout_Color = vec4(center, 1.0);
return;
}
float radius = coc * 0.012;
vec3 sum = center;
float jitter = hash12(uv * vec2(1920.0, 1080.0));
const int TAPS = 12;
for (int i = 0; i < TAPS; i++) {
float fi = float(i);
float a = (fi + jitter) * 0.5235988;
float r = radius * (0.35 + 0.65 * fract(fi * 0.7548776662 + jitter));
vec2 suv = uv + vec2(cos(a), sin(a)) * r;
sum += texture(sampler2D(ColorTexture, ColorSampler), suv).rgb;
}
fsout_Color = vec4(sum / float(TAPS + 1), 1.0);
}";
        Shader[] shaders = factory.CreateFromSpirv(
            new ShaderDescription(ShaderStages.Vertex, System.Text.Encoding.UTF8.GetBytes(vertexCode), "main"),
            new ShaderDescription(ShaderStages.Fragment, System.Text.Encoding.UTF8.GetBytes(fragmentCode), "main"));
        return (shaders[0], shaders[1]);
    }

    public void Dispose()
    {
        _pipeline?.Dispose();
        _vertexShader.Dispose();
        _fragmentShader.Dispose();
        _textureLayout.Dispose();
        _paramsLayout.Dispose();
        _paramsBuffer.Dispose();
        _vertexBuffer.Dispose();
        _depthSampler.Dispose();
    }
}
