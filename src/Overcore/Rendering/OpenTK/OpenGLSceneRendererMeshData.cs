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

internal sealed class OpenGLSceneRendererMeshData
{
    private readonly OpenGLSceneRenderer _renderer;

    // Instanced data is keyed by mesh, not renderer: a run draws one mesh through many renderers, so building the
    // VAO per renderer would rebuild it per instance and defeat the point. Reference equality, like the groups in
    // the render list — shared mesh objects are the sharing unit.
    private readonly Dictionary<Mesh, OpenGLInstancedMeshData> _instancedData = new(ReferenceEqualityComparer.Instance);

    internal OpenGLSceneRendererMeshData(OpenGLSceneRenderer renderer) { _renderer = renderer; }

    internal OpenGLInstancedMeshData GetOrCreateInstancedData(Mesh mesh)
    {
        if (!_instancedData.TryGetValue(mesh, out OpenGLInstancedMeshData? data))
        {
            data = new OpenGLInstancedMeshData(mesh);
            _instancedData.Add(mesh, data);
        }

        return data;
    }

    /// <summary>Disposes the mesh-keyed instanced cache — the renderer owns it, unlike the per-renderer data above.</summary>
    internal void DisposeInstancedData()
    {
        foreach (OpenGLInstancedMeshData data in _instancedData.Values)
        {
            data.Dispose();
        }

        _instancedData.Clear();
    }

    internal OpenGLSkinnedMeshData GetOrCreateSkinnedData(MeshRenderer renderer, Skeleton skeleton)
    {
        // Keyed off the renderer, like the static data: a clone drops it in OnInstantiated and builds its own.
        if (renderer.SkinnedBackendData is OpenGLSkinnedMeshData existing && existing.BoneCapacity == skeleton.BoneCount)
        {
            return existing;
        }

        (renderer.SkinnedBackendData as IDisposable)?.Dispose();

        OpenGLSkinnedMeshData created = new(renderer.Mesh, skeleton.BoneCount, OpenGLSceneRenderer.BoneTextureUnit);
        renderer.SkinnedBackendData = created;

        return created;
    }

    internal OpenGLMeshRendererData GetOrCreateBackendData(MeshRenderer mr)
    {
        if (mr.BackendData is OpenGLMeshRendererData d)
        {
            return d;
        }

        var nd = new OpenGLMeshRendererData(mr.Mesh);
        mr.BackendData = nd;
        return nd;
    }
}
