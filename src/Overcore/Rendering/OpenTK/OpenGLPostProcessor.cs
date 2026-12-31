using Overcore.Components;
using Overcore.Core.Logging;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Overcore.Rendering.OpenTK;

internal sealed class OpenGLPostProcessor : IDisposable
{
    private Framebuffer? _bloomTempFbo;
    private Framebuffer? _compositeFbo;

    private readonly ShaderProgram _brightPassShader;
    private readonly ShaderProgram _blurShader;
    private readonly ShaderProgram _compositeShader;
    private readonly ShaderProgram _gtaoShader;
    private readonly ShaderProgram _dofShader;

    private readonly int _quadVao;
    private readonly int _quadVbo;

    // _width/_height are the *scene's* size: every scene-space pass (GTAO, DOF, bright, blur) draws at it, and the
    // render scale moves it. _outputWidth/_outputHeight are the window's, where the composite writes and the blit
    // reads — the one place the two are allowed to differ, and the whole point of the scale.
    private int _width = 1;
    private int _height = 1;
    private int _outputWidth = 1;
    private int _outputHeight = 1;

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

        if (newW == _outputWidth && newH == _outputHeight && _compositeFbo != null)
        {
            return;
        }

        Logger.Info($"[OpenGLPostProcessor] Resizing to {newW}x{newH}");
        _outputWidth = newW;
        _outputHeight = newH;

        // A window resize resets the scene to full resolution; the driver re-applies the render scale on the next
        // frame, from one place, rather than having a scale survive a resize it was not recomputed for.
        _width = newW;
        _height = newH;

        DisposeFramebuffers();
        CreateFramebuffers();
    }

    /// <summary>
    /// Sets the size the scene's own passes draw at — the render scale's other half. The composite and the blit stay
    /// at the window's size, so a lower scale costs the scene sharpness and the interface nothing.
    /// </summary>
    public void SetRenderSize(int width, int height)
    {
        int newW = Math.Max(1, width);
        int newH = Math.Max(1, height);
        if (newW == _width && newH == _height)
        {
            return;
        }

        _width = newW;
        _height = newH;

        // Only the blur's scratch target is sized here: the scene targets are the graph executor's, and the composite
        // is the window's.
        _bloomTempFbo?.Dispose();
        _bloomTempFbo = new FramebufferBuilder(_width, _height)
            .WithHalfSize()
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .WithWrapMode(TextureWrapMode.ClampToEdge)
            .Build("BloomTemp");
    }

    /// <summary>
    /// GTAO-lite (§4.5): hemisphere-sample occlusion over the resolved HDR from the prepass depth and
    /// normals, written to the GTAO target; bloom then extracts from that target. A no-op until the
    /// prepass ran this frame (the driver only calls it then). Target and sources are handles the driver
    /// resolves from the graph — the pooled targets since increment 4's adoption.
    /// </summary>
    public void ApplyGtao(int targetFramebuffer, int sourceTexture, int normalTexture, int depthTexture, float intensity, Matrix4 view, Matrix4 projection)
    {
        if (targetFramebuffer == 0 || sourceTexture == 0 || normalTexture == 0 || depthTexture == 0)
        {
            return;
        }

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, targetFramebuffer);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _gtaoShader.Use();
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, sourceTexture);
        GL.Uniform1(_gtaoShader.GetUniformLocation("tColor"), 0);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, normalTexture);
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

    }

    /// <summary>
    /// Depth of field (§4.5): the prepass-depth gather over the current scene source (GTAO's output when
    /// it ran, else the resolved HDR), written to the DOF target the composite then samples.
    /// </summary>
    public void ApplyDof(int targetFramebuffer, int sourceTexture, int depthTexture, float focusDistance, float aperture, Matrix4 projection)
    {
        if (targetFramebuffer == 0 || sourceTexture == 0 || depthTexture == 0)
        {
            return;
        }

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, targetFramebuffer);
        GL.Viewport(0, 0, _width, _height);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _dofShader.Use();
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, sourceTexture);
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

    }

    /// <summary>Brightpass + blur from <paramref name="sourceTexture"/> into the pooled bloom target
    /// (increment 4 adoption); the blur ping-pongs against the internal temp between iterations and
    /// always lands back in the target.</summary>
    public void RenderBloom(int targetFramebuffer, int targetColorTexture, int sourceTexture)
    {
        if (targetFramebuffer == 0 || _bloomTempFbo == null)
        {
            return;
        }

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);

        PerformBrightPass(targetFramebuffer, sourceTexture);
        PerformBlurPass(targetFramebuffer, targetColorTexture);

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

    public void Composite(UberSettings settings, int sourceTexture, int bloomTexture)
    {
        if (_compositeFbo == null)
        {
            return;
        }

        SetUberSettings(settings, _lutTexture);

        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _compositeFbo.Handle);
        GL.Viewport(0, 0, _outputWidth, _outputHeight);
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _compositeShader.Use();

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, sourceTexture != 0 ? sourceTexture : _whiteTexture);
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
        GL.Uniform1(_compositeShader.GetUniformLocation("vibrance"), settings.Vibrance);
        GL.Uniform1(_compositeShader.GetUniformLocation("sharpness"), settings.Sharpness);
        // UberSettings tints are Numerics vectors; this file's Vector3 is OpenTK's, so read the components directly.
        GL.Uniform3(_compositeShader.GetUniformLocation("shadowTint"),
            settings.ShadowTint?.X ?? 1f, settings.ShadowTint?.Y ?? 1f, settings.ShadowTint?.Z ?? 1f);
        GL.Uniform3(_compositeShader.GetUniformLocation("highlightTint"),
            settings.HighlightTint?.X ?? 1f, settings.HighlightTint?.Y ?? 1f, settings.HighlightTint?.Z ?? 1f);
        GL.Uniform2(_compositeShader.GetUniformLocation("texelSize"),
            1f / Math.Max(1, _outputWidth), 1f / Math.Max(1, _outputHeight));
        DrawQuad();

        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.One, BlendingFactor.One);

        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, bloomTexture != 0 ? bloomTexture : _whiteTexture);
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
        GL.BlitFramebuffer(0, 0, _outputWidth, _outputHeight, 0, 0, _outputWidth, _outputHeight, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
    }

    private void PerformBrightPass(int targetFramebuffer, int sourceTexture)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, targetFramebuffer);
        GL.Viewport(0, 0, Math.Max(1, _width / 2), Math.Max(1, _height / 2));
        GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        _brightPassShader.Use();
        GL.Uniform1(_brightPassShader.GetUniformLocation("threshold"), _uber.BloomThreshold);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, sourceTexture);
        DrawQuad();
    }

    private void PerformBlurPass(int targetFramebuffer, int targetColorTexture)
    {
        bool horizontal = true;
        const int blurIterations = 10;
        int horizontalLoc = _blurShader.GetUniformLocation("horizontal");

        _blurShader.Use();
        GL.Uniform1(_blurShader.GetUniformLocation("image"), 0);

        // Ping-pong slots: 0 is the pooled bloom target, 1 the internal temp. Ten iterations (even)
        // always land the result back in the target.
        int[] framebuffers = [targetFramebuffer, _bloomTempFbo!.Handle];
        int[] textures = [targetColorTexture, _bloomTempFbo.ColorTexture];

        for (int i = 0; i < blurIterations; i++)
        {
            int sourceIdx = horizontal ? 0 : 1;
            int targetIdx = horizontal ? 1 : 0;

            if (i == 0)
            {
                sourceIdx = 0;
            }

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffers[targetIdx]);
            GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            GL.Uniform1(horizontalLoc, horizontal ? 1 : 0);

            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2D, textures[sourceIdx]);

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
        // The scene HDR pair and the bloom output are the executor pool's since increment 4's
        // adoption (the driver binds SceneHdrMsaa for the scene pass, the generic resolve blits
        // into SceneHdr, bloom writes its pooled target). Only the bloom blur's temp half-target
        // and the composite remain owned here.
        _bloomTempFbo = new FramebufferBuilder(_width, _height)
            .WithHalfSize()
            .WithColorFormat(PixelInternalFormat.Rgba16f, PixelType.Float)
            .WithWrapMode(TextureWrapMode.ClampToEdge)
            .Build("BloomTemp");

        _compositeFbo = new FramebufferBuilder(_outputWidth, _outputHeight)
            .WithColorFormat(PixelInternalFormat.Rgba8, PixelType.UnsignedByte)
            .Build("Composite");

        // The §4.4 prepass and §4.5 GTAO/DOF targets are the render graph executor's pooled
        // framebuffers since increment 4's adoption (the driver binds them from graph handles);
        // this processor owns only the scene HDR pair, the bloom ping-pong and the composite.
    }

    private void DisposeFramebuffers()
    {
        _bloomTempFbo?.Dispose();
        _compositeFbo?.Dispose();

        _bloomTempFbo = null;
        _compositeFbo = null;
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