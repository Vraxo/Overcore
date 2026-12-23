using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore.Core;

/// <summary>
/// GTAO-lite (§4.5): hemisphere-sample screen-space AO over the resolved HDR, reading the §4.4 prepass
/// depth + world normals — the Veldrid twin of the OpenGL postprocessor's <c>gtao.frag</c> pass. Twelve
/// deterministic samples per pixel (golden-angle spiral, per-pixel jitter), range-checked against the
/// centre pixel so distant geometry cannot occlude through walls. The full multi-slice horizon
/// formulation is future work; this is the honest lite approximation.
/// </summary>
public class GtaoRenderer : IDisposable
{
    /// <summary>Shader uniform block: CPU matrices upload raw (row-major memory read as column-major is
    /// the transpose, which is exactly the column-vector form the shader's maths uses — the same
    /// convention the scene MVP buffer relies on).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GtaoParams
    {
        public Matrix4x4 Projection;
        public Matrix4x4 InvProjection;
        public Matrix4x4 View;
        public Vector4 Misc; // intensity, radius (m), bias (m), unused
    }

    private readonly DeviceBuffer _vertexBuffer;
    private Pipeline? _pipeline;
    private readonly ResourceLayout _textureLayout;
    private readonly ResourceLayout _paramsLayout;
    private readonly DeviceBuffer _paramsBuffer;
    private readonly GraphicsDevice _graphicsDevice;
    private readonly Shader _vertexShader;
    private readonly Shader _fragmentShader;
    private readonly Sampler _clampSampler;
    private readonly Sampler _depthSampler;

    public GtaoRenderer(GraphicsDevice gd)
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
            new ResourceLayoutElementDescription("NormalTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("NormalSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("DepthTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("DepthSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

        _paramsLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params", ResourceKind.UniformBuffer, ShaderStages.Fragment)));

        _paramsBuffer = factory.CreateBuffer(new BufferDescription(208, BufferUsage.UniformBuffer));

        _clampSampler = factory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Clamp,
            AddressModeV = SamplerAddressMode.Clamp,
            AddressModeW = SamplerAddressMode.Clamp,
            Filter = SamplerFilter.MinLinear_MagLinear_MipPoint
        });

        // Depth is compared, never filtered: linear filtering across a silhouette invents depths no
        // surface has.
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

    /// <summary>Multiplies the resolved HDR by sampled occlusion into the framebuffer set above.</summary>
    public void Render(
        CommandList cl,
        TextureView colorView,
        TextureView normalView,
        TextureView depthView,
        Matrix4x4 view,
        Matrix4x4 projection,
        float intensity)
    {
        if (_pipeline is null)
        {
            return;
        }

        _ = Matrix4x4.Invert(projection, out Matrix4x4 invProjection);
        var parameters = new GtaoParams
        {
            Projection = projection,
            InvProjection = invProjection,
            View = view,
            Misc = new Vector4(intensity, 0.75f, 0.02f, 0f),
        };
        cl.UpdateBuffer(_paramsBuffer, 0, parameters);

        ResourceSet textureSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            _textureLayout, colorView, _graphicsDevice.LinearSampler, normalView, _clampSampler, depthView, _depthSampler));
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
layout(set = 0, binding = 2) uniform texture2D NormalTexture;
layout(set = 0, binding = 3) uniform sampler NormalSampler;
layout(set = 0, binding = 4) uniform texture2D DepthTexture;
layout(set = 0, binding = 5) uniform sampler DepthSampler;
layout(set = 1, binding = 0) uniform Params { mat4 Projection; mat4 InvProjection; mat4 View; vec4 Misc; };
float hash12(vec2 p) {
vec3 p3 = fract(vec3(p.xyx) * 0.1031);
p3 += dot(p3, p3.yzx + 33.33);
return fract((p3.x + p3.y) * p3.z);
}
float sampleDepth(vec2 uv) {
return texture(sampler2D(DepthTexture, DepthSampler), uv).r;
}
vec3 viewPositionAt(vec2 uv) {
float d = sampleDepth(uv);
vec4 clip = vec4(uv * 2.0 - 1.0, d * 2.0 - 1.0, 1.0);
vec4 v = InvProjection * clip;
return v.xyz / max(v.w, 1e-6);
}
void main() {
vec2 uv = fsin_TexCoord;
vec3 color = texture(sampler2D(ColorTexture, ColorSampler), uv).rgb;
float centerDepth = sampleDepth(uv);
vec3 worldNormal = texture(sampler2D(NormalTexture, NormalSampler), uv).rgb * 2.0 - 1.0;
if (centerDepth >= 0.99999 || dot(worldNormal, worldNormal) < 0.01) {
fsout_Color = vec4(color, 1.0);
return;
}
vec3 viewPos = viewPositionAt(uv);
vec3 n = normalize((View * vec4(normalize(worldNormal), 0.0)).xyz);
vec3 tangent = normalize(cross(n, abs(n.z) < 0.99 ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0)));
vec3 bitangent = cross(n, tangent);
float radius = Misc.y;
float bias = Misc.z;
float jitter = hash12(uv * vec2(1920.0, 1080.0));
float occlusion = 0.0;
const int SAMPLES = 12;
for (int i = 0; i < SAMPLES; i++) {
float fi = float(i);
float angle = (fi + jitter) * 2.399963;
float r = sqrt((fi + 0.5) / float(SAMPLES));
float z = fract(fi * 0.7548776662 + jitter);
vec3 dirTangent = vec3(cos(angle) * r, sin(angle) * r, 0.35 + 0.65 * z);
vec3 sampleViewPos = viewPos + (tangent * dirTangent.x + bitangent * dirTangent.y + n * dirTangent.z) * radius * (0.3 + 0.7 * z);
vec4 clip = Projection * vec4(sampleViewPos, 1.0);
if (clip.w <= 0.0) continue;
vec2 suv = clip.xy / clip.w * 0.5 + 0.5;
if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;
vec3 sampledPos = viewPositionAt(suv);
float rangeCheck = smoothstep(1.0, 0.0, distance(viewPos, sampledPos) / radius);
occlusion += (sampledPos.z > sampleViewPos.z + bias ? 1.0 : 0.0) * rangeCheck;
}
float ao = 1.0 - Misc.x * (occlusion / float(SAMPLES));
fsout_Color = vec4(color * ao, 1.0);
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
        _clampSampler.Dispose();
        _depthSampler.Dispose();
    }
}
