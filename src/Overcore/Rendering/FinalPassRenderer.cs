using Overcore.Components;
using System.Numerics;
using System.Runtime.InteropServices;
using Veldrid;
using Veldrid.SPIRV;
namespace Overcore.Core;

public class FinalPassRenderer : IDisposable
{
    /// <summary>
    /// The composite shader's uniform block (§4.5): twenty-six floats in declaration order — scalars pack
    /// sequentially under std140, so the C# layout and the GLSL block stay byte-identical. The bloom
    /// additive pass reuses the same block with <see cref="IsMainPass"/> 0 (passthrough × bloom intensity).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct UberParams
    {
        public float Exposure, IsMainPass, TonemapperMode, BloomIntensity;
        public float GainR, GainG, GainB, Saturation;
        public float Contrast, LutIntensity, LutSize, VignetteIntensity;
        public float VignetteSmoothness, GrainIntensity, GrainTime, ChromaAberration;
        public float Vibrance, Sharpness;
        public float ShadowTintR, ShadowTintG, ShadowTintB;
        public float HighlightTintR, HighlightTintG, HighlightTintB;
        public float TexelSizeX, TexelSizeY;

        public static UberParams FromSettings(UberSettings settings, bool isMainPass, float texelSizeX = 0f, float texelSizeY = 0f) => new()
        {
            Exposure = settings.Exposure,
            IsMainPass = isMainPass ? 1f : 0f,
            TonemapperMode = (float)settings.Tonemapper,
            BloomIntensity = settings.BloomIntensity,
            GainR = settings.Gain.X,
            GainG = settings.Gain.Y,
            GainB = settings.Gain.Z,
            Saturation = settings.Saturation,
            Contrast = settings.Contrast,
            LutIntensity = settings.LutIntensity,
            LutSize = settings.LutSize,
            VignetteIntensity = settings.VignetteIntensity,
            VignetteSmoothness = settings.VignetteSmoothness,
            GrainIntensity = settings.GrainIntensity,
            GrainTime = settings.GrainTime,
            ChromaAberration = settings.ChromaticAberration,
            Vibrance = settings.Vibrance,
            Sharpness = settings.Sharpness,
            ShadowTintR = settings.ShadowTint?.X ?? 1f,
            ShadowTintG = settings.ShadowTint?.Y ?? 1f,
            ShadowTintB = settings.ShadowTint?.Z ?? 1f,
            HighlightTintR = settings.HighlightTint?.X ?? 1f,
            HighlightTintG = settings.HighlightTint?.Y ?? 1f,
            HighlightTintB = settings.HighlightTint?.Z ?? 1f,
            TexelSizeX = texelSizeX,
            TexelSizeY = texelSizeY,
        };
    }

    private readonly DeviceBuffer _vertexBuffer;
    private Pipeline _pipeline;
    private Pipeline _bloomPipeline;
    private readonly ResourceLayout _textureLayout;
    private readonly ResourceLayout _paramsLayout;
    private readonly DeviceBuffer _paramsBuffer;
    private readonly GraphicsDevice _graphicsDevice;
    private readonly Shader _vertexShader;
    private readonly Shader _fragmentShader;
    private readonly Sampler _clampSampler;
    public FinalPassRenderer(GraphicsDevice gd)
    {
        _graphicsDevice = gd;
        ResourceFactory factory = gd.ResourceFactory;
        Vector3[] quadVertices =
        {
            new(-1.0f, -1.0f, 0.0f), new(1.0f, -1.0f, 0.0f),
            new(-1.0f, 1.0f, 0.0f), new(1.0f, 1.0f, 0.0f)
        };
        _vertexBuffer = factory.CreateBuffer(new Veldrid.BufferDescription((uint)(sizeof(float) * 3 * quadVertices.Length), BufferUsage.VertexBuffer));
        gd.UpdateBuffer(_vertexBuffer, 0, quadVertices);
        _textureLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("SourceTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("SourceSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LutTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LutSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        _paramsLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Params", ResourceKind.UniformBuffer, ShaderStages.Fragment)));
        _paramsBuffer = factory.CreateBuffer(new BufferDescription(128, BufferUsage.UniformBuffer));
        _clampSampler = factory.CreateSampler(new SamplerDescription
        {
            AddressModeU = SamplerAddressMode.Clamp,
            AddressModeV = SamplerAddressMode.Clamp,
            AddressModeW = SamplerAddressMode.Clamp,
            Filter = SamplerFilter.MinLinear_MagLinear_MipPoint
        });
        (_vertexShader, _fragmentShader) = LoadShaders(factory);
    }
    public void SetFramebuffer(Framebuffer targetFramebuffer)
    {
        _pipeline?.Dispose();
        _bloomPipeline?.Dispose();
        ResourceFactory factory = _graphicsDevice.ResourceFactory;
        var shaderSet = new ShaderSetDescription(
            new[] { new VertexLayoutDescription(new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3)) },
            new[] { _vertexShader, _fragmentShader });
        // Standard pipeline for the main scene pass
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
        // Additive blend pipeline for the bloom pass
        _bloomPipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleAdditiveBlend,
            DepthStencilState = DepthStencilStateDescription.Disabled,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, false, false),
            PrimitiveTopology = PrimitiveTopology.TriangleStrip,
            ResourceLayouts = new[] { _textureLayout, _paramsLayout },
            ShaderSet = shaderSet,
            Outputs = targetFramebuffer.OutputDescription
        });
    }
    /// <summary>
    /// The uber composite (§4.5): exposure → tonemapper → grading (LUT + saturation/contrast/gain) →
    /// vignette/grain/CA → encode (the target is LDR; the swapchain carries display-referred values).
    /// </summary>
    /// <param name="lutView">Resolved strip-LUT view, or null for none — the source view is then bound in
    /// the LUT slot with the intensity zeroed, so the slot is always validly bound and never sampled.</param>
    public void Render(CommandList cl, TextureView sourceView, UberSettings settings, TextureView? lutView)
    {
        UberSettings effective = lutView is null ? settings with { LutIntensity = 0f } : settings;
        cl.UpdateBuffer(_paramsBuffer, 0, UberParams.FromSettings(effective, isMainPass: true,
            1f / Math.Max(1, (int)sourceView.Target.Width), 1f / Math.Max(1, (int)sourceView.Target.Height))); // IsMainPass=1
        ResourceSet textureSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            _textureLayout, sourceView, _graphicsDevice.LinearSampler, lutView ?? sourceView, _clampSampler)); // Main scene can wrap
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
    public void RenderBloom(CommandList cl, TextureView bloomView, TextureView? lutView)
    {
        cl.UpdateBuffer(_paramsBuffer, 0, new UberParams { IsMainPass = 0f, BloomIntensity = 1f }); // IsMainPass=0: bloom pass
        ResourceSet textureSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            _textureLayout, bloomView, _clampSampler, lutView ?? bloomView, _clampSampler)); // Bloom must clamp
        ResourceSet paramsSet = _graphicsDevice.ResourceFactory.CreateResourceSet(new ResourceSetDescription(
            _paramsLayout, _paramsBuffer));
        cl.SetVertexBuffer(0, _vertexBuffer);
        cl.SetPipeline(_bloomPipeline);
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
layout(set = 0, binding = 0) uniform texture2D SourceTexture;
layout(set = 0, binding = 1) uniform sampler SourceSampler;
layout(set = 0, binding = 2) uniform texture2D LutTexture;
layout(set = 0, binding = 3) uniform sampler LutSampler;
layout(set = 1, binding = 0) uniform Params {
float Exposure; float IsMainPass; float TonemapperMode; float BloomIntensity;
float GainR; float GainG; float GainB; float Saturation;
float Contrast; float LutIntensity; float LutSize; float VignetteIntensity;
float VignetteSmoothness; float GrainIntensity; float GrainTime; float ChromaAberration;
float Vibrance; float Sharpness;
float ShadowTintR; float ShadowTintG; float ShadowTintB;
float HighlightTintR; float HighlightTintG; float HighlightTintB;
float TexelSizeX; float TexelSizeY;
};
vec3 tonemap_reinhard(vec3 color) {
return color / (color + vec3(1.0));
}
vec3 tonemap_aces(vec3 color) {
return clamp((color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14), vec3(0.0), vec3(1.0));
}
vec3 tonemap_agx(vec3 color) {
vec3 x = clamp((log2(color + vec3(1e-6)) + 10.0) / 16.4, vec3(0.0), vec3(1.0));
return x * x * x * (x * (x * 6.0 - 15.0) + 10.0);
}
vec3 tonemap(vec3 color) {
if (TonemapperMode > 0.5 && TonemapperMode < 1.5) return tonemap_aces(color);
if (TonemapperMode > 1.5 && TonemapperMode < 2.5) return tonemap_agx(color);
if (TonemapperMode > 2.5) return clamp(color, vec3(0.0), vec3(1.0));
return tonemap_reinhard(color);
}
vec3 apply_lut(texture2D lutTex, sampler lutSamp, vec3 color, float size) {
vec3 c = clamp(color, vec3(0.0), vec3(1.0));
float maxCoord = size - 1.0;
float b = c.b * maxCoord;
float b0 = floor(b);
float b1 = min(b0 + 1.0, maxCoord);
float f = b - b0;
float denom = size * size;
vec2 uv0 = vec2((b0 + 0.5 + c.r * maxCoord) / denom, (c.g * maxCoord + 0.5) / size);
vec2 uv1 = vec2((b1 + 0.5 + c.r * maxCoord) / denom, (c.g * maxCoord + 0.5) / size);
return mix(texture(sampler2D(lutTex, lutSamp), uv0).rgb, texture(sampler2D(lutTex, lutSamp), uv1).rgb, f);
}
float lumaOf(vec3 c) {
return dot(min(c, vec3(4.0)), vec3(0.2126, 0.7152, 0.0722));
}
vec3 sharpenCas(vec3 center, vec2 uv) {
vec3 n = texture(sampler2D(SourceTexture, SourceSampler), uv + vec2(0.0, TexelSizeY)).rgb;
vec3 s = texture(sampler2D(SourceTexture, SourceSampler), uv - vec2(0.0, TexelSizeY)).rgb;
vec3 e = texture(sampler2D(SourceTexture, SourceSampler), uv + vec2(TexelSizeX, 0.0)).rgb;
vec3 w = texture(sampler2D(SourceTexture, SourceSampler), uv - vec2(TexelSizeX, 0.0)).rgb;
float c = lumaOf(center), a = lumaOf(n), b = lumaOf(s), d = lumaOf(e), f = lumaOf(w);
float lo = min(c, min(min(a, b), min(d, f))), hi = max(c, max(max(a, b), max(d, f)));
float amount = Sharpness * sqrt(clamp(1.0 - (hi - lo) / max(hi + lo, 1e-4), 0.0, 1.0));
float sharp = c + (c * 4.0 - a - b - d - f) * amount * 0.25;
sharp = clamp(sharp, lo * 0.92, hi * 1.08);
return center * (sharp / max(c, 1e-4));
}
float hash12(vec2 p) {
vec3 p3 = fract(vec3(p.xyx) * 0.1031);
p3 += dot(p3, p3.yzx + 33.33);
return fract((p3.x + p3.y) * p3.z);
}
void main() {
vec2 uv = fsin_TexCoord;
vec3 color;
if (IsMainPass < 0.5) {
color = texture(sampler2D(SourceTexture, SourceSampler), uv).rgb * BloomIntensity;
fsout_Color = vec4(color, 1.0);
return;
}
color = texture(sampler2D(SourceTexture, SourceSampler), uv).rgb;
if (Sharpness > 0.0 && TexelSizeX > 0.0) {
color = sharpenCas(color, uv);
}
if (ChromaAberration > 0.0) {
vec2 offset = (uv - vec2(0.5)) * ChromaAberration;
color.r = texture(sampler2D(SourceTexture, SourceSampler), uv + offset).r;
color.b = texture(sampler2D(SourceTexture, SourceSampler), uv - offset).b;
}
color *= Exposure;
color = tonemap(color);
float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
color = mix(vec3(luma), color, Saturation);
color = (color - vec3(0.5)) * Contrast + vec3(0.5);
color *= vec3(GainR, GainG, GainB);
{
float gradedLuma = dot(color, vec3(0.2126, 0.7152, 0.0722));
float satAmt = max(color.r, max(color.g, color.b)) - min(color.r, min(color.g, color.b));
color = mix(vec3(gradedLuma), color, 1.0 + Vibrance * (1.0 - clamp(satAmt, 0.0, 1.0)));
color *= mix(vec3(ShadowTintR, ShadowTintG, ShadowTintB), vec3(HighlightTintR, HighlightTintG, HighlightTintB), smoothstep(0.08, 0.75, gradedLuma));
}
if (LutIntensity > 0.0) {
color = mix(color, apply_lut(LutTexture, LutSampler, color, LutSize), LutIntensity);
}
if (VignetteIntensity > 0.0) {
float dist = length(uv - vec2(0.5)) * 1.4142135;
float start = 1.0 - VignetteSmoothness * 0.6;
float v = smoothstep(start, 1.0, dist);
color *= 1.0 - VignetteIntensity * v;
}
if (GrainIntensity > 0.0) {
float n = hash12(uv * vec2(1920.0, 1080.0) + vec2(GrainTime * 61.7));
color += (n - 0.5) * GrainIntensity;
}
color = pow(max(color, vec3(0.0)), vec3(1.0 / 2.2));
fsout_Color = vec4(color, 1.0);
}";
        Shader[] shaders = factory.CreateFromSpirv(
            new ShaderDescription(ShaderStages.Vertex, System.Text.Encoding.UTF8.GetBytes(vertexCode), "main"),
            new ShaderDescription(ShaderStages.Fragment, System.Text.Encoding.UTF8.GetBytes(fragmentCode), "main"));
        return (shaders[0], shaders[1]);
    }
    public void Dispose()
    {
        _pipeline?.Dispose();
        _bloomPipeline?.Dispose();
        _vertexShader.Dispose();
        _fragmentShader.Dispose();
        _textureLayout.Dispose();
        _paramsLayout.Dispose();
        _paramsBuffer.Dispose();
        _vertexBuffer.Dispose();
        _clampSampler.Dispose();
    }
}