using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

internal sealed class SceneRendererRenderPass
{
    private readonly SceneRenderer _renderer;

    // The shared instance stream: one buffer reused by every instanced run in the frame, grown like the particle
    // renderer's scratch (doubling from 256) because the run length is the scene's choice.
    private DeviceBuffer? _instanceBuffer;
    private InstanceData[] _instanceScratch = new InstanceData[256];
    private int _instanceCapacity = 256;

    internal SceneRendererRenderPass(SceneRenderer renderer) { _renderer = renderer; }

    internal void DisposeInstanceBuffer()
    {
        _instanceBuffer?.Dispose();
        _instanceBuffer = null;
    }

    public void Render(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        IEnumerable<GameObject> scene,
        Func<MeshRenderer, VeldridMeshRendererData> backendDataProvider,
        IEnumerable<Light> lights,
        Vector3 cameraPosition,
        Vector3 cameraForward,
        IResourceManager resources,
        Sampler sampler,
        Skybox? skybox,
        SceneFog? fog,
        ShadowFrame shadowFrame,
        TextureView? shadowMap,
        TextureView? localShadowMap,
        ViewCuller? culler = null,
        OcclusionGrid? occlusion = null,
        SceneStorm? storm = null,
        float stormTime = 0f)
    {
        ViewCuller visible = culler ?? ViewCuller.Everything;
        // The colour pass's counts, reset with the pass and published when it finishes — the OpenGL backend's
        // convention (counters are the colour pass only, never the shadow or prepass draws).
        _drawCalls = 0;
        _triangles = 0L;
        _instances = 0L;
        // Before the first draw, because every draw below picks its pipeline from the channel this frame is in.
        _renderer.Pipelines.EnsureWireframe();
        commandList.SetPipeline(_renderer.MaterialPipeline(transparent: false, doubleSided: false, skinned: false));
        _renderer.Environment.EnsureShadowSet(shadowMap, localShadowMap);
        List<GameObject> sceneObjects = [.. scene];
        List<Light> litLights = [.. lights];

        // Opaque static geometry submits through the render list — the same culling, grouping and instancing
        // decisions the OpenGL backend makes (RenderList.BuildOpaqueStatic), so the two backends submit the same
        // static frame. Skinned and transparent draws keep the walk below: the list excludes both by filtering,
        // and their ordering rules (palette first, transparent back-to-front) are unchanged. The list is built
        // before the lighting upload because the Forward+ assignment reads it.
        RenderList renderList = RenderList.BuildOpaqueStatic(sceneObjects, visible, Graphics.PendingInstances, occlusion);
        Vector4 tiledHeader = UploadTiledLights(commandList, renderList, sceneObjects, litLights, view, projection, visible, shadowFrame);
        UploadLighting(commandList, litLights, cameraPosition, fog, tiledHeader, storm, stormTime);
        _renderer.Shadows.UploadShadowProperties(commandList, shadowFrame, cameraForward);
        _renderer.Shadows.UploadLocalShadowProperties(commandList, shadowFrame);
        commandList.SetGraphicsResourceSet(4, _renderer._shadowSet!);
        List<SceneRenderer.TransparentDraw> transparentDraws = [];
        foreach (RenderRun run in renderList.Runs)
        {
            if (run.IsInstanced)
            {
                DrawInstancedRun(commandList, view, projection, run, backendDataProvider, sceneObjects, skybox, resources, sampler);
                continue;
            }

            RenderInstance instance = run.First;
            VeldridMeshRendererData data = backendDataProvider(instance.Renderer);
            data.UpdateBlendShapes(commandList, instance.GameObject.GetComponent<SkinnedMesh>());
            EnvironmentProbeBinding environment = SceneRendererEnvironment.GetEnvironmentBinding(sceneObjects, instance.WorldCenter, skybox?.CubeMapTexture, resources);
            DrawMaterial(commandList, view, projection, instance.GameObject, run.Submesh, run.Material, data, resources, sampler, environment: environment, skinned: false);
        }

        DrawScriptRuns(renderList, commandList, view, projection, sceneObjects, skybox, resources, sampler);

        foreach (GameObject gameObject in sceneObjects)
        {
            MeshRenderer? meshRenderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || gameObject.GetComponent<Skybox>() is not null ||
                meshRenderer?.Mesh is null || !meshRenderer.Enabled || !ShadowCasters.IsVisible(gameObject))
                continue;

            // Static opaque submeshes were submitted from the list above; this walk is what remains — skinned
            // opaque (palette-driven) and every transparent submesh, in the order this pass has always drawn them.
            SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
            bool skinned = skinnedMesh?.Skeleton is { BoneCount: > 0 };
            Matrix4x4 worldMatrix = gameObject.Transform.GetModelMatrix();
            if (!visible.IsVisible(gameObject, meshRenderer.Mesh.AABB, worldMatrix))
                continue;

            VeldridMeshRendererData data = backendDataProvider(meshRenderer);
            data.UpdateBlendShapes(commandList, skinnedMesh);
            if (skinned)
                data.UpdatePalette(skinnedMesh!.Skeleton!, gameObject.Transform.GetModelMatrix(), _renderer._graphicsDevice);
            foreach (MeshSubmesh submesh in meshRenderer.Mesh.Submeshes)
            {
                SubmeshBounds submeshBounds = meshRenderer.Mesh.GetSubmeshBounds(submesh);
                if (!visible.IsSubmeshVisible(gameObject, submeshBounds.Center, submeshBounds.Radius, worldMatrix))
                    continue;

                Material material = meshRenderer.GetMaterial(submesh.MaterialIndex);
                Vector3 worldCenter = Vector3.Transform(submeshBounds.Center, worldMatrix);
                EnvironmentProbeBinding environment = SceneRendererEnvironment.GetEnvironmentBinding(sceneObjects, worldCenter, skybox?.CubeMapTexture, resources);
                if (material.AlphaMode == MaterialAlphaMode.Blend)
                {
                    float viewDepth = Vector3.Dot(worldCenter - cameraPosition, Vector3.Normalize(cameraForward));
                    transparentDraws.Add(new SceneRenderer.TransparentDraw(viewDepth, gameObject, submesh, material, data, environment, skinned));
                }
                else if (skinned || skinnedMesh?.Skeleton is not null)
                {
                    // The middle term is the zero-bone skeleton: the render list excludes every skeleton-bearing
                    // object, but this backend only skins when bones exist, so a boneless one is drawn static here
                    // rather than dropped between the two walks.
                    DrawMaterial(commandList, view, projection, gameObject, submesh, material, data, resources, sampler, environment: environment, skinned: skinned);
                }
            }
        }

        foreach (SceneRenderer.TransparentDraw draw in transparentDraws.OrderByDescending(draw => draw.ViewDepth))
            DrawMaterial(commandList, view, projection, draw.GameObject, draw.Submesh, draw.Material, draw.BackendData, resources, sampler,
                transparent: true, environment: draw.Environment, skinned: draw.Skinned);

        RenderDiagnostics.LastFrame = new FrameCounters(_drawCalls, _triangles, _instances);
    }

    // The frame's counts as they accrue (docs/render-diagnostics.md §3): calls, the triangles they submit with
    // instances folded in, and the instances themselves.
    private int _drawCalls;
    private long _triangles;
    private long _instances;

    /// <summary>Counts one colour-pass draw. Instance counts fold into the triangle total, as the OpenGL counter does,
    /// so forty instances of one mesh read as one call and forty times the triangles.</summary>
    private void CountDraw(uint indexCount, uint instanceCount)
    {
        _drawCalls++;
        _triangles += (long)(indexCount / 3u) * instanceCount;
        _instances += instanceCount;
    }

    /// <summary>
    /// The §4.4 prepass draw (the Veldrid twin of OpenGLSceneRendererRenderPass.RenderPrepass): the render
    /// list's opaque static and instanced runs, plus the skinned opaque walk, through the prepass pipelines.
    /// Transparent geometry is excluded — GTAO/DOF read it as background — and alpha cutout is not honoured
    /// (the known v1 limitation, shared with OpenGL). The caller has the prepass framebuffer bound and
    /// cleared; returns false when the prepass pipelines were never built, so GTAO/DOF stay off rather than
    /// sampling a stale target.
    /// </summary>
    internal bool RenderPrepass(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        IEnumerable<GameObject> scene,
        Func<MeshRenderer, VeldridMeshRendererData> backendDataProvider,
        ViewCuller? culler = null,
        OcclusionGrid? occlusion = null)
    {
        if (_renderer._prepassPipeline is null)
        {
            return false;
        }

        ViewCuller visible = culler ?? ViewCuller.Everything;
        List<GameObject> sceneObjects = [.. scene];
        RenderList renderList = RenderList.BuildOpaqueStatic(sceneObjects, visible, Graphics.PendingInstances, occlusion);

        foreach (RenderRun run in renderList.Runs)
        {
            if (run.IsInstanced)
            {
                VeldridMeshRendererData instancedData = backendDataProvider(run.First.Renderer);
                commandList.SetPipeline(run.DoubleSided ? _renderer._prepassInstancedDoubleSidedPipeline : _renderer._prepassInstancedPipeline);
                commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { view * projection, Matrix4x4.Identity });
                commandList.SetVertexBuffer(0, instancedData.VertexBuffer);
                commandList.SetIndexBuffer(instancedData.IndexBuffer, IndexFormat.UInt32);
                commandList.SetVertexBuffer(1, UploadInstances(commandList, run.Instances));
                commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
                commandList.DrawIndexed((uint)run.Submesh.IndexCount, (uint)run.Instances.Count, (uint)run.Submesh.IndexStart, 0, 0);
                continue;
            }

            RenderInstance instance = run.First;
            VeldridMeshRendererData data = backendDataProvider(instance.Renderer);
            data.UpdateBlendShapes(commandList, instance.GameObject.GetComponent<SkinnedMesh>());
            commandList.SetPipeline(run.Material.DoubleSided ? _renderer._prepassDoubleSidedPipeline : _renderer._prepassPipeline);
            commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { instance.Model * view * projection, instance.Model });
            commandList.SetVertexBuffer(0, data.VertexBuffer);
            commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
            commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
            commandList.DrawIndexed((uint)run.Submesh.IndexCount, 1, (uint)run.Submesh.IndexStart, 0, 0);
        }

        foreach (ScriptRun run in renderList.ScriptRuns)
        {
            VeldridMeshRendererData data = _renderer.GetOrCreateMeshData(run.Mesh);
            commandList.SetPipeline(run.Material.DoubleSided ? _renderer._prepassInstancedDoubleSidedPipeline : _renderer._prepassInstancedPipeline);
            commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { view * projection, Matrix4x4.Identity });
            commandList.SetVertexBuffer(0, data.VertexBuffer);
            commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
            commandList.SetVertexBuffer(1, UploadInstances(commandList, run.Instances));
            commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
            MeshSubmesh submesh = run.Mesh.Submeshes[0];
            commandList.DrawIndexed((uint)submesh.IndexCount, (uint)run.Instances.Count, (uint)submesh.IndexStart, 0, 0);
        }

        foreach (GameObject gameObject in sceneObjects)
        {
            MeshRenderer? meshRenderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || gameObject.GetComponent<Skybox>() is not null ||
                meshRenderer?.Mesh is null || !meshRenderer.Enabled || !ShadowCasters.IsVisible(gameObject))
            {
                continue;
            }

            SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
            if (skinnedMesh?.Skeleton is not { BoneCount: > 0 })
            {
                continue;
            }

            Matrix4x4 worldMatrix = gameObject.Transform.GetModelMatrix();
            if (!visible.IsVisible(gameObject, meshRenderer.Mesh.AABB, worldMatrix))
            {
                continue;
            }

            VeldridMeshRendererData data = backendDataProvider(meshRenderer);
            data.UpdateBlendShapes(commandList, skinnedMesh);
            data.UpdatePalette(skinnedMesh!.Skeleton!, worldMatrix, _renderer._graphicsDevice);

            foreach (MeshSubmesh submesh in meshRenderer.Mesh.Submeshes)
            {
                Material material = meshRenderer.GetMaterial(submesh.MaterialIndex);
                if (material.AlphaMode == MaterialAlphaMode.Blend)
                {
                    continue;
                }

                commandList.SetPipeline(material.DoubleSided ? _renderer._prepassSkinnedDoubleSidedPipeline : _renderer._prepassSkinnedPipeline);
                commandList.SetGraphicsResourceSet(1, data.GetBoneSet(_renderer._graphicsDevice.ResourceFactory, _renderer._boneLayout));
                commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { worldMatrix * view * projection, worldMatrix });
                commandList.SetVertexBuffer(0, data.VertexBuffer);
                commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
                commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
                commandList.DrawIndexed((uint)submesh.IndexCount, 1, (uint)submesh.IndexStart, 0, 0);
            }
        }

        return true;
    }

    /// <summary>Draws every script run in the list (§8 increment 6) through the instanced pipelines.</summary>
    private void DrawScriptRuns(
        RenderList list,
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        IReadOnlyList<GameObject> sceneObjects,
        Skybox? skybox,
        IResourceManager resources,
        Sampler sampler)
    {
        foreach (ScriptRun run in list.ScriptRuns)
        {
            DrawScriptRun(commandList, view, projection, run, sceneObjects, skybox, resources, sampler);
        }
    }

    /// <summary>
    /// Draws one script run: the instanced pipeline over submesh 0 with the run's instances streamed —
    /// the mirror of <see cref="DrawInstancedRun"/> for data with no scene object. Mesh-keyed backend
    /// data lives on the renderer (script instances have no MeshRenderer to cache on).
    /// </summary>
    private void DrawScriptRun(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        ScriptRun run,
        IReadOnlyList<GameObject> sceneObjects,
        Skybox? skybox,
        IResourceManager resources,
        Sampler sampler)
    {
        VeldridMeshRendererData data = _renderer.GetOrCreateMeshData(run.Mesh);
        data.UpdateBlendShapes(commandList, null);
        ScriptInstance first = run.Instances[0];
        var firstCenter = new Vector3(first.Model.M41, first.Model.M42, first.Model.M43);
        EnvironmentProbeBinding environment = SceneRendererEnvironment.GetEnvironmentBinding(sceneObjects, firstCenter, skybox?.CubeMapTexture, resources);

        commandList.SetPipeline(_renderer.InstancedPipeline(run.Material.DoubleSided));
        _renderer.Environment.EnsureEnvironment(environment.Local, environment.Secondary, environment.Global, sampler);
        commandList.SetGraphicsResourceSet(3, _renderer._environmentSet!);
        commandList.SetGraphicsResourceSet(4, _renderer._shadowSet!);
        commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { view * projection, Matrix4x4.Identity });
        commandList.SetVertexBuffer(0, data.VertexBuffer);
        commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
        commandList.SetVertexBuffer(1, UploadInstances(commandList, run.Instances));
        commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
        MeshSubmesh submesh = run.Mesh.Submeshes[0];
        VeldridMeshRendererData.MaterialSlot materialSlot = data.GetMaterialSlot(
            _renderer._graphicsDevice, commandList, submesh.MaterialIndex, run.Material, _renderer.TextureLayout, _renderer.MaterialLayout, sampler, resources,
            true, environment.Parameters, lightmapTextureName: string.Empty, lightmapRealtime: false);
        commandList.SetGraphicsResourceSet(1, materialSlot.TextureSet);
        commandList.SetGraphicsResourceSet(2, materialSlot.PropertiesSet);
        CountDraw((uint)submesh.IndexCount, (uint)run.Instances.Count);
        commandList.DrawIndexed((uint)submesh.IndexCount, (uint)run.Instances.Count, (uint)submesh.IndexStart, 0, 0);
    }

    /// <summary>
    /// Draws one instanced run: the instanced pipeline, one material-slot upload, the run's instances streamed
    /// into the shared instance buffer at slot 1, and a single indexed draw with the instance count. The MVP
    /// buffer carries view-projection (and identity where the model matrix sits in static draws) because the
    /// instanced stage multiplies by the instance matrix itself — see SceneRendererShaders.LoadInstancedVertexShader.
    /// </summary>
    private void DrawInstancedRun(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        RenderRun run,
        Func<MeshRenderer, VeldridMeshRendererData> backendDataProvider,
        IReadOnlyList<GameObject> sceneObjects,
        Skybox? skybox,
        IResourceManager resources,
        Sampler sampler)
    {
        VeldridMeshRendererData data = backendDataProvider(run.First.Renderer);
        EnvironmentProbeBinding environment = SceneRendererEnvironment.GetEnvironmentBinding(sceneObjects, run.First.WorldCenter, skybox?.CubeMapTexture, resources);

        commandList.SetPipeline(_renderer.InstancedPipeline(run.DoubleSided));
        _renderer.Environment.EnsureEnvironment(environment.Local, environment.Secondary, environment.Global, sampler);
        commandList.SetGraphicsResourceSet(3, _renderer._environmentSet!);
        commandList.SetGraphicsResourceSet(4, _renderer._shadowSet!);
        commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { view * projection, Matrix4x4.Identity });
        commandList.SetVertexBuffer(0, data.VertexBuffer);
        commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
        commandList.SetVertexBuffer(1, UploadInstances(commandList, run.Instances));
        commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
        VeldridMeshRendererData.MaterialSlot materialSlot = data.GetMaterialSlot(
            _renderer._graphicsDevice, commandList, run.Submesh.MaterialIndex, run.Material, _renderer.TextureLayout, _renderer.MaterialLayout, sampler, resources,
            run.ReceiveShadows, environment.Parameters, lightmapTextureName: string.Empty, lightmapRealtime: false);
        commandList.SetGraphicsResourceSet(1, materialSlot.TextureSet);
        commandList.SetGraphicsResourceSet(2, materialSlot.PropertiesSet);
        CountDraw((uint)run.Submesh.IndexCount, (uint)run.Instances.Count);
        commandList.DrawIndexed((uint)run.Submesh.IndexCount, (uint)run.Instances.Count, (uint)run.Submesh.IndexStart, 0, 0);
    }

    /// <summary>Packs one run's instances into the shared stream buffer and returns it for slot 1.</summary>
    private DeviceBuffer UploadInstances(CommandList commandList, IReadOnlyList<RenderInstance> instances)
    {
        EnsureInstanceBuffer(instances.Count);
        for (int i = 0; i < instances.Count; i++)
        {
            RenderInstance instance = instances[i];
            _instanceScratch[i] = InstanceData.FromMatrix(instance.Model, instance.Tint);
        }

        commandList.UpdateBuffer(_instanceBuffer!, 0, _instanceScratch.AsSpan(0, instances.Count));
        return _instanceBuffer!;
    }

    /// <summary>Packs one script run's instances into the shared stream buffer (§8 increment 6).</summary>
    private DeviceBuffer UploadInstances(CommandList commandList, IReadOnlyList<ScriptInstance> instances)
    {
        EnsureInstanceBuffer(instances.Count);
        for (int i = 0; i < instances.Count; i++)
        {
            ScriptInstance instance = instances[i];
            _instanceScratch[i] = InstanceData.FromMatrix(instance.Model, instance.Tint);
        }

        commandList.UpdateBuffer(_instanceBuffer!, 0, _instanceScratch.AsSpan(0, instances.Count));
        return _instanceBuffer!;
    }

    private void EnsureInstanceBuffer(int count)
    {
        if (_instanceBuffer is null || count > _instanceCapacity)
        {
            while (_instanceCapacity < count)
            {
                _instanceCapacity *= 2;
            }

            _instanceScratch = new InstanceData[_instanceCapacity];
            _instanceBuffer?.Dispose();
            _instanceBuffer = _renderer._graphicsDevice.ResourceFactory.CreateBuffer(
                new BufferDescription((uint)(InstanceData.SizeInBytes * _instanceCapacity), BufferUsage.VertexBuffer | BufferUsage.Dynamic));
        }
    }

    internal void DrawMaterial(
        CommandList commandList,
        Matrix4x4 view,
        Matrix4x4 projection,
        GameObject gameObject,
        MeshSubmesh submesh,
        Material material,
        VeldridMeshRendererData data,
        IResourceManager resources,
        Sampler sampler,
        bool transparent = false,
        EnvironmentProbeBinding environment = default,
        bool skinned = false)
    {
        commandList.SetPipeline(_renderer.MaterialPipeline(transparent, material.DoubleSided, skinned));
        _renderer.Environment.EnsureEnvironment(environment.Local, environment.Secondary, environment.Global, sampler);
        commandList.SetGraphicsResourceSet(3, _renderer._environmentSet!);
        commandList.SetGraphicsResourceSet(4, _renderer._shadowSet!);
        if (skinned)
            commandList.SetGraphicsResourceSet(5, data.GetBoneSet(_renderer._graphicsDevice.ResourceFactory, _renderer._boneLayout));
        Matrix4x4 model = gameObject.Transform.GetModelMatrix();
        commandList.UpdateBuffer(_renderer._mvpBuffer, 0, new[] { model * view * projection, model });
        commandList.SetVertexBuffer(0, data.VertexBuffer);
        commandList.SetIndexBuffer(data.IndexBuffer, IndexFormat.UInt32);
        commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
        VeldridMeshRendererData.MaterialSlot materialSlot = data.GetMaterialSlot(
            _renderer._graphicsDevice, commandList, submesh.MaterialIndex, material, _renderer.TextureLayout, _renderer.MaterialLayout, sampler, resources,
            gameObject.GetComponent<MeshRenderer>()?.ReceiveShadows ?? true, environment.Parameters,
            gameObject.GetComponent<MeshRenderer>()?.LightmapTextureName ?? string.Empty,
            gameObject.GetComponent<MeshRenderer>()?.LightmapRealtime ?? false);
        commandList.SetGraphicsResourceSet(1, materialSlot.TextureSet);
        commandList.SetGraphicsResourceSet(2, materialSlot.PropertiesSet);
        CountDraw((uint)submesh.IndexCount, 1u);
        commandList.DrawIndexed((uint)submesh.IndexCount, 1, (uint)submesh.IndexStart, 0, 0);
    }

    // The shared tiled-light entry stream, grown like the instance scratch because tile lists are the
    // scene's choice; the GPU buffer itself is allocated once at full capacity.
    private Vector4[] _tiledScratch = new Vector4[4096];
    private bool _warnedTiledTruncation;

    /// <summary>
    /// One frame's Forward+ assignment and light table, packed into the tiled structured buffer and uploaded;
    /// returns the header <see cref="UploadLighting"/> puts in the lighting buffer. Geometry spheres cover
    /// every enabled mesh renderer in the frame — the list's submeshes tightly, plus whole meshes for
    /// everything the list excluded (skinned, transparent) — because a tile with no geometry in it receives
    /// no lights and those objects still shade through this loop.
    /// </summary>
    private Vector4 UploadTiledLights(
        CommandList commandList, RenderList list, List<GameObject> objects, List<Light> lights,
        Matrix4x4 view, Matrix4x4 projection, ViewCuller culler, ShadowFrame shadows)
    {
        int width = Math.Max(1, (int)_renderer.Pipelines.FramebufferWidth);
        int height = Math.Max(1, (int)_renderer.Pipelines.FramebufferHeight);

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

        (float near, float far) = ForwardPlus.ClipPlanes(projection);
        ForwardPlus.CameraBasis camera = ForwardPlus.FromViewProjection(view, projection, near, far);
        (ForwardPlus.TileAssignment assignment, Vector4[] packed) = ForwardPlus.BuildTiledLights(
            camera, width, height, culler.Layers.CullingMask, lights, geometry, shadows, encodeBakeFlags: true);

        if (assignment.DroppedByBudget > 0)
        {
            Overcore.Core.Logging.Logger.Warning(
                $"[Forward+] {assignment.DroppedByBudget} local light(s) dropped by the {ForwardPlus.DefaultLightBudget}-light budget this frame.");
        }

        if (packed.Length == 0)
        {
            return Vector4.Zero;
        }

        int total = PackTiledEntries(packed, assignment);
        if (total == 0)
        {
            return Vector4.Zero;
        }

        commandList.UpdateBuffer(_renderer._tiledLightBuffer, 0, _tiledScratch.AsSpan(0, total));
        return new Vector4(assignment.Cols, assignment.Rows, packed.Length, 0f);
    }

    /// <summary>
    /// Packs table, tile table and tile lists into <see cref="_tiledScratch"/> as vec4 entries and returns the
    /// count written. Past the buffer's capacity a tile keeps the prefix of its list that fit, and the packing
    /// warns once — the same truncation contract as the OpenGL texture.
    /// </summary>
    private int PackTiledEntries(Vector4[] packedRows, ForwardPlus.TileAssignment assignment)
    {
        int tableEntries = packedRows.Length;
        int tileCount = assignment.Cols * assignment.Rows;
        int listCapacity = SceneRenderer.TiledLightCapacity - tableEntries - tileCount;
        if (listCapacity < 0)
        {
            WarnTiledTruncation();
            return 0;
        }

        int upper = tableEntries + tileCount + Math.Min(assignment.LightIndices.Length, listCapacity);
        if (_tiledScratch.Length < upper)
        {
            _tiledScratch = new Vector4[Math.Max(upper, _tiledScratch.Length * 2)];
        }

        packedRows.CopyTo(_tiledScratch, 0);

        int listBase = tableEntries + tileCount;
        int offset = 0;
        for (int tile = 0; tile < tileCount; tile++)
        {
            int available = assignment.TileOffsets[tile + 1] - assignment.TileOffsets[tile];
            int count = Math.Min(available, Math.Max(0, listCapacity - offset));
            if (count < available)
            {
                WarnTiledTruncation();
            }

            _tiledScratch[tableEntries + tile] = new Vector4(offset, count, 0f, 0f);
            int source = assignment.TileOffsets[tile];
            for (int k = 0; k < count; k++)
            {
                _tiledScratch[listBase + offset + k] = new Vector4(assignment.LightIndices[source + k], 0f, 0f, 0f);
            }

            offset += count;
        }

        return listBase + offset;
    }

    private void WarnTiledTruncation()
    {
        if (_warnedTiledTruncation)
        {
            return;
        }

        _warnedTiledTruncation = true;
        Overcore.Core.Logging.Logger.Warning(
            "[Forward+] Tiled light data exceeds the structured-buffer capacity; some tiles will miss local lights this frame.");
    }

    internal void UploadLighting(CommandList commandList, IEnumerable<Light> lights, Vector3 cameraPosition, SceneFog? fog, Vector4 tiledHeader, SceneStorm? storm = null, float stormTime = 0f)
    {
        Vector4[] data = new Vector4[11];
        data[0] = new Vector4(cameraPosition, 1f);
        Light[] activeLights = lights.Where(light => light.Enabled && light.GameObject is { ActiveInHierarchy: true }).ToArray();
        Light? directional = activeLights.FirstOrDefault(light => light.Type == LightType.Directional);
        if (directional is not null)
        {
            data[1] = new Vector4(-directional.Transform.Forward, directional.Intensity);
            data[2] = new Vector4(directional.Color, directional.AmbientStrength);
        }

        // Locals travel in the tiled structured buffer (UploadTiledLights); this vec4 only counts the
        // directional: has-directional, directional-baked, spare, spare.
        data[3] = new Vector4(directional is null ? 0f : 1f,
            directional?.ContributeToLightmap == true ? 1f : 0f, 0f, 0f);
        data[4] = tiledHeader;

        // Fog rides the lighting buffer's last two vec4s: colour+density, then linear
        // start/end, mode (0 exp², 1 exp, 2 linear) and the enabled flag the shader tests.
        if (fog is not null)
        {
            data[5] = new Vector4(fog.Color, fog.Density);
            data[6] = new Vector4(fog.StartDistance, fog.EndDistance, (float)fog.Mode, 1f);
        }

        // The debug channel rides the lighting buffer's last vec4 (x = the DebugView value): one compare per
        // fragment in the shader, and a frame drawn in any channel shows the input it names instead of the lit colour.
        data[7] = new Vector4((float)RenderDiagnostics.View, 0f, 0f, 0f);

        // The storm rides the lighting buffer's three vec4s after the debug channel: colour+density,
        // centre+eye radius+max haze, then the crackle clock — the OpenGL path's twin upload.
        if (storm is { IsActive: true })
        {
            data[8] = new Vector4(storm.Color, storm.Density);
            data[9] = new Vector4(storm.Center, storm.EyeRadius, storm.MaxHaze);
            data[10] = new Vector4(stormTime, 0f, 0f, 0f);
        }

        commandList.UpdateBuffer(_renderer._lightingBuffer, 0, data);
    }

    public void RenderOutline(CommandList commandList, Matrix4x4 view, Matrix4x4 projection, GameObject gameObject, dynamic backendData)
    {
        if (backendData is null) return;

        var transform = gameObject.Transform;
        const float outlineFactor = 1.05f;
        var outlineModelMatrix =
            Matrix4x4.CreateScale(transform.Scale * outlineFactor) *
            Matrix4x4.CreateFromQuaternion(transform.Rotation) *
            Matrix4x4.CreateTranslation(transform.Position);

        Matrix4x4 mvp = outlineModelMatrix * view * projection;
        commandList.UpdateBuffer(_renderer._mvpBuffer, 0, ref mvp);

        // A skinned mesh's buffer carries the bind pose now that the skinning runs on the GPU, so the outline
        // takes the skinned stage too — otherwise the selection silhouette stands in the bind pose.
        SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
        if (skinnedMesh?.Skeleton is { BoneCount: > 0 } skeleton && backendData is VeldridMeshRendererData typed)
        {
            typed.UpdatePalette(skeleton, gameObject.Transform.GetModelMatrix(), _renderer._graphicsDevice);
            commandList.SetPipeline(_renderer._skinnedOutlinePipeline);
            commandList.SetVertexBuffer(0, typed.VertexBuffer);
            commandList.SetIndexBuffer(typed.IndexBuffer, IndexFormat.UInt32);
            commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
            commandList.SetGraphicsResourceSet(1, typed.GetBoneSet(_renderer._graphicsDevice.ResourceFactory, _renderer._boneLayout));
            commandList.DrawIndexed(typed.IndexCount, 1, 0, 0, 0);
            return;
        }

        commandList.SetPipeline(_renderer._outlinePipeline);
        commandList.SetVertexBuffer(0, backendData.VertexBuffer);
        commandList.SetIndexBuffer(backendData.IndexBuffer, IndexFormat.UInt32);
        commandList.SetGraphicsResourceSet(0, _renderer._mvpResourceSet);
        commandList.DrawIndexed(backendData.IndexCount, 1, 0, 0, 0);
    }
}
