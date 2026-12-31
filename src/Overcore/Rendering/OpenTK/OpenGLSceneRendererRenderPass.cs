using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Lighting;
using Overcore.Rendering.Pipeline;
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
        SceneFog? fog = null,
        OcclusionGrid? occlusion = null)
    {
        // Materialised once: each pass walks the list, and the scene's objects are a live collection a script may
        // have added to _renderer frame.
        List<GameObject> objects = [.. gameObjects];
        _renderer._frameObjects = objects;

        // Probe coverage is scene state, so it is snapshotted once per frame here rather than per draw; the sampler
        // then answers from that snapshot for every object the passes below draw (docs/light-probes.md).
        _renderer.Probes.BeginFrame(Scene.Active);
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

        // No authored cubemap? A procedural sky bakes into one for the lighting, through the same
        // cache a loaded skybox uses, so ambient light and reflections match the drawn dome.
        if (environment is null && resourceManager is not null)
        {
            ProceduralSky? proceduralSky = objects
                .Where(gameObject => gameObject.ActiveInHierarchy)
                .SelectMany(gameObject => gameObject.GetComponents<ProceduralSky>())
                .FirstOrDefault(sky => sky.Enabled);
            if (proceduralSky is not null)
            {
                environment = resourceManager.GetSkybox(proceduralSky.BakeFaces(), proceduralSky.CacheName)?.CubeMapTexture
                    as OpenTKTexture;
            }
        }

        // The storm volume is scene state like the fog: resolved once per frame, first enabled wins.
        SceneStorm? storm = objects
            .Where(gameObject => gameObject.ActiveInHierarchy)
            .SelectMany(gameObject => gameObject.GetComponents<SceneStorm>())
            .FirstOrDefault(candidate => candidate.Enabled);
        _renderer._globalEnvironment = environment;
        if (environment is not null)
        {
            ((OpenTKTexture)environment.DiffuseIrradianceMap).Bind(OpenGLSceneRenderer.IrradianceTextureUnit);
            ((OpenTKTexture)environment.SpecularPrefilteredMap).Bind(OpenGLSceneRenderer.PrefilteredTextureUnit);
        }
        GL.ActiveTexture(OpenGLSceneRenderer.BrdfLutTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _renderer._brdfLutHandle);
        GL.ActiveTexture(OpenGLSceneRenderer.LocalShadowTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, localShadowTexture);

        // One data texture for both programs, filled once per frame. Packing is done on the CPU because the receiver
        // needs all 64 slots every frame, including the identity-filled ones the frame does not use.
        LocalShadowMatrixData.Pack(shadows, _renderer._localShadowMatrixData);
        _renderer._localShadowMatrixTexture.Bind();
        _renderer._localShadowMatrixTexture.Upload(_renderer._localShadowMatrixData);

        // The opaque list is built here, before the programs are given the frame, because the Forward+ tile
        // assignment reads it: every program's local lights come from this one assignment and light table.
        RenderList list = RenderList.BuildOpaqueStatic(objects, _renderer._culler, Graphics.PendingInstances, occlusion);
        System.Numerics.Vector4 tiledHeader = BuildTiledLights(list, objects, lit, view, projection, shadows);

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
            storm,
            lit,
            shadows,
            new System.Numerics.Vector3(eye.X, eye.Y, eye.Z),
            Time.ElapsedTime,
            tiledHeader);

        // The counters describe this pass, so they start where it does.
        _renderer.Counters = FrameCounters.Empty;

        // One screen has one view: it is resolved once here rather than per draw, so every program in the pass —
        // including a custom-shader variant, which reads it in PrepareVariant — draws the same channel.
        DebugView debugView = RenderDiagnostics.View;

        _renderer._static.Use();
        _renderer._static.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f, fog, storm, Time.ElapsedTime);
        OpenGLSceneRendererUtilities.CheckGLError("PHASE upload-static");
        _renderer._static.UploadDebugView(debugView);
        _renderer._static.UploadLights(lit, encodeBakeFlags: true);
        _renderer._static.UploadTiledLights(tiledHeader);
        _renderer._static.UploadLocalShadowData(shadows);

        // The instanced twin gets the same frame state as the static program, for the same reason it does: a
        // program's uniforms belong to it, and a run must never find another program's matrices in its slots.
        _renderer._staticInstanced.Use();
        _renderer._staticInstanced.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f, fog, storm, Time.ElapsedTime);
        OpenGLSceneRendererUtilities.CheckGLError("PHASE upload-instanced");
        _renderer._staticInstanced.UploadDebugView(debugView);
        _renderer._staticInstanced.UploadLights(lit, encodeBakeFlags: true);
        _renderer._staticInstanced.UploadTiledLights(tiledHeader);
        _renderer._staticInstanced.UploadLocalShadowData(shadows);

        // Wireframe is a rasteriser state, not a shader one: the channels above are drawn by the fragment stage, this
        // one by the polygon mode. It is set here and cleared below rather than per draw, because it costs a state
        // change and nothing between these two lines draws anything but scene geometry.
        bool wireframe = debugView == DebugView.Wireframe;
        if (wireframe)
        {
            GL.PolygonMode(MaterialFace.FrontAndBack, PolygonMode.Line);
        }

        DrawObjects(list, shadows, shadowTexture, cameraForward, resourceManager);
        DrawScriptRuns(list, shadows, shadowTexture, cameraForward, resourceManager);

        _renderer._skinned.Use();
        _renderer._skinned.UploadGlobals(view, projection, environment is not null, environment?.SpecularMaxLod ?? 0f, fog, storm, Time.ElapsedTime);
        OpenGLSceneRendererUtilities.CheckGLError("PHASE upload-skinned");
        _renderer._skinned.UploadDebugView(debugView);
        _renderer._skinned.UploadLights(lit);
        _renderer._skinned.UploadTiledLights(tiledHeader);
        _renderer._skinned.UploadLocalShadowData(shadows);

        // The palette lives on its own unit, so it is named once for the program rather than per draw.
        GL.Uniform1(_renderer._boneTextureLocation, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.BoneTextureUnit));

        DrawSkinnedObjects(objects, shadows, shadowTexture, cameraForward, resourceManager);
        DrawTransparentObjects(objects, view, shadows, shadowTexture, cameraForward, resourceManager);

        if (wireframe)
        {
            GL.PolygonMode(MaterialFace.FrontAndBack, PolygonMode.Fill);
        }

        // The frame is counted: a benchmark reads it from RenderDiagnostics, which is how a script with no handle on
        // the renderer can say what a frame cost.
        RenderDiagnostics.LastFrame = _renderer.Counters;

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
        GL.ActiveTexture(OpenGLSceneRenderer.TiledLightTextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>
    /// One frame's Forward+ assignment and light table, uploaded to the texture both programs sample. Geometry
    /// spheres cover every enabled mesh renderer in the frame — the list's submeshes tightly, plus whole meshes
    /// for everything the list excluded (skinned, transparent, custom-shader), because a tile with no geometry
    /// in it receives no lights and those objects still shade through this loop. Over-inclusion only widens tile
    /// depth ranges (more assignments, identical shading), so the union is the safe shape.
    /// </summary>
    private System.Numerics.Vector4 BuildTiledLights(
        RenderList list, List<GameObject> objects, List<Light> lights, Matrix4 view, Matrix4 projection, ShadowFrame shadows)
    {
        int[] viewport = new int[4];
        GL.GetInteger(GetPName.Viewport, viewport);
        int width = Math.Max(1, viewport[2]);
        int height = Math.Max(1, viewport[3]);

        List<ForwardPlus.TileGeometrySphere> geometry = ForwardPlus.GeometrySpheres(list);
        foreach (GameObject gameObject in objects)
        {
            foreach (MeshRenderer renderer in gameObject.GetComponents<MeshRenderer>())
            {
                if (renderer.Enabled && renderer.GameObject is { ActiveInHierarchy: true } && renderer.Mesh is { } mesh)
                {
                    geometry.Add(ForwardPlus.WorldSphere(mesh, renderer.GameObject.Transform.GetModelMatrix()));
                }
            }
        }

        var viewNumerics = new System.Numerics.Matrix4x4(
            view.M11, view.M12, view.M13, view.M14,
            view.M21, view.M22, view.M23, view.M24,
            view.M31, view.M32, view.M33, view.M34,
            view.M41, view.M42, view.M43, view.M44);
        var projectionNumerics = new System.Numerics.Matrix4x4(
            projection.M11, projection.M12, projection.M13, projection.M14,
            projection.M21, projection.M22, projection.M23, projection.M24,
            projection.M31, projection.M32, projection.M33, projection.M34,
            projection.M41, projection.M42, projection.M43, projection.M44);
        (float near, float far) = ForwardPlus.ClipPlanes(projectionNumerics);
        ForwardPlus.CameraBasis camera = ForwardPlus.FromViewProjection(viewNumerics, projectionNumerics, near, far);

        (ForwardPlus.TileAssignment assignment, System.Numerics.Vector4[] packed) = ForwardPlus.BuildTiledLights(
            camera, width, height, _renderer._culler.Layers.CullingMask, lights, geometry, shadows, encodeBakeFlags: true);

        if (assignment.DroppedByBudget > 0)
        {
            Overcore.Core.Logging.Logger.Warning(
                $"[Forward+] {assignment.DroppedByBudget} local light(s) dropped by the {ForwardPlus.DefaultLightBudget}-light budget this frame.");
        }

        _renderer._tiledLightTexture.Bind();
        return _renderer._tiledLightTexture.Upload(packed, assignment);
    }

    internal void DrawObjects(RenderList list, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
    {
        // The opaque static pass submits through the render list built in Render: culling, grouping and
        // instancing eligibility are decided once, backend-neutrally (the filters this loop used to apply by
        // hand live in RenderList.BuildOpaqueStatic — skinned-skeleton objects excluded to their own pass,
        // ShadowsOnly to the depth pass, morph-only meshes included here with their blend shapes per draw).

        foreach (RenderRun run in list.Runs)
        {
            if (run.IsInstanced)
            {
                DrawInstancedRun(run, shadows, shadowTexture, cameraForward, resourceManager);
            }
            else
            {
                RenderInstance instance = run.First;
                DrawSingleObject(instance.GameObject, instance.Renderer, shadows, shadowTexture, cameraForward, resourceManager, run.Submesh);
            }
        }
    }

    /// <summary>
    /// The §4.4 prepass draw: the same opaque geometry the scene pass draws (render list for static and
    /// instanced, the skinned walk for palettes), through prepass programs whose fragment stage writes only
    /// the world normal; depth comes from the fixed-function attachment the caller bound. Transparent and
    /// custom-shader objects are excluded (GTAO/DOF treat them as background), and alpha cutout is not
    /// honoured, so cutout geometry writes solid normals — the known v1 limitation. Returns false when no
    /// prepass program exists, so the caller leaves GTAO/DOF off rather than sampling a stale target.
    /// </summary>
    internal bool RenderPrepass(IEnumerable<GameObject> objects, Matrix4 view, Matrix4 projection, ViewCuller? culler, OcclusionGrid? occlusion = null)
    {
        if (_renderer._prepass is not { } staticProgram)
        {
            return false;
        }

        ViewCuller visible = culler ?? _renderer._culler;
        List<GameObject> objectList = [.. objects];
        RenderList list = RenderList.BuildOpaqueStatic(objectList, visible, Graphics.PendingInstances, occlusion);

        foreach (RenderRun run in list.Runs)
        {
            if (run.IsInstanced)
            {
                if (_renderer._prepassInstanced is not { } instancedProgram)
                {
                    continue;
                }

                instancedProgram.Program.Use();
                GL.UniformMatrix4(instancedProgram.View, false, ref view);
                GL.UniformMatrix4(instancedProgram.Projection, false, ref projection);
                Matrix4 identity = Matrix4.Identity;
                GL.UniformMatrix4(instancedProgram.Model, false, ref identity);
                SetPrepassCull(run.DoubleSided);

                OpenGLInstancedMeshData instancedData = _renderer.MeshData.GetOrCreateInstancedData(run.Mesh);
                instancedData.UploadInstances(run.Instances);
                GL.BindVertexArray(instancedData.VaoHandle);
                IntPtr instancedIndexOffset = (IntPtr)(run.Submesh.IndexStart * sizeof(uint));
                GL.DrawElementsInstanced(PrimitiveType.Triangles, run.Submesh.IndexCount, DrawElementsType.UnsignedInt, instancedIndexOffset, run.Instances.Count);
                _renderer.CountDraw(run.Submesh.IndexCount, run.Instances.Count);
                GL.BindVertexArray(0);
                continue;
            }

            RenderInstance instance = run.First;
            staticProgram.Program.Use();
            GL.UniformMatrix4(staticProgram.View, false, ref view);
            GL.UniformMatrix4(staticProgram.Projection, false, ref projection);
            Matrix4 model = new(
                instance.Model.M11, instance.Model.M12, instance.Model.M13, instance.Model.M14,
                instance.Model.M21, instance.Model.M22, instance.Model.M23, instance.Model.M24,
                instance.Model.M31, instance.Model.M32, instance.Model.M33, instance.Model.M34,
                instance.Model.M41, instance.Model.M42, instance.Model.M43, instance.Model.M44);
            GL.UniformMatrix4(staticProgram.Model, false, ref model);
            SetPrepassCull(run.Material.DoubleSided);

            OpenGLMeshRendererData data = _renderer.MeshData.GetOrCreateBackendData(instance.Renderer);
            data.UpdateBlendShapes(instance.GameObject.GetComponent<SkinnedMesh>());
            GL.BindVertexArray(data.VaoHandle);
            IntPtr indexOffset = (IntPtr)(run.Submesh.IndexStart * sizeof(uint));
            GL.DrawElements(PrimitiveType.Triangles, run.Submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
            _renderer.CountDraw(run.Submesh.IndexCount);
            GL.BindVertexArray(0);
        }

        foreach (ScriptRun run in list.ScriptRuns)
        {
            if (_renderer._prepassInstanced is not { } instancedProgram)
            {
                break;
            }

            instancedProgram.Program.Use();
            GL.UniformMatrix4(instancedProgram.View, false, ref view);
            GL.UniformMatrix4(instancedProgram.Projection, false, ref projection);
            Matrix4 identityMatrix = Matrix4.Identity;
            GL.UniformMatrix4(instancedProgram.Model, false, ref identityMatrix);
            SetPrepassCull(run.Material.DoubleSided);

            OpenGLInstancedMeshData data = _renderer.MeshData.GetOrCreateInstancedData(run.Mesh);
            data.UploadInstances(run.Instances);
            GL.BindVertexArray(data.VaoHandle);
            MeshSubmesh submesh = run.Mesh.Submeshes[0];
            IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
            GL.DrawElementsInstanced(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset, run.Instances.Count);
            _renderer.CountDraw(submesh.IndexCount, run.Instances.Count);
            GL.BindVertexArray(0);
        }

        if (_renderer._prepassSkinned is { } skinnedProgram)
        {
            foreach (GameObject go in objectList)
            {
                if (!ShadowCasters.IsVisible(go)
                    || go.GetComponent<SkinnedMesh>() is not { } skinned
                    || skinned.Skeleton is not { } skeleton
                    || go.GetComponent<MeshRenderer>() is not { } renderer
                    || renderer.Mesh is null
                    || !renderer.Enabled
                    || !go.ActiveInHierarchy
                    || go.GetComponent<Skybox>() is not null
                    || !visible.IsVisible(go, renderer.Mesh.AABB, go.Transform.GetModelMatrix()))
                {
                    continue;
                }

                OpenGLSkinnedMeshData data = _renderer.MeshData.GetOrCreateSkinnedData(renderer, skeleton);
                data.UpdateBlendShapes(skinned);
                data.UpdatePalette(skeleton, go.Transform.GetModelMatrix());
                data.BoneTexture.Bind();

                skinnedProgram.Program.Use();
                GL.UniformMatrix4(skinnedProgram.View, false, ref view);
                GL.UniformMatrix4(skinnedProgram.Projection, false, ref projection);
                GL.Uniform1(skinnedProgram.BoneTexture, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.BoneTextureUnit));
                Matrix4 skinnedModel = OpenGLSceneRendererUtilities.ToOpenTKMatrix(go.Transform.GetModelMatrix());
                GL.UniformMatrix4(skinnedProgram.Model, false, ref skinnedModel);

                GL.BindVertexArray(data.VaoHandle);
                foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
                {
                    Material material = renderer.GetMaterial(submesh.MaterialIndex);
                    if (material.AlphaMode == MaterialAlphaMode.Blend)
                    {
                        continue;
                    }

                    SetPrepassCull(material.DoubleSided);
                    IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
                    GL.DrawElements(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
                    _renderer.CountDraw(submesh.IndexCount);
                }

                GL.BindVertexArray(0);
            }
        }

        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);
        return true;
    }

    private static void SetPrepassCull(bool doubleSided)
    {
        if (doubleSided)
        {
            GL.Disable(EnableCap.CullFace);
        }
        else
        {
            GL.Enable(EnableCap.CullFace);
            GL.CullFace(CullFaceMode.Back);
        }
    }

    /// <summary>
    /// Draws one instanced run: material state bound once, the run's instance buffer streamed, one instanced
    /// call for every instance. The run's grouping key guarantees the state bound here — material, cull mode,
    /// receive-shadows — is the state every instance in the run declared; what varies per instance is only the
    /// instance buffer, which is the point.
    /// </summary>
    private void DrawInstancedRun(RenderRun run, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
    {
        OpenGLSceneProgram program = _renderer._staticInstanced;
        program.Use();

        if (run.DoubleSided)
            GL.Disable(EnableCap.CullFace);
        else
        {
            GL.Enable(EnableCap.CullFace);
            GL.CullFace(CullFaceMode.Back);
        }

        Material material = run.Material;
        OpenGLSceneRendererMaterialBinding.ResolveMaterialTextures(material, resourceManager);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.Texture, TextureUnit.Texture0, _renderer._whiteTexture);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.MetallicRoughnessTexture, TextureUnit.Texture3);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.NormalTexture, TextureUnit.Texture4);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.OcclusionTexture, TextureUnit.Texture5);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.EmissiveTexture, TextureUnit.Texture7);
        // Instanced instances carry no lightmap (the render list excludes lightmapped renderers), so the mode is
        // pinned off rather than left at whatever a previous draw with this program set.
        program.UploadLightmap(0);
        GL.ActiveTexture(TextureUnit.Texture0);

        // The model uniform stays identity: the instanced stage multiplies by the instance matrix instead. It is
        // uploaded anyway so the program's material block is complete, exactly as a static draw leaves it.
        program.UploadMaterial(material, Matrix4.Identity);
        program.UploadEnvironment(ReflectionProbe.Resolve(_renderer._frameObjects, run.First.WorldCenter, _renderer._globalEnvironment, resourceManager));
        program.UploadShadows(shadows, shadowTexture, cameraForward, run.ReceiveShadows);
        // One instance run shares a field: the run was built from one mesh and material, and its instances are close
        // enough together that the cell they fall in is the same one. Per-instance probes would want the instanced
        // stage to read a per-instance block, which is the skinned-instancing increment's problem, not this one's.
        program.UploadProbeLighting(_renderer.Probes.Sample(null, run.First.WorldCenter));

        OpenGLInstancedMeshData data = _renderer.MeshData.GetOrCreateInstancedData(run.Mesh);
        data.UploadInstances(run.Instances);

        GL.BindVertexArray(data.VaoHandle);
        IntPtr indexOffset = (IntPtr)(run.Submesh.IndexStart * sizeof(uint));
        GL.DrawElementsInstanced(PrimitiveType.Triangles, run.Submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset, run.Instances.Count);
        _renderer.CountDraw(run.Submesh.IndexCount, run.Instances.Count);
        GL.BindVertexArray(0);

        // DrawBound leaves the cull state at the static default; an instanced run must leave it there too, or the
        // next ordinary draw through a program that assumes back-face culling inherits this run's double-sidedness.
        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);

        OpenGLSceneRendererUtilities.CheckGLError("Draw instanced run");
    }

    /// <summary>Draws every script run in the list (§8 increment 6) through the instanced twin.</summary>
    private void DrawScriptRuns(RenderList list, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
    {
        foreach (ScriptRun run in list.ScriptRuns)
        {
            DrawScriptRun(run, shadows, shadowTexture, cameraForward, resourceManager);
        }
    }

    /// <summary>
    /// Draws one script run: the instanced twin over submesh 0, material state bound exactly as an object
    /// run's. A material with a custom shader draws through its instanced variant instead — <c>vertex()</c>
    /// runs with <c>v.instanceOrigin</c> set from the instance matrix — prepared with the frame's globals and
    /// lights the first time it draws this frame, exactly as <see cref="DrawBound"/> prepares one. The
    /// standard program's globals were uploaded in Render before this.
    /// </summary>
    private void DrawScriptRun(ScriptRun run, ShadowFrame shadows, int shadowTexture, Vector3 cameraForward, IResourceManager? resourceManager)
    {
        OpenGLSceneVariant? variant = CustomShaderLibrary.IsShaderPath(run.Material.ShaderName)
            ? _renderer._staticInstancedVariants.Get(run.Material.ShaderName)
            : null;
        OpenGLSceneProgram program = variant?.Program ?? _renderer._staticInstanced;
        program.Use();
        if (variant is not null && variant.Frame != _renderer._frame!.Number)
        {
            PrepareVariant(variant, _renderer._frame!, skinned: false);
        }

        if (run.Material.DoubleSided)
        {
            GL.Disable(EnableCap.CullFace);
        }
        else
        {
            GL.Enable(EnableCap.CullFace);
            GL.CullFace(CullFaceMode.Back);
        }

        Material material = run.Material;
        OpenGLSceneRendererMaterialBinding.ResolveMaterialTextures(material, resourceManager);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.Texture, TextureUnit.Texture0, _renderer._whiteTexture);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.MetallicRoughnessTexture, TextureUnit.Texture3);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.NormalTexture, TextureUnit.Texture4);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.OcclusionTexture, TextureUnit.Texture5);
        OpenGLSceneRendererMaterialBinding.BindMaterialTexture(material.EmissiveTexture, TextureUnit.Texture7);
        program.UploadLightmap(0);
        GL.ActiveTexture(TextureUnit.Texture0);

        program.UploadMaterial(material, Matrix4.Identity);
        variant?.Uniforms.Upload(material, resourceManager, _renderer._frame!.Time, _renderer._frame!.CameraPosition, _renderer._whiteTexture);
        ScriptInstance first = run.Instances[0];
        System.Numerics.Vector3 firstCenter = new(first.Model.M41, first.Model.M42, first.Model.M43);
        program.UploadEnvironment(ReflectionProbe.Resolve(_renderer._frameObjects, firstCenter, _renderer._globalEnvironment, resourceManager));
        program.UploadShadows(shadows, shadowTexture, cameraForward, true);
        program.UploadProbeLighting(_renderer.Probes.Sample(null, firstCenter));

        OpenGLInstancedMeshData data = _renderer.MeshData.GetOrCreateInstancedData(run.Mesh);
        data.UploadInstances(run.Instances);

        GL.BindVertexArray(data.VaoHandle);
        MeshSubmesh submesh = run.Mesh.Submeshes[0];
        IntPtr indexOffset = (int)(submesh.IndexStart * sizeof(uint));
        GL.DrawElementsInstanced(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset, run.Instances.Count);
        _renderer.CountDraw(submesh.IndexCount, run.Instances.Count);
        GL.BindVertexArray(0);

        GL.Enable(EnableCap.CullFace);
        GL.CullFace(CullFaceMode.Back);

        OpenGLSceneRendererUtilities.CheckGLError("Draw script run");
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
        IResourceManager? resourceManager,
        MeshSubmesh? submeshOnly = null)
    {
        // DrawBound's contract is that the caller has the pass program bound — and after an instanced run the
        // bound program is the instanced twin, not this one — so bind here rather than trust the frame's start.
        _renderer._static.Use();
        OpenGLMeshRendererData data = _renderer.MeshData.GetOrCreateBackendData(renderer);
        data.UpdateBlendShapes(go.GetComponent<SkinnedMesh>());

        DrawBound(_renderer._static, go, renderer, data.VaoHandle, shadows, shadowTexture, cameraForward, resourceManager, submeshOnly: submeshOnly);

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
        variant.Program.UploadGlobals(frame.View, frame.Projection, frame.HasEnvironment, frame.EnvironmentMaxLod, frame.Fog, frame.Storm, frame.Time);
        variant.Program.UploadLights(frame.Lights, encodeBakeFlags: !skinned);
        variant.Program.UploadTiledLights(frame.TiledLightHeader);
        variant.Program.UploadLocalShadowData(frame.Shadows);
        variant.Program.UploadDebugView(RenderDiagnostics.View);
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
                // A bake that ran in memory carries its bytes on the renderer; a bake that ran in the editor carries a
                // path. Both are linear, and either way the program only needs to know that a map exists.
                bool hasLightmap = resourceManager is not null &&
                    (renderer.LightmapTextureData is { Length: > 0 } || !string.IsNullOrWhiteSpace(renderer.LightmapTextureName));
                ITexture? lightmap = hasLightmap
                    ? renderer.LightmapTextureData is { Length: > 0 } data
                        ? resourceManager!.GetTexture(data, TextureColorSpace.Linear)
                        : resourceManager!.GetTexture(renderer.LightmapTextureName, TextureColorSpace.Linear)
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
            program.UploadProbeLighting(_renderer.Probes.Sample(go, worldCenter));

            IntPtr indexOffset = (IntPtr)(submesh.IndexStart * sizeof(uint));
            GL.DrawElements(PrimitiveType.Triangles, submesh.IndexCount, DrawElementsType.UnsignedInt, indexOffset);
            _renderer.CountDraw(submesh.IndexCount);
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
