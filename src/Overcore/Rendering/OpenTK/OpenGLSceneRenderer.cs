using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Lighting;
using Overcore.Rendering.Shadows;
using Overcore.Rendering;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Overcore.Rendering.OpenTK;

internal class OpenGLSceneRenderer : IDisposable
{
    internal readonly record struct TransparentDraw(float ViewDepth, GameObject GameObject, MeshRenderer Renderer, MeshSubmesh Submesh);

    /// <summary>
    /// The Forward+ light table's unit (table, tile table and tile lists in one texture). Texture16 is the first
    /// unit past the sixteen every other sampler already owns; where a driver exposes no seventeenth image unit
    /// the texture is not created and the receivers' tile loops stay empty.
    /// </summary>
    internal const TextureUnit TiledLightTextureUnit = TextureUnit.Texture16;

    /// <summary>The cascade array's length in the shader, which GLSL 330 requires to be a literal.</summary>
    internal const int MaxShadowCascades = 4;

    /// <summary>The bone palette's unit. Away from 0, which the material's diffuse texture owns.</summary>
    internal const TextureUnit BoneTextureUnit = TextureUnit.Texture1;

    /// <summary>
    /// The shadow map's unit. Beside the other two rather than inside <c>Program</c>, because the outer class binds and
    /// unbinds it as well as the program that samples it.
    /// </summary>
    internal const TextureUnit ShadowMapTextureUnit = TextureUnit.Texture2;
    internal const TextureUnit IrradianceTextureUnit = TextureUnit.Texture8;
    internal const TextureUnit PrefilteredTextureUnit = TextureUnit.Texture9;
    internal const TextureUnit BrdfLutTextureUnit = TextureUnit.Texture10;

    /// <summary>
    /// The local shadow matrix data's unit. Texture 6 was the first one no receiver sampler used: material maps own
    /// 0, 3, 4, 5 and 7, the environment maps own 8 through 15, and the bone palette and shadow maps own 1 and 2.
    /// </summary>
    internal const TextureUnit LocalShadowMatrixTextureUnit = TextureUnit.Texture6;

    internal const TextureUnit LocalShadowTextureUnit = TextureUnit.Texture11;
    internal const TextureUnit GlobalIrradianceTextureUnit = TextureUnit.Texture12;
    internal const TextureUnit GlobalPrefilteredTextureUnit = TextureUnit.Texture13;
    internal const TextureUnit SecondaryIrradianceTextureUnit = TextureUnit.Texture14;
    internal const TextureUnit SecondaryPrefilteredTextureUnit = TextureUnit.Texture15;

    /// <summary>
    /// What a sampler uniform takes for a unit: 8 for <c>TextureUnit.Texture8</c>. The enum's own value is
    /// <c>GL_TEXTURE8</c> (0x84C8), which a driver may refuse for a sampler, leaving it on unit 0.
    /// </summary>
    internal static int SamplerIndex(TextureUnit unit) => unit - TextureUnit.Texture0;
    internal readonly int _brdfLutHandle;
    internal readonly OpenGLLocalShadowMatrixTexture _localShadowMatrixTexture;
    internal readonly OpenGLTiledLightTexture _tiledLightTexture;
    internal readonly float[] _localShadowMatrixData = new float[LocalShadowMatrixData.FloatCount];
    internal List<GameObject> _frameObjects = [];

    /// <summary>
    /// The colour pass's draw counts, accumulated as it draws and published to
    /// <see cref="RenderDiagnostics.LastFrame"/> when it finishes. Reset at the top of the pass, so a frame that
    /// throws publishes the previous frame's counts rather than a half-counted one.
    /// </summary>
    internal FrameCounters Counters;

    /// <summary>
    /// Counts one draw of <paramref name="indexCount"/> indices over <paramref name="instances"/> instances.
    /// </summary>
    internal void CountDraw(int indexCount, int instances = 1) =>
        Counters = Counters.Plus(Math.Max(indexCount, 0) / 3, instances);

    /// <summary>
    /// The scene's probe clouds, snapshotted per frame and memoised per object (docs/light-probes.md). Owned by
    /// the renderer because it lives as long as the frame does: the pass asks it at every draw, and a scene with
    /// no probes makes it answer null, which leaves every shader on the flat ambient path.
    /// </summary>
    internal SceneProbeSampler Probes { get; } = new();
    internal ViewCuller _culler = ViewCuller.Everything;
    internal ITexture? _globalEnvironment;

    /// <summary>
    /// One shader program and the uniform locations that belong to it. Locations are indices into a <em>specific</em>
    /// program, so the static and skinning programs each need their own set: sharing one cache would upload the view
    /// matrix to whatever the other program happens to keep at that index.
    /// </summary>

    internal readonly OpenGLSceneProgram _static;

    /// <summary>The static program's instanced twin (render-list runs), reading per-instance attributes.</summary>
    internal readonly OpenGLSceneProgram _staticInstanced;
    internal readonly OpenGLSceneProgram _skinned;
    internal readonly int _boneTextureLocation;

    /// <summary>
    /// A §4.4 prepass program with its cached uniform locations. Raw <see cref="ShaderProgram"/>s, not
    /// <see cref="OpenGLSceneProgram"/>s: the prepass uploads only model/view/projection (and the bone
    /// palette unit for the skinning twin) — anything else it might set does not exist in these programs.
    /// Null when the prepass stage failed to build; <see cref="RenderPrepass"/> then reports false.
    /// </summary>
    internal readonly record struct PrepassProgram(ShaderProgram Program, int Model, int View, int Projection, int BoneTexture);

    internal readonly PrepassProgram? _prepass;
    internal readonly PrepassProgram? _prepassInstanced;
    internal readonly PrepassProgram? _prepassSkinned;

    /// <summary>The same two programs with a material's custom shader compiled into them.</summary>
    internal readonly OpenGLShaderVariantCache<OpenGLSceneVariant> _staticVariants;
    internal readonly OpenGLShaderVariantCache<OpenGLSceneVariant> _skinnedVariants;

    /// <summary>The instanced twin's custom-shader variants, for script instances (§8 increment 6).</summary>
    internal readonly OpenGLShaderVariantCache<OpenGLSceneVariant> _staticInstancedVariants;
    internal readonly int _whiteTexture;
    internal OpenGLSceneFrame? _frame;
    internal long _frameNumber;

    internal OpenGLSceneRendererMeshData MeshData { get; }
    internal OpenGLSceneRendererRenderPass RenderPass { get; }

    public OpenGLSceneRenderer()
    {
        _static = new OpenGLSceneProgram("Shaders/scene.vert", "Shaders/scene.frag", "scene");
        _staticInstanced = OpenGLSceneProgram.CreateInstanced("Shaders/scene.vert", "Shaders/scene.frag");

        // The skinning program: the same lighting, with the bone palette applied in the vertex stage. A second program
        // rather than a branch, because the branch would cost every static vertex a texture fetch it never uses.
        _skinned = new OpenGLSceneProgram("Shaders/skin.vert", "Shaders/skin.frag", "skinning");
        _boneTextureLocation = _skinned.Location("uBoneTexture");
        _prepass = CreatePrepass("Shaders/scene.vert", "Shaders/prepass.frag", instanced: false);
        _prepassInstanced = CreatePrepass("Shaders/scene.vert", "Shaders/prepass.frag", instanced: true);
        _prepassSkinned = CreatePrepass("Shaders/skin.vert", "Shaders/prepass.frag", instanced: false);
        _brdfLutHandle = CreateBrdfLut();
        _localShadowMatrixTexture = new OpenGLLocalShadowMatrixTexture(LocalShadowMatrixTextureUnit);
        _tiledLightTexture = new OpenGLTiledLightTexture(TiledLightTextureUnit);
        _staticVariants = new(source => new OpenGLSceneVariant(_static.Variant(source), source), errorFallback: true);
        _skinnedVariants = new(source => new OpenGLSceneVariant(_skinned.Variant(source), source), errorFallback: true);
        _staticInstancedVariants = new(source => new OpenGLSceneVariant(_staticInstanced.Variant(source, instanced: true), source), errorFallback: true);
        _whiteTexture = OpenGLCustomUniforms.CreateWhiteTexture();

        MeshData = new OpenGLSceneRendererMeshData(this);
        RenderPass = new OpenGLSceneRendererRenderPass(this);
    }

    private static PrepassProgram? CreatePrepass(string vertexPath, string fragmentPath, bool instanced)
    {
        ShaderProgram? program = OpenGLSceneProgram.CreatePrepassProgram(vertexPath, fragmentPath, instanced);
        if (program is null)
        {
            return null;
        }

        // The bone uniform exists only on the skinning twin; asking the others would warn for a location
        // that is legitimately absent, so missing-uniform warnings are off for all three.
        program.WarnOnMissingUniforms = false;
        return new PrepassProgram(
            program,
            program.GetUniformLocation("model"),
            program.GetUniformLocation("view"),
            program.GetUniformLocation("projection"),
            program.GetUniformLocation("uBoneTexture"));
    }

    internal static int CreateBrdfLut()
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        byte[] data = MemoryMarshal.AsBytes(BrdfIntegrationLut.Data.Span).ToArray();
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rg16f,
            BrdfIntegrationLut.Size, BrdfIntegrationLut.Size, 0, PixelFormat.Rg, PixelType.HalfFloat, data);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return handle;
    }

    /// <summary>One split, or <paramref name="fallback"/> when the list is shorter than the shader's vec4.</summary>
    internal static float At(float[] splits, int index, float fallback) =>
        index < splits.Length ? splits[index] : fallback;

    /// <summary>
    /// One cascade's world units per texel, or the last cascade's when the shader's vec4 is longer than the frame —
    /// so an unused slot carries a sane number rather than zero, which would silently disable the normal offset.
    /// </summary>
    internal static float TexelSizeOf(ShadowFrame frame, int cascade)
    {
        int count = frame.Cascades.Count;

        if (count == 0)
        {
            return 0f;
        }

        return frame.Cascades[Math.Min(cascade, count - 1)].TexelSize;
    }

    /// <summary>
    /// Draws the scene's lit geometry, sampling the shadow map the depth pass has already rendered.
    /// </summary>
    /// <param name="gameObjects">The scene's objects.</param>
    /// <param name="lights">The scene's lights.</param>
    /// <param name="view">The eye's view matrix.</param>
    /// <param name="projection">The eye's projection matrix.</param>
    /// <param name="shadows">The frame the depth pass drew, or <see cref="ShadowFrame.None"/>.</param>
    /// <param name="shadowTexture">The depth texture, or zero when the pass was skipped.</param>

    public void Render(
        IEnumerable<GameObject> gameObjects,
        IEnumerable<Light> lights,
        Matrix4 view,
        Matrix4 projection,
        ShadowFrame shadows,
        int shadowTexture = 0,
        int localShadowTexture = 0,
        IResourceManager? resourceManager = null,
        ViewCuller? culler = null,
        SceneFog? fog = null,
        OcclusionGrid? occlusion = null) =>
        RenderPass.Render(gameObjects, lights, view, projection, shadows, shadowTexture, localShadowTexture, resourceManager, culler, fog, occlusion);

    /// <summary>
    /// Draws the §4.4 prepass (depth + world normal) for the frame's opaque geometry into whatever
    /// target the caller bound. Returns false when no prepass program could be built — GTAO/DOF then
    /// stay off for the frame rather than sampling a stale target.
    /// </summary>
    public bool RenderPrepass(
        IEnumerable<GameObject> gameObjects,
        Matrix4 view,
        Matrix4 projection,
        ViewCuller? culler = null,
        OcclusionGrid? occlusion = null) =>
        RenderPass.RenderPrepass(gameObjects, view, projection, culler, occlusion);

    internal OpenGLSkinnedMeshData GetOrCreateSkinnedData(MeshRenderer renderer, Skeleton skeleton) =>
        MeshData.GetOrCreateSkinnedData(renderer, skeleton);

    internal OpenGLMeshRendererData GetOrCreateBackendData(MeshRenderer mr) =>
        MeshData.GetOrCreateBackendData(mr);

    public void Dispose()
    {
        MeshData.DisposeInstancedData();
        _static.Dispose();
        _staticInstanced.Dispose();
        _skinned.Dispose();
        _prepass?.Program.Dispose();
        _prepassInstanced?.Program.Dispose();
        _prepassSkinned?.Program.Dispose();
        _staticVariants.Dispose();
        _skinnedVariants.Dispose();
        _staticInstancedVariants.Dispose();
        GL.DeleteTexture(_whiteTexture);
        _localShadowMatrixTexture.Dispose();
        _tiledLightTexture.Dispose();
        GL.DeleteTexture(_brdfLutHandle);
    }
}
