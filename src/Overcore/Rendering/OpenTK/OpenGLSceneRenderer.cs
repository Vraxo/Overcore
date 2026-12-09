using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using Overcore.Rendering;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Overcore.Rendering.OpenTK;

internal partial class OpenGLSceneRenderer : IDisposable
{
    private readonly record struct TransparentDraw(float ViewDepth, GameObject GameObject, MeshRenderer Renderer, MeshSubmesh Submesh);

    private const int MaxPointLights = 4;
    private const int MaxSpotLights = 4;

    /// <summary>The cascade array's length in the shader, which GLSL 330 requires to be a literal.</summary>
    private const int MaxShadowCascades = 4;

    /// <summary>The bone palette's unit. Away from 0, which the material's diffuse texture owns.</summary>
    private const TextureUnit BoneTextureUnit = TextureUnit.Texture1;

    /// <summary>
    /// The shadow map's unit. Beside the other two rather than inside <c>Program</c>, because the outer class binds and
    /// unbinds it as well as the program that samples it.
    /// </summary>
    private const TextureUnit ShadowMapTextureUnit = TextureUnit.Texture2;
    private const TextureUnit IrradianceTextureUnit = TextureUnit.Texture8;
    private const TextureUnit PrefilteredTextureUnit = TextureUnit.Texture9;
    private const TextureUnit BrdfLutTextureUnit = TextureUnit.Texture10;

    /// <summary>
    /// The local shadow matrix data's unit. Texture 6 was the first one no receiver sampler used: material maps own
    /// 0, 3, 4, 5 and 7, the environment maps own 8 through 15, and the bone palette and shadow maps own 1 and 2.
    /// </summary>
    private const TextureUnit LocalShadowMatrixTextureUnit = TextureUnit.Texture6;

    private const TextureUnit LocalShadowTextureUnit = TextureUnit.Texture11;
    private const TextureUnit GlobalIrradianceTextureUnit = TextureUnit.Texture12;
    private const TextureUnit GlobalPrefilteredTextureUnit = TextureUnit.Texture13;
    private const TextureUnit SecondaryIrradianceTextureUnit = TextureUnit.Texture14;
    private const TextureUnit SecondaryPrefilteredTextureUnit = TextureUnit.Texture15;
    private readonly int _brdfLutHandle;
    private readonly OpenGLLocalShadowMatrixTexture _localShadowMatrixTexture;
    private readonly float[] _localShadowMatrixData = new float[LocalShadowMatrixData.FloatCount];
    private List<GameObject> _frameObjects = [];
    private ViewCuller _culler = ViewCuller.Everything;
    private ITexture? _globalEnvironment;

    /// <summary>
    /// One shader program and the uniform locations that belong to it. Locations are indices into a <em>specific</em>
    /// program, so the static and skinning programs each need their own set: sharing one cache would upload the view
    /// matrix to whatever the other program happens to keep at that index.
    /// </summary>

    private readonly Program _static;
    private readonly Program _skinned;
    private readonly int _boneTextureLocation;

    public OpenGLSceneRenderer()
    {
        _static = new Program("Shaders/scene.vert", "Shaders/scene.frag", "scene");

        // The skinning program: the same lighting, with the bone palette applied in the vertex stage. A second program
        // rather than a branch, because the branch would cost every static vertex a texture fetch it never uses.
        _skinned = new Program("Shaders/skin.vert", "Shaders/skin.frag", "skinning");
        _boneTextureLocation = _skinned.Location("uBoneTexture");
        _brdfLutHandle = CreateBrdfLut();
        _localShadowMatrixTexture = new OpenGLLocalShadowMatrixTexture(LocalShadowMatrixTextureUnit);
    }

    private static int CreateBrdfLut()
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
    private static float At(float[] splits, int index, float fallback) =>
        index < splits.Length ? splits[index] : fallback;

    /// <summary>
    /// One cascade's world units per texel, or the last cascade's when the shader's vec4 is longer than the frame —
    /// so an unused slot carries a sane number rather than zero, which would silently disable the normal offset.
    /// </summary>
    private static float TexelSizeOf(ShadowFrame frame, int cascade)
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

    public void Dispose()
    {
        _static.Dispose();
        _skinned.Dispose();
        _localShadowMatrixTexture.Dispose();
        GL.DeleteTexture(_brdfLutHandle);
    }
}
