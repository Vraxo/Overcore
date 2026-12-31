using Overcore.Components;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace Overcore.Rendering.OpenTK;

internal class OpenGLSkyboxRenderer : IDisposable
{
    private readonly ShaderProgram _shader;
    private readonly int _viewLoc;
    private readonly int _projLoc;
    private readonly int _samplerLoc;
    private readonly int _hasSkyboxLoc;
    private readonly int _skyZenithLoc;
    private readonly int _skyHorizonLoc;
    private readonly int _skyGroundLoc;
    private readonly int _proceduralLoc;
    private readonly int _skyUpperLoc;
    private readonly int _skyMiddleLoc;
    private readonly int _sunDirLoc;
    private readonly int _sunTintLoc;
    private readonly int _groundBounceLoc;
    private readonly int _cloudCoverageLoc;
    private readonly int _timeLoc;
    private readonly int _hasCloudsLoc;
    private readonly int _cloudsLoc;
    private readonly int _cameraPosLoc;
    private readonly int _stormLoc;
    private readonly int _stormColorLoc;
    private readonly int _stormCenterLoc;
    private readonly int _whiteTexture;
    private readonly OpenGLMeshRendererData _cubeData;

    /// <summary>The sky above the horizon when a scene has no skybox of its own.</summary>
    public static Vector3 SkyZenith { get; } = new(0.070f, 0.090f, 0.140f);

    /// <summary>The band the horizon sits in when a scene has no skybox of its own.</summary>
    public static Vector3 SkyHorizon { get; } = new(0.200f, 0.205f, 0.220f);

    /// <summary>The sky below the horizon when a scene has no skybox of its own.</summary>
    public static Vector3 SkyGround { get; } = new(0.050f, 0.050f, 0.055f);

    public OpenGLSkyboxRenderer()
    {
        _shader = ShaderProgram.FromFiles("Shaders/skybox.vert", "Shaders/skybox.frag")
                 ?? throw new InvalidOperationException(
                     ShaderProgram.DescribeLoadFailure("Failed to load skybox shaders."));

        _viewLoc = _shader.GetUniformLocation("view");
        _projLoc = _shader.GetUniformLocation("projection");
        _samplerLoc = _shader.GetUniformLocation("skybox");
        _hasSkyboxLoc = _shader.GetUniformLocation("uHasSkybox");
        _skyZenithLoc = _shader.GetUniformLocation("uSkyZenith");
        _skyHorizonLoc = _shader.GetUniformLocation("uSkyHorizon");
        _skyGroundLoc = _shader.GetUniformLocation("uSkyGround");
        _proceduralLoc = _shader.GetUniformLocation("uProcedural");
        _skyUpperLoc = _shader.GetUniformLocation("uSkyUpper");
        _skyMiddleLoc = _shader.GetUniformLocation("uSkyMiddle");
        _sunDirLoc = _shader.GetUniformLocation("uSunDir");
        _sunTintLoc = _shader.GetUniformLocation("uSunTint");
        _groundBounceLoc = _shader.GetUniformLocation("uGroundBounce");
        _cloudCoverageLoc = _shader.GetUniformLocation("uCloudCoverage");
        _timeLoc = _shader.GetUniformLocation("uTime");
        _hasCloudsLoc = _shader.GetUniformLocation("uHasClouds");
        _cloudsLoc = _shader.GetUniformLocation("uClouds");
        _cameraPosLoc = _shader.GetUniformLocation("uCameraPos");
        _stormLoc = _shader.GetUniformLocation("uStorm");
        _stormColorLoc = _shader.GetUniformLocation("uStormColor");
        _stormCenterLoc = _shader.GetUniformLocation("uStormCenter");
        _whiteTexture = OpenGLCustomUniforms.CreateWhiteTexture();

        _cubeData = new OpenGLMeshRendererData(Mesh.CreateCube());
    }

    /// <summary>
    /// Draws the background a scene is seen against: its procedural sky when it has one, else its
    /// skybox, else the engine's own gradient — so the picture behind the scene is never just
    /// whatever the framebuffer was cleared to. The world-space camera position and clock only
    /// feed the procedural branch (cloud drift and the storm ceiling); a cubemap ignores them.
    /// </summary>
    [Obsolete]
    public void Render(Skybox? skybox, Matrix4 view, Matrix4 projection) =>
        Render(skybox, null, null, null, view, projection, 0f, Vector3.Zero);

    public void Render(
        Skybox? skybox,
        ProceduralSky? proceduralSky,
        SceneStorm? storm,
        IResourceManager? resources,
        Matrix4 view,
        Matrix4 projection,
        float time,
        Vector3 cameraPosition)
    {
        GL.DepthFunc(DepthFunction.Lequal);
        GL.CullFace(CullFaceMode.Front);

        _shader.Use();

        // Remove translation from view matrix (skybox stays at origin)
        var skyboxView = view;
        skyboxView.Row3 = new Vector4(0, 0, 0, 1);

        GL.UniformMatrix4(_viewLoc, false, ref skyboxView);
        GL.UniformMatrix4(_projLoc, false, ref projection);

        // A cubemap that only some backends can bind is not a sky either: the gradient is drawn unless the texture
        // is one this renderer can actually sample.
        ITexture? cubeMap = skybox?.CubeMapTexture;

        bool hasSkybox = cubeMap is OpenTKTexture;

        if (hasSkybox)
        {
            ((OpenTKTexture)cubeMap!).Bind(TextureUnit.Texture0);
            GL.Uniform1(_samplerLoc, 0);
        }

        // Both samplers name their units even on the gradient path: uClouds is statically used by the
        // procedural branch, and a sampler left pointing at an incomplete texture invalidates the draw
        // on strict drivers (Mesa reports INVALID_OPERATION for the whole skybox draw).
        GL.Uniform1(_samplerLoc, 0);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, _whiteTexture);
        GL.Uniform1(_cloudsLoc, 1);
        GL.ActiveTexture(TextureUnit.Texture0);

        GL.Uniform1(_hasSkyboxLoc, hasSkybox ? 1 : 0);
        GL.Uniform3(_skyZenithLoc, SkyZenith.X, SkyZenith.Y, SkyZenith.Z);
        GL.Uniform3(_skyHorizonLoc, SkyHorizon.X, SkyHorizon.Y, SkyHorizon.Z);
        GL.Uniform3(_skyGroundLoc, SkyGround.X, SkyGround.Y, SkyGround.Z);

        bool procedural = proceduralSky is not null && proceduralSky.Enabled && !hasSkybox;
        GL.Uniform1(_proceduralLoc, procedural ? 1 : 0);
        if (procedural)
        {
            ProceduralSky sky = proceduralSky!;
            Vector3 sunDir = Vector3.Normalize(sky.SunDirection);
            GL.Uniform3(_skyZenithLoc, sky.Zenith.X, sky.Zenith.Y, sky.Zenith.Z);
            GL.Uniform3(_skyHorizonLoc, sky.Haze.X, sky.Haze.Y, sky.Haze.Z);
            GL.Uniform3(_skyUpperLoc, sky.Upper.X, sky.Upper.Y, sky.Upper.Z);
            GL.Uniform3(_skyMiddleLoc, sky.Middle.X, sky.Middle.Y, sky.Middle.Z);
            GL.Uniform3(_sunDirLoc, sunDir.X, sunDir.Y, sunDir.Z);
            GL.Uniform3(_sunTintLoc, sky.SunTint.X, sky.SunTint.Y, sky.SunTint.Z);
            GL.Uniform3(_groundBounceLoc, sky.Ground.X, sky.Ground.Y, sky.Ground.Z);
            GL.Uniform1(_cloudCoverageLoc, sky.CloudCoverage);
            GL.Uniform1(_timeLoc, time);
            GL.Uniform3(_cameraPosLoc, cameraPosition.X, cameraPosition.Y, cameraPosition.Z);

            ITexture? clouds = !string.IsNullOrWhiteSpace(sky.CloudTextureName)
                ? resources?.GetTexture(sky.CloudTextureName, TextureColorSpace.Linear)
                : null;
            if (clouds is OpenTKTexture cloudTexture)
            {
                cloudTexture.Bind(TextureUnit.Texture1);
                GL.Uniform1(_cloudsLoc, 1);
                GL.Uniform1(_hasCloudsLoc, 1);
            }
            else
            {
                GL.ActiveTexture(TextureUnit.Texture1);
                GL.BindTexture(TextureTarget.Texture2D, _whiteTexture);
                GL.Uniform1(_cloudsLoc, 1);
                GL.Uniform1(_hasCloudsLoc, 0);
            }

            if (storm is { IsActive: true })
            {
                GL.Uniform4(_stormLoc, storm.EyeRadius, storm.Density, storm.MaxHaze, time);
                GL.Uniform3(_stormColorLoc, storm.Color.X, storm.Color.Y, storm.Color.Z);
                GL.Uniform2(_stormCenterLoc, storm.Center.X, storm.Center.Y);
            }
            else
            {
                GL.Uniform4(_stormLoc, 0f, 0f, 0f, time);
            }
        }

        GL.BindVertexArray(_cubeData.VaoHandle);
        GL.DrawElements(PrimitiveType.Triangles, _cubeData.IndexCount, DrawElementsType.UnsignedInt, 0);

        GL.BindVertexArray(0);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(TextureUnit.Texture0);

        // Restore default state
        GL.CullFace(CullFaceMode.Back);
        GL.DepthFunc(DepthFunction.Less);
    }

    public void Dispose()
    {
        _shader?.Dispose();
        _cubeData?.Dispose();
    }
}
