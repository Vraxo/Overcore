using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

// Both of these namespaces declare a Vector3, and this file needs the engine's arithmetic type for the cull and
// OpenTK's matrix type for the upload. The matrix is the only thing taken from OpenTK.Mathematics.
using Vector3 = System.Numerics.Vector3;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// The depth pass: draws every caster into each cascade's slice of the shadow texture, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// Two programs, for the same reason the colour pass has two: a static vertex must not pay for a bone fetch it never
/// uses, and the two are separate files a reader can open. A material whose custom shader moves vertices draws its
/// depth with a variant of them, so its shadow moves with it.
/// </para>
/// <para>
/// No MSAA, no blending, no colour, and front faces culled. Rendering back faces into the depth map moves every
/// surface's recorded depth behind its front face, so a lit surface compares against a depth already behind it — that
/// is the single change that buys the most freedom in the receiver's bias.
/// </para>
/// <para>
/// Casters are culled against each cascade's slice. Without it every caster is drawn into every cascade, which for a
/// scene of 500 objects is 2,500 draws a frame instead of about 500 plus whatever is genuinely huge.
/// </para>
/// </remarks>
internal sealed class OpenGLShadowRenderer : IDisposable
{
    /// <summary>The palette's unit, for the skinned stage.</summary>
    private const TextureUnit BoneTextureUnit = TextureUnit.Texture1;

    /// <summary>
    /// The material's diffuse, on the unit the colour pass already uses for it. The cutout test samples it, so a caster
    /// needs exactly the binding it would have had anyway and no fourth texture unit.
    /// </summary>
    private const TextureUnit DiffuseTextureUnit = TextureUnit.Texture0;

    // Each pair on one line: the CI shader check is matched against the pairs the renderers name.
    private static readonly (string Vertex, string Fragment) StaticStages = ("Shaders/shadow.vert", "Shaders/shadow.frag");
    private static readonly (string Vertex, string Fragment) SkinnedStages = ("Shaders/shadow_skinned.vert", "Shaders/shadow.frag");

    /// <summary>One depth program and where it keeps its uniforms.</summary>
    private sealed class DepthProgram : IDisposable
    {
        public DepthProgram(ShaderProgram shader, bool skinned)
        {
            Shader = shader;
            Model = shader.GetUniformLocation("model");
            LightMatrix = shader.GetUniformLocation("lightViewProjection");
            BoneTexture = skinned ? shader.GetUniformLocation("uBoneTexture") : -1;
            Tiling = shader.GetUniformLocation("uTiling");
            TextureOffset = shader.GetUniformLocation("uTextureOffset");
            TextureRotation = shader.GetUniformLocation("uTextureRotation");
            TextureCoordinate = shader.GetUniformLocation("uTextureCoordinate");
            Diffuse = shader.GetUniformLocation("uDiffuse");
            AlphaCutoff = shader.GetUniformLocation("uAlphaCutoff");
            BaseColorAlpha = shader.GetUniformLocation("uBaseColorAlpha");
        }

        public ShaderProgram Shader { get; }
        public int Model { get; }
        public int LightMatrix { get; }
        public int BoneTexture { get; }
        public int Tiling { get; }
        public int TextureOffset { get; }
        public int TextureRotation { get; }
        public int TextureCoordinate { get; }
        public int Diffuse { get; }
        public int AlphaCutoff { get; }
        public int BaseColorAlpha { get; }

        /// <summary>A custom shader's own uniforms, in a variant.</summary>
        public OpenGLCustomUniforms? Custom { get; init; }

        /// <summary>The depth map this program was last given the light's matrix for.</summary>
        public long Map { get; set; } = -1;

        public void Dispose() => Shader.Dispose();
    }

    private readonly DepthProgram _static;
    private readonly DepthProgram _skinned;
    private readonly OpenGLShaderVariantCache<DepthProgram> _staticVariants;
    private readonly OpenGLShaderVariantCache<DepthProgram> _skinnedVariants;
    private readonly int _whiteTexture;

    // What the map being drawn, and the frame around it, hand to whichever program draws next.
    private long _map;
    private Matrix4 _lightMatrix;
    private DepthProgram? _current;
    private IResourceManager? _resources;
    private Vector3 _cameraPosition;
    private float _time;

    private ShadowDepthTarget? _target;
    private LocalShadowAtlasTarget? _localAtlas;
    private bool _disposed;

    public OpenGLShadowRenderer()
    {
        _static = new DepthProgram(
            ShaderProgram.FromFiles(StaticStages.Vertex, StaticStages.Fragment)
                ?? throw new InvalidOperationException(
                    ShaderProgram.DescribeLoadFailure("Failed to load the shadow depth shaders.")),
            skinned: false);

        // The same vertex stage with the palette applied, so a character's shadow walks when the character does. A
        // caster that is not skinned here stands in the light waving its arms while its shadow stands still.
        _skinned = new DepthProgram(
            ShaderProgram.FromFiles(SkinnedStages.Vertex, SkinnedStages.Fragment)
                ?? throw new InvalidOperationException(
                    ShaderProgram.DescribeLoadFailure("Failed to load the skinned shadow depth shaders.")),
            skinned: true);

        // No magenta here: a shader that fails to compile casts the unmoved mesh's shadow, and the colour pass is
        // where the failure shows.
        _staticVariants = new(source => BuildVariant(source, StaticStages, skinned: false), errorFallback: false);
        _skinnedVariants = new(source => BuildVariant(source, SkinnedStages, skinned: true), errorFallback: false);
        _whiteTexture = OpenGLCustomUniforms.CreateWhiteTexture();
    }

    /// <summary>The texture the receiver samples, or zero when nothing has been rendered.</summary>
    public int Texture => _target?.Texture ?? 0;
    public int LocalTexture => _localAtlas?.Texture ?? 0;

    /// <summary>How many layers of <see cref="Texture"/> are real this frame.</summary>
    public int LayerCount => _target?.Layers ?? 0;

    /// <summary>
    /// Draws every caster into each cascade. Leaves the framebuffer unbound and the viewport unset, because the colour
    /// pass sets both and a depth pass that restored a remembered viewport would be restoring the editor's.
    /// </summary>
    /// <param name="frame">The fitted cascades and the settings in force.</param>
    /// <param name="gameObjects">The scene's objects; the caster subset is built from them by the render list
    /// (§4.8) against the frame culler's layer policy.</param>
    /// <param name="rendererData">A renderer's backend data, created on demand.</param>
    /// <param name="skinnedData">A skinned renderer's backend data, created on demand.</param>
    /// <param name="resources">Resolves the textures a custom <c>vertex()</c> samples.</param>
    /// <param name="cameraPosition">The eye, so a camera-relative <c>vertex()</c> moves the shadow as it moves the mesh.</param>
    public void Render(
        ShadowFrame frame,
        IEnumerable<GameObject> gameObjects,
        Func<MeshRenderer, OpenGLMeshRendererData> rendererData,
        Func<MeshRenderer, Skeleton, OpenGLSkinnedMeshData> skinnedData,
        IResourceManager? resources = null,
        Vector3 cameraPosition = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(gameObjects);

        if (!frame.Enabled || (frame.Cascades.Count == 0 && frame.LocalLights.Count == 0))
            return;

        _resources = resources;
        _cameraPosition = cameraPosition;
        _time = Time.ElapsedTime;

        if (frame.Cascades.Count > 0)
            EnsureTarget(frame.Resolution, frame.Cascades.Count);
        else
        {
            _target?.Dispose();
            _target = null;
        }
        if (frame.LocalLights.Count > 0)
            EnsureLocalTarget(frame.LocalAtlasSide);

        // §4.8: the casters are the render list's subset — the same builder both backends consume, so colour
        // and depth cannot disagree about what exists. Per-light mask and per-cascade fit still apply below.
        IReadOnlyList<ShadowCasterInstance> casters =
            RenderList.BuildShadowCasters(gameObjects.ToList(), frame.Culler ?? ViewCuller.Everything);

        if (casters.Count == 0)
        {
            // Nothing to draw, but the texture still has to be cleared: a cascade holding the previous frame's depths
            // is an entire level's worth of shadows from a frame ago. Cleared to the far plane, so a receiver sampling
            // it finds nothing occluded rather than everything.
            if (_target is not null)
                for (int layer = 0; layer < _target.Layers; layer++)
                {
                    _target.BindLayer(layer);
                    _target.Clear();
                }
            if (_localAtlas is not null)
            {
                _localAtlas.Bind();
                _localAtlas.Clear();
            }

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

            return;
        }

        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Less);
        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        GL.Disable(EnableCap.FramebufferSrgb);
        GL.Enable(EnableCap.CullFace);

        for (int layer = 0; layer < frame.Cascades.Count; layer++)
        {
            CascadeFit fit = frame.Cascades[layer];

            _target!.BindLayer(layer);
            _target.Clear();

            BeginMap(ToOpenTKMatrix(fit.LightViewProjection));

            GL.CullFace(CullFaceMode.Front);

            DrawStatic(casters, layer, frame, frame.Light, rendererData);

            // The static pass set a per-object cull state that the last static caster chose, so it is reset before the
            // skinned pass reasons about its own casters. Without this a two-sided caster drawn last leaves culling
            // off for every character in the scene.
            SetShadowFaceCulling(true);

            DrawSkinned(casters, layer, frame, frame.Light, skinnedData);
        }

        if (frame.LocalLights.Count > 0)
        {
            // One clear for the whole atlas, then every face renders into its tile: viewports confine each
            // face to its rect, so no per-face clear is needed and no face can depth-test against another's
            // texels.
            _localAtlas!.Bind();
            _localAtlas.Clear();

            foreach (LocalShadowLight light in frame.LocalLights)
            for (int face = 0; face < light.FaceCount; face++)
            {
                _localAtlas.SetTileViewport(light.Tiles[face]);
                BeginMap(ToOpenTKMatrix(light.ViewProjections[face]));
                GL.CullFace(CullFaceMode.Front);
                DrawStatic(casters, null, frame, light.Light, rendererData);
                SetShadowFaceCulling(true);
                DrawSkinned(casters, null, frame, light.Light, skinnedData);
            }
        }

        // The colour pass sets its own culling and viewport, so this restores the engine-wide state rather than a
        // remembered one: back faces out, framebuffer unbound.
        GL.CullFace(CullFaceMode.Back);
        GL.Disable(EnableCap.PolygonOffsetFill);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private void DrawStatic(
        IReadOnlyList<ShadowCasterInstance> casters,
        int? layer,
        ShadowFrame frame,
        Light? light,
        Func<MeshRenderer, OpenGLMeshRendererData> rendererData)
    {
        foreach (ShadowCasterInstance caster in casters)
        {
            GameObject gameObject = caster.GameObject;

            // Two reasons a caster is absent from one map: the light's own mask does not reach its layer, or no
            // cascade's slice reaches it. (The camera's layer policy already applied when the subset was built.)
            if (!ShadowCasters.IsVisibleToLight(gameObject, light)
                || !ShadowCasters.IsVisibleToCascade(gameObject, layer, frame, frame.Culler))
            {
                continue;
            }

            if (gameObject.GetComponent<SkinnedMesh>()?.Skeleton is not null)
            {
                // The skinned pass draws it, through the program that reads its bones. A morph-only mesh has no
                // skeleton and casts its shadow here, with its blend shapes applied.
                continue;
            }

            MeshRenderer renderer = caster.Renderer;

            // Front faces out, so the depth map records the far side of the surface. A two-sided caster has no far
            // side to record, so it draws both.
            SetShadowFaceCulling(ShadowCasters.CullsFrontFaces(gameObject));

            OpenGLMeshRendererData data = rendererData(renderer);
            data.UpdateBlendShapes(gameObject.GetComponent<SkinnedMesh>());
            DrawSubmeshes(gameObject, renderer, data.VaoHandle, _static, _staticVariants);
        }

        GL.BindVertexArray(0);
    }

    private void DrawSkinned(
        IReadOnlyList<ShadowCasterInstance> casters,
        int? layer,
        ShadowFrame frame,
        Light? light,
        Func<MeshRenderer, Skeleton, OpenGLSkinnedMeshData> skinnedData)
    {
        foreach (ShadowCasterInstance caster in casters)
        {
            GameObject gameObject = caster.GameObject;

            if (!ShadowCasters.IsVisibleToLight(gameObject, light)
                || !ShadowCasters.IsVisibleToCascade(gameObject, layer, frame, frame.Culler))
            {
                continue;
            }

            if (gameObject.GetComponent<SkinnedMesh>() is not { } skinned
                || skinned.Skeleton is not { } skeleton)
            {
                continue;
            }

            MeshRenderer renderer = caster.Renderer;

            SetShadowFaceCulling(ShadowCasters.CullsFrontFaces(gameObject));

            OpenGLSkinnedMeshData data = skinnedData(renderer, skeleton);
            data.UpdateBlendShapes(skinned);

            // The palette is resolved against the renderer's world, exactly as the colour pass does it, so a caster's
            // shadow is the deformed mesh and not its bind pose.
            data.UpdatePalette(skeleton, gameObject.Transform.GetModelMatrix());
            data.BoneTexture.Bind();

            DrawSubmeshes(gameObject, renderer, data.VaoHandle, _skinned, _skinnedVariants);
        }

        GL.BindVertexArray(0);
    }

    /// <summary>Draws a caster's opaque and cutout submeshes, each with its material's program.</summary>
    private void DrawSubmeshes(
        GameObject gameObject,
        MeshRenderer renderer,
        int vaoHandle,
        DepthProgram basis,
        OpenGLShaderVariantCache<DepthProgram> variants)
    {
        Matrix4 model = ToOpenTKMatrix(gameObject.Transform.GetModelMatrix());
        GL.BindVertexArray(vaoHandle);

        foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
        {
            Material material = renderer.GetMaterial(submesh.MaterialIndex);
            if (material.AlphaMode == MaterialAlphaMode.Blend)
                continue;

            DepthProgram program = CustomShaderLibrary.IsShaderPath(material.ShaderName)
                ? variants.Get(material.ShaderName) ?? basis
                : basis;
            Use(program);

            SetShadowFaceCulling(!material.DoubleSided && ShadowCasters.CullsFrontFaces(gameObject));
            GL.UniformMatrix4(program.Model, false, ref model);
            UploadMaterial(material, program);
            program.Custom?.Upload(material, _resources, _time, _cameraPosition, _whiteTexture);

            IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
            GL.DrawElements(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
        }
    }

    /// <summary>A new depth map: every program needs its light matrix before it next draws.</summary>
    private void BeginMap(Matrix4 lightMatrix)
    {
        _map++;
        _lightMatrix = lightMatrix;
        _current = null;
    }

    private void Use(DepthProgram program)
    {
        if (ReferenceEquals(program, _current))
        {
            return;
        }

        program.Shader.Use();
        _current = program;

        if (program.Map == _map)
        {
            return;
        }

        program.Map = _map;
        GL.UniformMatrix4(program.LightMatrix, false, ref _lightMatrix);
        GL.Uniform1(program.Diffuse, OpenGLSceneRenderer.SamplerIndex(DiffuseTextureUnit));
        if (program.BoneTexture >= 0)
        {
            GL.Uniform1(program.BoneTexture, OpenGLSceneRenderer.SamplerIndex(BoneTextureUnit));
        }
    }

    private static DepthProgram? BuildVariant(CustomShaderSource source, (string Vertex, string Fragment) stages, bool skinned)
    {
        // Only a shader that moves vertices changes a depth map; surface() does not run in this pass.
        if (!source.HasVertex)
        {
            return null;
        }

        ShaderProgram shader = new(
            source.Compose(OpenGLCustomUniforms.ReadStage(stages.Vertex), ShaderStageKind.Vertex),
            OpenGLCustomUniforms.ReadStage(stages.Fragment))
        {
            WarnOnMissingUniforms = false
        };

        return new DepthProgram(shader, skinned) { Custom = new OpenGLCustomUniforms(shader.Handle, source) };
    }

    /// <summary>
    /// Binds one caster's diffuse and uploads the cutout inputs shared with the color pass: tiling, cutoff, and base-color alpha.
    /// </summary>
    /// <remarks>
    /// A material with no texture still gets a bind — to zero — because the sampler is bound to unit 0 for the whole
    /// program and a caster that discarded nothing would otherwise sample whatever the previous draw left there. With
    /// nothing bound, OpenGL returns (0, 0, 0, 1): alpha 1, so the test passes and the caster is opaque, which is the
    /// right answer for a material with no texture.
    /// </remarks>
    private static void UploadMaterial(Material material, DepthProgram program)
    {
        if (material.Texture is OpenTKTexture texture)
        {
            texture.Bind(DiffuseTextureUnit);
        }
        else
        {
            GL.ActiveTexture(DiffuseTextureUnit);
            GL.BindTexture(TextureTarget.Texture2D, 0);
        }

        GL.Uniform2(program.Tiling, material.TextureTiling.X, material.TextureTiling.Y);
        GL.Uniform2(program.TextureOffset, material.TextureOffset.X, material.TextureOffset.Y);
        GL.Uniform1(program.TextureRotation, material.TextureRotation);
        GL.Uniform1(program.TextureCoordinate, material.TextureCoordinate);
        GL.Uniform1(program.AlphaCutoff, material.AlphaCutoff);
        GL.Uniform1(program.BaseColorAlpha, material.BaseColorFactor.W);
    }

    /// <summary>
    /// Culls the sliver of the mesh facing the light, which is the face the eye would call the back one — so the depth
    /// map stores the surface the light actually fails to reach. A two-sided caster keeps every face, the lit ones it
    /// is compared against included, so it is pushed back by three texels' worth of its own depth slope instead: the
    /// filter's reach and the map's rounding. Without that it stripes itself wherever a texel is large.
    /// </summary>
    private static void SetShadowFaceCulling(bool enabled)
    {
        if (!enabled)
        {
            GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.PolygonOffsetFill);
            GL.PolygonOffset(3f, 1f);

            return;
        }

        GL.Disable(EnableCap.PolygonOffsetFill);
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Front);
    }

    private void EnsureTarget(int resolution, int layers)
    {
        int side = Math.Max(1, resolution);

        if (_target is not null && _target.Resolution == side && _target.Layers == layers)
        {
            return;
        }

        _target?.Dispose();
        _target = new ShadowDepthTarget(side, layers);
    }

    private void EnsureLocalTarget(int side)
    {
        side = Math.Max(1, side);
        if (_localAtlas is not null && _localAtlas.Side == side)
            return;
        _localAtlas?.Dispose();
        _localAtlas = new LocalShadowAtlasTarget(side);
    }

    private static Matrix4 ToOpenTKMatrix(System.Numerics.Matrix4x4 m)
    {
        return new Matrix4(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _static.Dispose();
        _skinned.Dispose();
        _staticVariants.Dispose();
        _skinnedVariants.Dispose();
        GL.DeleteTexture(_whiteTexture);
        _target?.Dispose();
        _localAtlas?.Dispose();
        _disposed = true;
    }
}
