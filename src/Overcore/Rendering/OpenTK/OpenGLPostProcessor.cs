using Overcore.Components;
using Overcore.Core.Logging;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Overcore.Rendering.OpenTK;

internal sealed class OpenGLPostProcessor : IDisposable
{
    private Framebuffer? _msaaFbo;
    private Framebuffer? _resolvedFbo;
    private readonly Framebuffer?[] _bloomFbos = new Framebuffer[2];
    private Framebuffer? _compositeFbo;
    private Framebuffer? _prepassFbo;
    private Framebuffer? _gtaoFbo;
    private Framebuffer? _dofFbo;

    // The graph's source chain, mirrored in hardware (§4.5): GTAO replaces what bloom extracts from,
    // DOF replaces what composite samples. Reset every frame in ResolveMsaa; null means "resolved HDR".
    private Framebuffer? _sceneSourceOverride;
    private Framebuffer? _compositeSourceOverride;

    private readonly ShaderProgram _brightPassShader;
    private readonly ShaderProgram _blurShader;
    private readonly ShaderProgram _compositeShader;
    private readonly ShaderProgram _gtaoShader;
    private readonly ShaderProgram _dofShader;

    private readonly int _quadVao;
    private readonly int _quadVbo;

    private int _width = 1;
    private int _height = 1;

    // This frame's uber settings (§4.5): the bright pass reads its threshold from here, the composite
    // pass reads everything else. _lutTexture is the resolved strip LUT (0 = none; the white placeholder
    // is bound in its place so the sampler always has a defined texture).
    private UberSettings _uber = UberSettings.Default();
    private int _lutTexture;
    private readonly int _whiteTexture;

    public int FinalSceneTexture => _compositeFbo?.ColorTexture ?? 0;

    public int CompositeFramebuffer => _compositeFbo?.Handle ?? 0;

    public OpenGLPostProcessor()
    {
        _brightPassShader = LoadShaderOrThrow("Shaders/post_quad.vert", "Shaders/post_brightpass.frag");
        _blurShader = LoadShaderOrThrow("Shaders/post_quad.vert", "Shaders/post_blur.frag");
        _compositeShader = LoadShaderOrThrow("Shaders/post_quad.vert", "Shaders/post_composite.frag");
        _gtaoShader = LoadShaderOrThrow("Shaders/post_quad.vert", "Shaders/gtao.frag");
        _dofShader = LoadShaderOrThrow("Shaders/post_quad.vert", "Shaders/dof.frag");

        (_quadVao, _quadVbo) = CreateFullscreenQuad();
        CreateFramebuffers();
        _whiteTexture = CreateWhiteTexture();
    }

    private static int CreateWhiteTexture()
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, new byte[] { 255, 255, 255, 255 });
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        return handle;
    }

    private static ShaderProgram LoadShaderOrThrow(string vert, string frag)
    {
        return ShaderProgram.FromFiles(vert, frag)
               ?? throw new InvalidOperationException(
                   ShaderProgram.DescribeLoadFailure($"Failed to load shader: {vert}, {frag}"));
    }

    public void OnResize(int width, int height)
    {
        int newW = Math.Max(1, width);
        int newH = Math.Max(1, height);

        if (newW == _width && newH == _height && _msaaFbo != null)
        {
            return;
        }

        Logger.Info($"[OpenGLPostProcessor] Resizing to {newW}x{newH}");
        _width = newW;
        _height = newH;

        DisposeFramebuffers();
        CreateFramebuffers();
    }

    public void BeginFrame()
    {
        if (_msaaFbo == null)
        {
            return;
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _msaaFbo.Handle);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
    }

    public void ResolveMsaa()
    {
        if (_msaaFbo == null || _resolvedFbo == null)
        {
            return;
        }

        // Each frame's source chain starts at the resolved HDR; the GTAO/DOF handlers rewire it as they run.
        _sceneSourceOverride = null;
        _compositeSourceOverride = null;

        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _msaaFbo.Handle);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _resolvedFbo.Handle);
        GL.BlitFramebuffer(0, 0, _width, _height, 0, 0, _width, _height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
    }

    /// <summary>
    /// Binds the §4.4 prepass target and clears it: mid-grey colour (the encoded zero normal, which GTAO
    /// reads as "no surface") and far depth. The scene renderer draws depth + world normal into it next.
    /// </summary>
    public void BeginPrepass()
    {
        if (_prepassFbo is null)
        {
            return;
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _prepassFbo.Handle);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.5f, 0.5f, 0.5f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
    }

    /// <summary>The prepass world-normal texture (encoded [0,1]), or 0 before the first resize.</summary>
    public int PrepassNormalTexture => _prepassFbo?.ColorTexture ?? 0;

    /// <summary>The prepass sampleable depth texture, or 0 when the framebuffer carries none.</summary>
    public int PrepassDepthTexture => _prepassFbo?.DepthTexture ?? 0;

    /// <summary>
    /// GTAO-lite (§4.5): hemisphere-sample occlusion over the resolved HDR from the prepass depth and
    /// normals, written to the GTAO target; bloom then extracts from that target. A no-op until the
    /// prepass ran this frame (the driver only calls it then).
    /// </summary>
    public void ApplyGtao(float intensity, Matrix4 view, Matrix4 projection)
    {
        if (_resolvedFbo is null || _gtaoFbo is null || _prepassFbo is null || _prepassFbo.DepthTexture is not { } depthTexture)
        {
            return;
        }

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _gtaoFbo.Handle);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _gtaoShader.Use();
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, _resolvedFbo.ColorTexture);
        GL.Uniform1(_gtaoShader.GetUniformLocation("tColor"), 0);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, _prepassFbo.ColorTexture);
        GL.Uniform1(_gtaoShader.GetUniformLocation("tNormal"), 1);
        GL.ActiveTexture(TextureUnit.Texture2);
        GL.BindTexture(TextureTarget.Texture2D, depthTexture);
        GL.Uniform1(_gtaoShader.GetUniformLocation("tDepth"), 2);

        Matrix4 inverseProjection = projection.Inverted();
        GL.UniformMatrix4(_gtaoShader.GetUniformLocation("uProjection"), false, ref projection);
        GL.UniformMatrix4(_gtaoShader.GetUniformLocation("uInvProjection"), false, ref inverseProjection);
        GL.UniformMatrix4(_gtaoShader.GetUniformLocation("uView"), false, ref view);
        GL.Uniform1(_gtaoShader.GetUniformLocation("uIntensity"), intensity);
        GL.Uniform1(_gtaoShader.GetUniformLocation("uRadius"), 0.75f);
        GL.Uniform1(_gtaoShader.GetUniformLocation("uBias"), 0.02f);
        DrawQuad();

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.CullFace);

        _sceneSourceOverride = _gtaoFbo;
    }

    /// <summary>
    /// Depth of field (§4.5): the prepass-depth gather over the current scene source (GTAO's output when
    /// it ran, else the resolved HDR), written to the DOF target the composite then samples.
    /// </summary>
    public void ApplyDof(float focusDistance, float aperture, Matrix4 projection)
    {
        if (_dofFbo is null || _resolvedFbo is null || _prepassFbo?.DepthTexture is not { } depthTexture)
        {
            return;
        }

        Framebuffer source = _sceneSourceOverride ?? _resolvedFbo;

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _dofFbo.Handle);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _dofShader.Use();
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, source.ColorTexture);
        GL.Uniform1(_dofShader.GetUniformLocation("tColor"), 0);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, depthTexture);
        GL.Uniform1(_dofShader.GetUniformLocation("tDepth"), 1);

        Matrix4 inverseProjection = projection.Inverted();
        GL.UniformMatrix4(_dofShader.GetUniformLocation("uInvProjection"), false, ref inverseProjection);
        GL.Uniform1(_dofShader.GetUniformLocation("uFocusDistance"), focusDistance);
        GL.Uniform1(_dofShader.GetUniformLocation("uAperture"), aperture);
        DrawQuad();

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.CullFace);

        _compositeSourceOverride = _dofFbo;
    }

    public void RenderBloom()
    {
        if (_bloomFbos[0] == null)
        {
            return;
        }

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);

        PerformBrightPass();
        PerformBlurPass();

        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.CullFace);
    }

    /// <summary>
    /// Stores this frame's uber settings (§4.5) and resolved strip LUT (0 = none): the bright pass reads
    /// its threshold from here, the composite pass reads everything else. The driver calls this in frame
    /// prep; <see cref="Composite"/> re-stores its own settings argument so either order works.
    /// </summary>
    public void SetUberSettings(UberSettings settings, int lutTexture)
    {
        _uber = settings;
        _lutTexture = lutTexture;
    }

    public void Composite(UberSettings settings)
    {
        if (_compositeFbo == null)
        {
            return;
        }

        SetUberSettings(settings, _lutTexture);

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _compositeFbo.Handle);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _compositeShader.Use();

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, (_compositeSourceOverride ?? _resolvedFbo!).ColorTexture);
        GL.Uniform1(_compositeShader.GetUniformLocation("image"), 0);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, _lutTexture != 0 ? _lutTexture : _whiteTexture);
        GL.Uniform1(_compositeShader.GetUniformLocation("lutTex"), 1);

        GL.Uniform1(_compositeShader.GetUniformLocation("exposure"), settings.Exposure);
        GL.Uniform1(_compositeShader.GetUniformLocation("isBloomPass"), 0);
        GL.Uniform1(_compositeShader.GetUniformLocation("bloomIntensity"), settings.BloomIntensity);
        GL.Uniform1(_compositeShader.GetUniformLocation("tonemapperMode"), (int)settings.Tonemapper);
        GL.Uniform3(_compositeShader.GetUniformLocation("gain"), settings.Gain.X, settings.Gain.Y, settings.Gain.Z);
        GL.Uniform1(_compositeShader.GetUniformLocation("saturation"), settings.Saturation);
        GL.Uniform1(_compositeShader.GetUniformLocation("contrast"), settings.Contrast);
        GL.Uniform1(_compositeShader.GetUniformLocation("lutIntensity"),
            settings.HasLut && _lutTexture != 0 ? settings.LutIntensity : 0f);
        GL.Uniform1(_compositeShader.GetUniformLocation("lutSize"), settings.LutSize);
        GL.Uniform1(_compositeShader.GetUniformLocation("vignetteIntensity"), settings.VignetteIntensity);
        GL.Uniform1(_compositeShader.GetUniformLocation("vignetteSmoothness"), settings.VignetteSmoothness);
        GL.Uniform1(_compositeShader.GetUniformLocation("grainIntensity"), settings.GrainIntensity);
        GL.Uniform1(_compositeShader.GetUniformLocation("grainTime"), settings.GrainTime);
        GL.Uniform1(_compositeShader.GetUniformLocation("chromaAberration"), settings.ChromaticAberration);
        DrawQuad();

        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, _bloomFbos[0]!.ColorTexture);
        GL.Uniform1(_compositeShader.GetUniformLocation("isBloomPass"), 1);
        DrawQuad();

        GL.Disable(EnableCap.Blend);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

        GL.Enable(EnableCap.DepthTest);
        GL.Enable(EnableCap.CullFace);
    }

    public void BlitToScreen()
    {
        if (_compositeFbo == null)
        {
            return;
        }

        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _compositeFbo.Handle);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, 0);
        GL.BlitFramebuffer(0, 0, _width, _height, 0, 0, _width, _height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
    }

    private void PerformBrightPass()
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFbos[0]!.Handle);
        GL.Viewport(0, 0, Math.Max(1, _width / 2), Math.Max(1, _height / 2));
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _brightPassShader.Use();
        GL.Uniform1(_brightPassShader.GetUniformLocation("threshold"), _uber.BloomThreshold);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, (_sceneSourceOverride ?? _resolvedFbo!).ColorTexture);
        DrawQuad();
    }

    private void PerformBlurPass()
    {
        bool horizontal = true;
        const int blurIterations = 10;
        int horizontalLoc = _blurShader.GetUniformLocation("horizontal");

        _blurShader.Use();
        GL.Uniform1(_blurShader.GetUniformLocation("image"), 0);

        for (int i = 0; i < blurIterations; i++)
        {
            int sourceIdx = horizontal ? 0 : 1;
            int targetIdx = horizontal ? 1 : 0;

            if (i == 0)
            {
                sourceIdx = 0;
            }

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFbos[targetIdx]!.Handle);
            GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            GL.Uniform1(horizontalLoc, horizontal ? 1 : 0);

            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2D, _bloomFbos[sourceIdx]!.ColorTexture);

            DrawQuad();
            horizontal = !horizontal;
        }
    }

    private void DrawQuad()
    {
        GL.BindVertexArray(_quadVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 6);
        GL.BindVertexArray(0);
    }

    private void CreateFramebuffers()
    {
        _msaaFbo = new FramebufferBuilder(_width, _height)
            .WithMultisampling(4)
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .WithDepthStencil()
            .Build("MSAA");

        _resolvedFbo = new FramebufferBuilder(_width, _height)
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .Build("Resolved");

        for (int i = 0; i < 2; i++)
        {
            _bloomFbos[i] = new FramebufferBuilder(_width, _height)
                .WithHalfSize()
                .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
                .WithWrapMode(TextureWrapMode.ClampToEdge)
                .Build($"Bloom{i}");
        }

        _compositeFbo = new FramebufferBuilder(_width, _height)
            .WithColorFormat(PixelInternalFormat.Rgba8, PixelType.UnsignedByte)
            .Build("Composite");

        // §4.4 prepass: world normal in RGBA16F colour, sampleable depth beside it. GTAO/DOF targets
        // mirror the resolved HDR's shape — the graph's GtaoOut/DofOut descriptors say the same.
        _prepassFbo = new FramebufferBuilder(_width, _height)
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .WithDepthTexture()
            .WithWrapMode(TextureWrapMode.ClampToEdge)
            .Build("Prepass");

        _gtaoFbo = new FramebufferBuilder(_width, _height)
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .WithWrapMode(TextureWrapMode.ClampToEdge)
            .Build("Gtao");

        _dofFbo = new FramebufferBuilder(_width, _height)
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .WithWrapMode(TextureWrapMode.ClampToEdge)
            .Build("Dof");
    }

    private void DisposeFramebuffers()
    {
        _msaaFbo?.Dispose();
        _resolvedFbo?.Dispose();
        _bloomFbos[0]?.Dispose();
        _bloomFbos[1]?.Dispose();
        _compositeFbo?.Dispose();
        _prepassFbo?.Dispose();
        _gtaoFbo?.Dispose();
        _dofFbo?.Dispose();

        _msaaFbo = null;
        _resolvedFbo = null;
        _bloomFbos[0] = null;
        _bloomFbos[1] = null;
        _compositeFbo = null;
        _prepassFbo = null;
        _gtaoFbo = null;
        _dofFbo = null;
        _sceneSourceOverride = null;
        _compositeSourceOverride = null;
    }

    private static (int vao, int vbo) CreateFullscreenQuad()
    {
        float[] quadVertices = {
            -1.0f,  1.0f,  0.0f, 1.0f,
            -1.0f, -1.0f,  0.0f, 0.0f,
             1.0f, -1.0f,  1.0f, 0.0f,
            -1.0f,  1.0f,  0.0f, 1.0f,
             1.0f, -1.0f,  1.0f, 0.0f,
             1.0f,  1.0f,  1.0f, 1.0f
        };

        int vao = GL.GenVertexArray();
        int vbo = GL.GenBuffer();

        GL.BindVertexArray(vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, sizeof(float) * quadVertices.Length, quadVertices, BufferUsageHint.StaticDraw);

        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, 4 * sizeof(float), 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, 4 * sizeof(float), 2 * sizeof(float));

        GL.BindVertexArray(0);
        return (vao, vbo);
    }

    public void Dispose()
    {
        DisposeFramebuffers();
        _brightPassShader.Dispose();
        _blurShader.Dispose();
        _compositeShader.Dispose();
        _gtaoShader.Dispose();
        _dofShader.Dispose();
        GL.DeleteVertexArray(_quadVao);
        GL.DeleteBuffer(_quadVbo);
        GL.DeleteTexture(_whiteTexture);
    }
}