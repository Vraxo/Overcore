using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>
/// Generates mesh colliders for imported render objects.
/// </summary>
public static class ModelColliderGenerator
{
    /// <summary>Adds mesh collision to every imported render object, returning the number of components created.</summary>
    /// <remarks>
    /// This is an explicit import choice rather than an unconditional default: detailed skinned characters and foliage
    /// often want primitives or no collision, while static architecture benefits from exact triangles. The generated
    /// component references the same immutable mesh instance as its renderer, so CPU cooking can be shared.
    /// </remarks>
    public static int GenerateMeshColliders(ImportedModel model, bool convex = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        int created = 0;
        IEnumerable<GameObject> objects = model.ObjectsByPath.Values.Select(value => value.GameObject)
            .Concat(model.Orphans)
            .Distinct();
        foreach (GameObject gameObject in objects)
        {
            if (gameObject.GetComponent<MeshCollider>() is not null
                || gameObject.GetComponent<MeshRenderer>() is not { } renderer)
            {
                continue;
            }

            gameObject.AddComponent(new MeshCollider
            {
                SharedMesh = renderer.Mesh,
                MeshName = renderer.MeshName,
                UseRenderMesh = true,
                Convex = convex
            });
            created++;
        }

        return created;
    }
}
