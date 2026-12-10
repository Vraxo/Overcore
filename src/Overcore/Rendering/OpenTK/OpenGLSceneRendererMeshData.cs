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
    internal OpenGLSceneRendererMeshData(OpenGLSceneRenderer renderer) { _renderer = renderer; }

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
