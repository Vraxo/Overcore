using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

public static partial class Physics
{
    /// <summary>
    /// Prepares a mesh's shared cooking result during a loading screen. Concave cooking validates and indexes the
    /// source triangles; convex cooking also computes and copies the hull used by queries. Registered Bepu shapes
    /// still allocate their own native buffers.
    /// </summary>
    /// <returns>True when the selection produced at least one usable triangle.</returns>
    public static bool BakeMesh(
        Mesh mesh,
        bool convex,
        MeshColliderCookingOptions cookingOptions = MeshColliderCookingOptions.Everything,
        int submeshMask = ~0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return CollisionMeshCooker.Cook(mesh, cookingOptions, submeshMask, convex).TriangleCount > 0;
    }
}
