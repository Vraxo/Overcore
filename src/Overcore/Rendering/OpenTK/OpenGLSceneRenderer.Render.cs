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
    public void Render(
        IEnumerable<GameObject> gameObjects,
        IEnumerable<Light> lights,
        Matrix4 view,
        Matrix4 projection,
        ShadowFrame shadows,
        int shadowTexture = 0,
        int localShadowTexture = 0,
        IResourceManager? resourceManager = null,
        ViewCuller? culler = null)
    {
        // Materialised once: each pass walks the list, and the scene's objects are a live collection a script may
        // have added to this frame.
        List<GameObject> objects = [.. gameObjects];
        _frameObjects = objects;
        _culler = culler ?? ViewCuller.Everything;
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
        _globalEnvironment = environment;
        if (environment is not null)
        {
            ((OpenTKTexture)environment.DiffuseIrradianceMap).Bind(IrradianceTextureUnit);
            ((OpenTKTexture)environment.SpecularPrefilteredMap).Bind(PrefilteredTextureUnit);
        }
        GL.ActiveTexture(BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _brdfLutHandle);
        GL.ActiveTexture(LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, localShadowTexture);

        // One data texture for both programs, filled once per frame. Packing is done on the CPU because the receiver
        // needs all 24 slots every frame, including the identity-filled ones the frame does not use.
        LocalShadowMatrixData.Pack(shadows, _localShadowMatrixData);
        _localShadowMatrixTexture.Bind();
        _localShadowMatrixTexture.Upload(_localShadowMatrixData);

        // One program per pass. A program's uniforms belong to it, so each is given the frame's matrices and lights
        // itself; the alternative is uploading the view matrix into whatever the other program keeps at that index.
        _static.Use();
        _static.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f);
        _static.UploadLights(lit, encodeBakeFlags: true);
        _static.UploadLocalShadowData(shadows);

        DrawObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);

        _skinned.Use();
        _skinned.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f);
        _skinned.UploadLights(lit);
        _skinned.UploadLocalShadowData(shadows);

        // The palette lives on its own unit, so it is named once for the program rather than per draw.
        GL.Uniform1(_boneTextureLocation, (int)BoneTextureUnit);

        DrawSkinnedObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);
        DrawTransparentObjects(objects, view, shadows, shadowTexture, cameraForward, resourceManager);

        // Nothing is left bound to the receiver's unit, so the next frame's first draw cannot sample a stale map.
        GL.ActiveTexture(ShadowMapTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        GL.ActiveTexture(IrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(PrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        GL.ActiveTexture(LocalShadowMatrixTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(GlobalIrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(GlobalPrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(SecondaryIrradianceTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(SecondaryPrefilteredTextureUnit);
        GL.BindTexture(TextureTarget.TextureCubeMap, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private void DrawObjects(List<GameObject> objects, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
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
                || !_culler.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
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
    private void DrawSkinnedObjects(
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
                || !_culler.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
            {
                continue;
            }

            OpenGLSkinnedMeshData data = GetOrCreateSkinnedData(renderer, skeleton);

            // Blend shapes morph the buffer on the CPU; the palette's shader stage moves what it became.
            data.UpdateBlendShapes(skinned);

            // The skeleton resolves its joint matrices against the renderer's world, which is what puts the palette
            // in the renderer's parent space and lets the vertex take the ordinary model path afterwards.
            data.UpdatePalette(skeleton, go.Transform.GetModelMatrix());
            data.BoneTexture.Bind();

            DrawBound(_skinned, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager);

            CheckGLError($"Draw skinned '{go.Name}'");
        }
    }

    /// <summary>Alpha-blended submeshes draw back-to-front in camera-space depth with depth writes disabled.</summary>
    private void DrawTransparentObjects(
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
        List<TransparentDraw> transparent = [];

        foreach (GameObject gameObject in objects)
        {
            MeshRenderer? renderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || renderer?.Mesh is null || !renderer.Enabled ||
                !ShadowCasters.IsVisible(gameObject) || gameObject.GetComponent<Skybox>() is not null)
                continue;

            System.Numerics.Matrix4x4 model = gameObject.Transform.GetModelMatrix();
            if (!_culler.IsVisible(gameObject, renderer.Mesh.AABB, model))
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
                transparent.Add(new TransparentDraw(System.Numerics.Vector3.Dot(cameraToCenter, forward),
                    gameObject, renderer, submesh));
            }
        }

        if (transparent.Count == 0)
            return;

        GL.Enable(EnableCap.Blend);
        GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha,
            BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
        GL.DepthMask(false);

        foreach (TransparentDraw item in transparent.OrderByDescending(item => item.ViewDepth))
        {
            GameObject gameObject = item.GameObject;
            MeshRenderer renderer = item.Renderer;
            SkinnedMesh? morphSource = gameObject.GetComponent<SkinnedMesh>();
            if (morphSource?.Skeleton is { } skeleton)
            {
                Program program = _skinned;
                program.Use();
                OpenGLSkinnedMeshData skinnedData = GetOrCreateSkinnedData(renderer, skeleton);
                skinnedData.UpdateBlendShapes(morphSource);
                skinnedData.UpdatePalette(skeleton, gameObject.Transform.GetModelMatrix());
                skinnedData.BoneTexture.Bind();
                DrawBound(program, gameObject, renderer, skinnedData.VaoHandle,
                    shadows, shadowTexture, cameraForward, resourceManager, transparentPass: true, submeshOnly: item.Submesh);
            }
            else
            {
                Program program = _static;
                program.Use();
                OpenGLMeshRendererData data = GetOrCreateBackendData(renderer);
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
    private bool IsSubmeshVisible(GameObject gameObject, Mesh mesh, MeshSubmesh submesh,
        System.Numerics.Matrix4x4 worldMatrix)
    {
        SubmeshBounds bounds = mesh.GetSubmeshBounds(submesh);

        return _culler.IsSubmeshVisible(gameObject, bounds.Center, bounds.Radius, worldMatrix);
    }

    private void DrawSingleObject(
        GameObject go,
        MeshRenderer renderer,
        ShadowFrame shadows,
        int shadowTexture,
        Vector3 cameraForward,
        IResourceManager? resourceManager)
    {
        OpenGLMeshRendererData data = GetOrCreateBackendData(renderer);
        data.UpdateBlendShapes(go.GetComponent<SkinnedMesh>());

        DrawBound(_static, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager);

        CheckGLError($"Draw '{go.Name}'");
    }

    /// <summary>Uploads each submesh material and draws its index range in the appropriate alpha pass.</summary>
    private void DrawBound(
        Program program,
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
        foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
        {
            if (submeshOnly is { } requested && submesh != requested)
                continue;

            // The object passed the whole-mesh test already; this drops a section that is entirely outside, so a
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

            ResolveMaterialTextures(material, resourceManager);
            BindMaterialTexture(material.Texture, TextureUnit.Texture0);
            BindMaterialTexture(material.MetallicRoughnessTexture, TextureUnit.Texture3);
            BindMaterialTexture(material.NormalTexture, TextureUnit.Texture4);
            BindMaterialTexture(material.OcclusionTexture, TextureUnit.Texture5);
            BindMaterialTexture(material.EmissiveTexture, TextureUnit.Texture7);
            if (ReferenceEquals(program, _static))
            {
                bool hasLightmap = !string.IsNullOrWhiteSpace(renderer.LightmapTextureName) && resourceManager is not null;
                ITexture? lightmap = hasLightmap
                    ? resourceManager!.GetTexture(renderer.LightmapTextureName, TextureColorSpace.Linear)
                    : null;
                BindMaterialTexture(lightmap, TextureUnit.Texture1);
                program.UploadLightmap(!hasLightmap ? 0 : renderer.LightmapRealtime ? 2 : 1);
            }
            GL.ActiveTexture(TextureUnit.Texture0);

            program.UploadMaterial(material, ToOpenTKMatrix(model));
            System.Numerics.Vector3 localCenter = renderer.Mesh.GetSubmeshBoundsCenter(submesh);
            System.Numerics.Vector3 worldCenter = System.Numerics.Vector3.Transform(localCenter, go.Transform.GetModelMatrix());
            program.UploadEnvironment(ReflectionProbe.Resolve(_frameObjects, worldCenter, _globalEnvironment, resourceManager));
            program.UploadShadows(shadows, shadowTexture, cameraForward, renderer.ReceiveShadows);

            IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
            GL.DrawElements(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
        }
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);
        GL.BindVertexArray(0);
    }
}
