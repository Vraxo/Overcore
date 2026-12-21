using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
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
    internal SceneRendererRenderPass(SceneRenderer renderer) { _renderer = renderer; }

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
        ViewCuller? culler = null)
    {
        ViewCuller visible = culler ?? ViewCuller.Everything;
        commandList.SetPipeline(_renderer._pipeline);
        _renderer.Environment.EnsureShadowSet(shadowMap, localShadowMap);
        UploadLighting(commandList, lights, cameraPosition, fog);
        _renderer.Shadows.UploadShadowProperties(commandList, shadowFrame, cameraForward);
        _renderer.Shadows.UploadLocalShadowProperties(commandList, shadowFrame);
        commandList.SetGraphicsResourceSet(4, _renderer._shadowSet!);
        List<SceneRenderer.TransparentDraw> transparentDraws = [];
        List<GameObject> sceneObjects = [.. scene];

        foreach (GameObject gameObject in sceneObjects)
        {
            MeshRenderer? meshRenderer = gameObject.GetComponent<MeshRenderer>();
            if (!gameObject.ActiveInHierarchy || gameObject.GetComponent<Skybox>() is not null ||
                meshRenderer?.Mesh is null || !meshRenderer.Enabled || !ShadowCasters.IsVisible(gameObject))
                continue;

            Matrix4x4 worldMatrix = gameObject.Transform.GetModelMatrix();
            if (!visible.IsVisible(gameObject, meshRenderer.Mesh.AABB, worldMatrix))
                continue;

            VeldridMeshRendererData data = backendDataProvider(meshRenderer);
            SkinnedMesh? skinnedMesh = gameObject.GetComponent<SkinnedMesh>();
            bool skinned = skinnedMesh?.Skeleton is { BoneCount: > 0 };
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
                else
                {
                    DrawMaterial(commandList, view, projection, gameObject, submesh, material, data, resources, sampler, environment: environment, skinned: skinned);
                }
            }
        }

        foreach (SceneRenderer.TransparentDraw draw in transparentDraws.OrderByDescending(draw => draw.ViewDepth))
            DrawMaterial(commandList, view, projection, draw.GameObject, draw.Submesh, draw.Material, draw.BackendData, resources, sampler,
                transparent: true, environment: draw.Environment, skinned: draw.Skinned);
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
        commandList.SetPipeline(transparent
            ? material.DoubleSided
                ? skinned ? _renderer._skinnedTransparentDoubleSidedPipeline : _renderer._transparentDoubleSidedPipeline
                : skinned ? _renderer._skinnedTransparentPipeline : _renderer._transparentPipeline
            : material.DoubleSided
                ? skinned ? _renderer._skinnedDoubleSidedPipeline : _renderer._doubleSidedPipeline
                : skinned ? _renderer._skinnedPipeline : _renderer._pipeline);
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
        commandList.DrawIndexed((uint)submesh.IndexCount, 1, (uint)submesh.IndexStart, 0, 0);
    }

    internal void UploadLighting(CommandList commandList, IEnumerable<Light> lights, Vector3 cameraPosition, SceneFog? fog)
    {
        Vector4[] data = new Vector4[30];
        data[0] = new Vector4(cameraPosition, 1f);
        Light[] activeLights = lights.Where(light => light.Enabled && light.GameObject is { ActiveInHierarchy: true }).ToArray();
        Light? directional = activeLights.FirstOrDefault(light => light.Type == LightType.Directional);
        if (directional is not null)
        {
            data[1] = new Vector4(-directional.Transform.Forward, directional.Intensity);
            data[2] = new Vector4(directional.Color, directional.AmbientStrength);
        }

        Light[] points = activeLights.Where(light => light.Type == LightType.Point).Take(4).ToArray();
        Light[] spots = activeLights.Where(light => light.Type == LightType.Spot).Take(4).ToArray();
        data[3] = new Vector4(directional is null ? 0f : 1f, points.Length, spots.Length,
            directional?.ContributeToLightmap == true ? 1f : 0f);
        for (int i = 0; i < points.Length; i++)
        {
            Light light = points[i];
            data[4 + i] = new Vector4(light.Transform.WorldPosition, light.Range);
            data[8 + i] = new Vector4(light.Color, light.ContributeToLightmap ? -MathF.Abs(light.Intensity) : MathF.Abs(light.Intensity));
        }
        for (int i = 0; i < spots.Length; i++)
        {
            Light light = spots[i];
            data[12 + i] = new Vector4(light.Transform.WorldPosition, light.Range);
            data[16 + i] = new Vector4(light.Transform.Forward, MathF.Cos(light.OuterConeAngle * MathF.PI / 180f));
            data[20 + i] = new Vector4(light.Color, light.ContributeToLightmap ? -MathF.Abs(light.Intensity) : MathF.Abs(light.Intensity));
            data[24 + i] = new Vector4(MathF.Cos(light.InnerConeAngle * MathF.PI / 180f), 0f, 0f, 0f);
        }

        // Fog rides the lighting buffer's last two vec4s: colour+density, then linear
        // start/end, mode (0 exp², 1 exp, 2 linear) and the enabled flag the shader tests.
        if (fog is not null)
        {
            data[28] = new Vector4(fog.Color, fog.Density);
            data[29] = new Vector4(fog.StartDistance, fog.EndDistance, (float)fog.Mode, 1f);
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
