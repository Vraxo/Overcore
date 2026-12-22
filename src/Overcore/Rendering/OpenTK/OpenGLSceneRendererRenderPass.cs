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

internal sealed class OpenGLSceneRendererRenderPass
{
    private readonly OpenGLSceneRenderer _renderer;
    internal OpenGLSceneRendererRenderPass(OpenGLSceneRenderer renderer) { _renderer = renderer; }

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
        SceneFog? fog = null)
    {
        // Materialised once: each pass walks the list, and the scene's objects are a live collection a script may
        // have added to _renderer frame.
        List<GameObject> objects = [.. gameObjects];
        _renderer._frameObjects = objects;
        _renderer._culler = culler ?? ViewCuller.Everything;
        List<Light> lit = [.. lights];

        // The eye's forward axis, read off the view matrix rather than from the camera: -Z in view space, so the
        // third row of the rotation part, negated. Row 2 of the matrix's world-inverse is the same axis, and taking it
        // from the view here keeps one source for it.
        Vector3 cameraForward = -Vector3.Normalize(new Vector3(
            view.M13,
            view.M23,
            view.M33));
        OpenTKTexture? environment = objects
            .Where(gameObject => gameObject.ActiveInHierarchy)
            .SelectMany(gameObject => gameObject.GetComponents<Skybox>())
            .Where(skybox => skybox.Enabled)
            .Select(skybox => skybox.CubeMapTexture)
            .OfType<OpenTKTexture>()
            .FirstOrDefault();
        _renderer._globalEnvironment = environment;
        if (environment is not null)
        {
            ((OpenTKTexture)environment.DiffuseIrradianceMap).Bind(OpenGLSceneRenderer.IrradianceTextureUnit);
            ((OpenTKTexture)environment.SpecularPrefilteredMap).Bind(OpenGLSceneRenderer.PrefilteredTextureUnit);
        }
        GL.ActiveTexture(OpenGLSceneRenderer.BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _renderer._brdfLutHandle);
        GL.ActiveTexture(OpenGLSceneRenderer.LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, localShadowTexture);

        // One data texture for both programs, filled once per frame. Packing is done on the CPU because the receiver
        // needs all 24 slots every frame, including the identity-filled ones the frame does not use.
        LocalShadowMatrixData.Pack(shadows, _renderer._localShadowMatrixData);
        _renderer._localShadowMatrixTexture.Bind();
        _renderer._localShadowMatrixTexture.Upload(_renderer._localShadowMatrixData);

        // One program per pass. A program's uniforms belong to it, so each is given the frame's matrices and lights
        // itself; the alternative is uploading the view matrix into whatever the other program keeps at that index.
        // A custom shader's variant is given the same ones the first time a material draws with it.
        Vector3 eye = view.Inverted().Row3.Xyz;
        _renderer._frame = new OpenGLSceneFrame(
            ++_renderer._frameNumber,
            view,
            projection,
            environment is not null,
            environment?.SpecularMaxLod ?? 0f,
            fog,
            lit,
            shadows,
            new System.Numerics.Vector3(eye.X, eye.Y, eye.Z),
            Time.ElapsedTime);

        _renderer._static.Use();
        _renderer._static.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f, fog);
        _renderer._static.UploadLights(lit, encodeBakeFlags: true);
        _renderer._static.UploadLocalShadowData(shadows);

        DrawObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);

        _renderer._skinned.Use();
        _renderer._skinned.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f, fog);
        _renderer._skinned.UploadLights(lit);
        _renderer._skinned.UploadLocalShadowData(shadows);

        // The palette lives on its own unit, so it is named once for the program rather than per draw.
        GL.Uniform1(_renderer._boneTextureLocation, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.BoneTextureUnit));

        DrawSkinnedObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);
        DrawTransparentObjects(objects, view, shadows, shadowTexture, cameraForward, resourceManager);

        // Nothing is left bound to the receiver's unit, so the next frame's first draw cannot sample a stale map.
        GL.ActiveTexture(OpenGLSceneRenderer.ShadowMapTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.IrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.PrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.LocalShadowMatrixTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.GlobalIrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.GlobalPrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.SecondaryIrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(OpenGLSceneRenderer.SecondaryPrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    internal void DrawObjects(List<GameObject> objects, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
    {
        foreach (GameObject go in objects)
        {
            // A skinned mesh is drawn by the other pass, through the program that reads its bones. A ShadowsOnly
            // caster is drawn by the depth pass alone, which is the entire meaning of that mode. A morph-only mesh
            // has a SkinnedMesh but no skeleton, and draws here with its blend shapes applied.
            if (!ShadowCasters.IsVisible(go)
                || go.GetComponent<SkinnedMesh>()?.Skeleton is not null
                || go.GetComponent<MeshRenderer>() is not { } renderer
                || renderer.Mesh is null
                || !renderer.Enabled
                || !go.ActiveInHierarchy
                || go.GetComponent<Skybox>() is not null
                || !_renderer._culler.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
            {
                continue;
            }

            DrawSingleObject(go, renderer, shadows, shadowTexture, cameraForward, resourceManager);
        }
    }

    /// <summary>
    /// Draws the objects a <see cref="SkinnedMesh"/> marks, through the skinning program. The palette is uploaded only
    /// when the pose moved, so a character standing still costs one draw call and no texture traffic.
    /// </summary>
    internal void DrawSkinnedObjects(
        List<GameObject> objects,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        foreach (GameObject go in objects)
        {
            if (!ShadowCasters.IsVisible(go)
                || go.GetComponent<SkinnedMesh>() is not { } skinned
                || skinned.Skeleton is not { } skeleton
                || go.GetComponent<MeshRenderer>() is not { } renderer
                || renderer.Mesh is null
                || !renderer.Enabled
                || !go.ActiveInHierarchy
                || go.GetComponent<Skybox>() is not null
                || !_renderer._culler.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
            {
                continue;
            }

            OpenGLSkinnedMeshData data = _renderer.MeshData.GetOrCreateSkinnedData(renderer, skeleton);

            // Blend shapes morph the buffer on the CPU; the palette's shader stage moves what it became.
            data.UpdateBlendShapes(skinned);

            // The skeleton resolves its joint matrices against the renderer's world, which is what puts the palette
            // in the renderer's parent space and lets the vertex take the ordinary model path afterwards.
            data.UpdatePalette(skeleton, go.Transform.GetModelMatrix());
            data.BoneTexture.Bind();

            DrawBound(_renderer._skinned, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager);

            OpenGLSceneRendererUtilities.CheckGLError($"Draw skinned '{go.Name}'");
        }
    }

    /// <summary>Alpha-blended submeshes draw back-to-front in camera-space depth with depth writes disabled.</summary>
    internal void DrawTransparentObjects(
        List<GameObject> objects,
        Matrix4 view,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        global::OpenTK.Mathematics.Vector3 cameraPosition = view.Inverted().Row3.Xyz;
        System.Numerics.Vector3 forward = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(
            cameraForward.X, cameraForward.Y, cameraForward.Z));
        List<OpenGLSceneRenderer.TransparentDraw> transparent = [];

        foreach (GameObject gameObject in objects)
        {
            MeshRenderer? renderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || renderer?.Mesh is null || !renderer.Enabled ||
                !ShadowCasters.IsVisible(gameObject) || gameObject.GetComponent<Skybox>() is not null)
                continue;

            System.Numerics.Matrix4x4 model = gameObject.Transform.GetModelMatrix();
            if (!_renderer._culler.IsVisible(gameObject, renderer.Mesh.AABB, model))
                continue;

            foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
            {
                if (renderer.GetMaterial(submesh.MaterialIndex).AlphaMode != MaterialAlphaMode.Blend)
                    continue;

                if (!IsSubmeshVisible(gameObject, renderer.Mesh, submesh, model))
                    continue;

                System.Numerics.Vector3 localCenter = renderer.Mesh.GetSubmeshBoundsCenter(submesh);
                System.Numerics.Vector3 worldCenter = System.Numerics.Vector3.Transform(localCenter, model);
                System.Numerics.Vector3 cameraToCenter = worldCenter - new System.Numerics.Vector3(
                    cameraPosition.X, cameraPosition.Y, cameraPosition.Z);
                transparent.Add(new OpenGLSceneRenderer.TransparentDraw(System.Numerics.Vector3.Dot(cameraToCenter, forward),
                    gameObject, renderer, submesh));
            }
        }

        if (transparent.Count == 0)
            return;

        GL.Enable(EnableCap.Blend);
        GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha,
            BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
        GL.DepthMask(false);

        foreach (OpenGLSceneRenderer.TransparentDraw item in transparent.OrderByDescending(item => item.ViewDepth))
        {
            GameObject gameObject = item.GameObject;
            MeshRenderer renderer = item.Renderer;
            SkinnedMesh? morphSource = gameObject.GetComponent<SkinnedMesh>();
            if (morphSource?.Skeleton is { } skeleton)
            {
                OpenGLSceneProgram program = _renderer._skinned;
                program.Use();
                OpenGLSkinnedMeshData skinnedData = _renderer.MeshData.GetOrCreateSkinnedData(renderer, skeleton);
                skinnedData.UpdateBlendShapes(morphSource);
                skinnedData.UpdatePalette(skeleton, gameObject.Transform.GetModelMatrix());
                skinnedData.BoneTexture.Bind();
                DrawBound(program, gameObject, renderer, skinnedData.VaoHandle,
                    shadows, shadowTexture, cameraForward, resourceManager, transparentPass: true, submeshOnly: item.Submesh);
            }
            else
            {
                OpenGLSceneProgram program = _renderer._static;
                program.Use();
                OpenGLMeshRendererData data = _renderer.MeshData.GetOrCreateBackendData(renderer);
                data.UpdateBlendShapes(morphSource);
                DrawBound(program, gameObject, renderer, data.VaoHandle,
                    shadows, shadowTexture, cameraForward, resourceManager, transparentPass: true, submeshOnly: item.Submesh);
            }
        }

        GL.DepthMask(true);
        GL.Disable(EnableCap.Blend);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>
    /// Whether one submesh reaches into the view. Delegates to <see cref="ViewCuller.IsSubmeshVisible"/> with the
    /// submesh's cached local sphere, so the test costs one transform once the mesh has been measured.
    /// </summary>
    internal bool IsSubmeshVisible(GameObject gameObject, Mesh mesh, MeshSubmesh submesh,
        System.Numerics.Matrix4x4 worldMatrix)
    {
        SubmeshBounds bounds = mesh.GetSubmeshBounds(submesh);

        return _renderer._culler.IsSubmeshVisible(gameObject, bounds.Center, bounds.Radius, worldMatrix);
    }

    internal void DrawSingleObject(
        GameObject go,
        MeshRenderer renderer,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        OpenGLMeshRendererData data = _renderer.MeshData.GetOrCreateBackendData(renderer);
        data.UpdateBlendShapes(go.GetComponent<SkinnedMesh>());

        DrawBound(_renderer._static, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager);

        OpenGLSceneRendererUtilities.CheckGLError($"Draw '{go.Name}'");
    }

    /// <summary>
    /// The variant a material's custom shader draws with, or null for the pass's own program.
    /// </summary>
    private OpenGLSceneVariant? VariantFor(Material material, bool skinned) =>
        CustomShaderLibrary.IsShaderPath(material.ShaderName)
            ? (skinned ? _renderer._skinnedVariants : _renderer._staticVariants).Get(material.ShaderName)
            : null;

    /// <summary>Gives a variant what the pass's own program was given at the start of the frame.</summary>
    private static void PrepareVariant(OpenGLSceneVariant variant, OpenGLSceneFrame frame, bool skinned)
    {
        variant.Program.UploadGlobals(frame.View, frame.Projection, frame.HasEnvironment, frame.EnvironmentMaxLod, frame.Fog);
        variant.Program.UploadLights(frame.Lights, encodeBakeFlags: !skinned);
        variant.Program.UploadLocalShadowData(frame.Shadows);
        if (skinned)
        {
            GL.Uniform1(variant.BoneTexture, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.BoneTextureUnit));
        }

        variant.Frame = frame.Number;
    }

    /// <summary>
    /// Uploads each submesh material and draws its index range in the appropriate alpha pass. The caller has
    /// <paramref name="passProgram"/> bound, and finds it bound again afterwards.
    /// </summary>
    internal void DrawBound(
        OpenGLSceneProgram passProgram,
        GameObject go,
        MeshRenderer renderer,
        int vaoHandle,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager,
        bool transparentPass = false,
        MeshSubmesh? submeshOnly = null)
    {
        GL.BindVertexArray(vaoHandle);
        System.Numerics.Matrix4x4 model = go.Transform.GetModelMatrix();
        bool skinned = ReferenceEquals(passProgram, _renderer._skinned);
        OpenGLSceneProgram current = passProgram;
        foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
        {
            if (submeshOnly is { } requested && submesh != requested)
                continue;

            // The object passed the whole-mesh test already; _renderer drops a section that is entirely outside, so a
            // merged mesh draws only the ranges the eye can reach. A per-submesh rejection is a saving, never a
            // correctness requirement, which is why it can use the looser sphere bound.
            if (!IsSubmeshVisible(go, renderer.Mesh, submesh, model))
                continue;

            Material material = renderer.GetMaterial(submesh.MaterialIndex);
            bool isTransparent = material.AlphaMode == MaterialAlphaMode.Blend;
            if (transparentPass != isTransparent)
                continue;

            if (material.DoubleSided)
                GL.Disable(EnableCap.CullFace);
            else
            {
                GL.Enable(EnableCap.CullFace);
                GL.CullFace(CullFaceMode.Back);
            }

            OpenGLSceneVariant? variant = VariantFor(material, skinned);
            OpenGLSceneProgram program = variant?.Program ?? passProgram;
            if (!ReferenceEquals(program, current))
            {
                program.Use();
                current = program;
            }

            OpenGLSceneFrame frame = _renderer._frame!;
            if (variant is not null && variant.Frame != frame.Number)
            {
                PrepareVariant(variant, frame, skinned);
            }

            OpenGLSceneRendererMaterialBinding.ResolveMaterialTextures(material, resourceManager);
            // The base colour multiplies the material's colour, so a material without a texture samples white.
            OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.Texture, TextureUnit.Texture0,
                _renderer._whiteTexture);
            OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.MetallicRoughnessTexture, TextureUnit.Texture3);
            OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.NormalTexture, TextureUnit.Texture4);
            OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.OcclusionTexture, TextureUnit.Texture5);
            OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.EmissiveTexture, TextureUnit.Texture7);
            if (ReferenceEquals(passProgram, _renderer._static))
            {
                bool hasLightmap = !string.IsNullOrWhiteSpace(renderer.LightmapTextureName) && resourceManager is not null;
                ITexture? lightmap = hasLightmap
                    ? resourceManager!.GetTexture(renderer.LightmapTextureName, TextureColorSpace.Linear)
                    : null;
                OpenGLSceneRendererMaterialBinding.BindMaterialTexture(lightmap, TextureUnit.Texture1);
                program.UploadLightmap(!hasLightmap ? 0 : renderer.LightmapRealtime ? 2 : 1);
            }
            GL.ActiveTexture(TextureUnit.Texture0);

            program.UploadMaterial(material, OpenGLSceneRendererUtilities.ToOpenTKMatrix(model));
            variant?.Uniforms.Upload(material, resourceManager, frame.Time, frame.CameraPosition, _renderer._whiteTexture);
            System.Numerics.Vector3 localCenter = renderer.Mesh.GetSubmeshBoundsCenter(submesh);
            System.Numerics.Vector3 worldCenter = System.Numerics.Vector3.Transform(localCenter, go.Transform.GetModelMatrix());
            program.UploadEnvironment(ReflectionProbe.Resolve(_renderer._frameObjects, worldCenter, _renderer._globalEnvironment, resourceManager));
            program.UploadShadows(shadows, shadowTexture, cameraForward, renderer.ReceiveShadows);

            IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
            GL.DrawElements(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
        }
        if (!ReferenceEquals(current, passProgram))
        {
            passProgram.Use();
        }

        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);
        GL.BindVertexArray(0);
    }
}
