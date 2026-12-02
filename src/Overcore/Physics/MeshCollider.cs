using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Overcore.Attributes;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>Preprocessing switches for a <see cref="MeshCollider"/>, with Unity-compatible names and values.</summary>
[Flags]
public enum MeshColliderCookingOptions
{
    None = 0,
    CookForFasterSimulation = 2,
    EnableMeshCleaning = 4,
    WeldColocatedVertices = 8,
    UseFastMidphase = 16,
    Everything = CookForFasterSimulation | EnableMeshCleaning | WeldColocatedVertices | UseFastMidphase
}

/// <summary>
/// A collider cooked from arbitrary triangles: a concave surface for environments, or a convex hull for dynamic bodies.
/// </summary>
public sealed class MeshCollider : Collider
{
    private Mesh? _sharedMesh;
    private bool _useRenderMesh = true;
    private bool _convex;
    private MeshColliderCookingOptions _cookingOptions = MeshColliderCookingOptions.Everything;
    private int _submeshMask = ~0;
    private string _meshName = string.Empty;

    private ConvexHull? _lastConvexHull;
    private BepuPhysics.Collidables.Mesh? _lastMesh;

    /// <summary>The mesh to cook. When null, <see cref="UseRenderMesh"/> permits a co-located renderer's mesh.</summary>
    [HideInInspector]
    public Mesh? SharedMesh
    {
        get => _sharedMesh;
        set
        {
            if (ReferenceEquals(_sharedMesh, value))
            {
                return;
            }

            _sharedMesh = value;
            InvalidateCooked();
            RefreshShape();
        }
    }

    /// <summary>The asset key serialized into scenes and prefabs.</summary>
    [DragDropTarget("ASSET_PATH_MESH")]
    public string MeshName
    {
        get => _meshName;
        set
        {
            string name = value ?? string.Empty;
            if (_meshName == name)
            {
                return;
            }

            _meshName = name;
            RefreshShape();
        }
    }

    /// <summary>Whether an unassigned collider may use a co-located <see cref="MeshRenderer.Mesh"/>.</summary>
    public bool UseRenderMesh
    {
        get => _useRenderMesh;
        set
        {
            if (_useRenderMesh == value)
            {
                return;
            }

            _useRenderMesh = value;
            InvalidateCooked();
            RefreshShape();
        }
    }

    /// <summary>Build a convex hull rather than a concave triangle surface. Dynamic bodies require this.</summary>
    public bool Convex
    {
        get => _convex;
        set
        {
            if (_convex == value)
            {
                return;
            }

            _convex = value;
            RefreshShape();
        }
    }

    /// <summary>How source geometry is validated and prepared.</summary>
    public MeshColliderCookingOptions CookingOptions
    {
        get => _cookingOptions;
        set
        {
            if (_cookingOptions == value)
            {
                return;
            }

            _cookingOptions = value;
            InvalidateCooked();
            RefreshShape();
        }
    }

    /// <summary>Bit <c>n</c> includes submesh ordinal <c>n</c>; -1 cooks every submesh.</summary>
    public int SubmeshMask
    {
        get => _submeshMask;
        set
        {
            if (_submeshMask == value)
            {
                return;
            }

            _submeshMask = value;
            InvalidateCooked();
            RefreshShape();
        }
    }

    /// <summary>Number of usable triangles in the shared cooking result.</summary>
    [HideInInspector]
    public int CookedTriangleCount => GetCookedMesh()?.TriangleCount ?? 0;

    /// <summary>Number of source triangles rejected as invalid or degenerate.</summary>
    [HideInInspector]
    public int DegenerateTriangleCount => GetCookedMesh()?.DegenerateTriangleCount ?? 0;

    internal override string ShapeName => Convex ? "Convex mesh collider" : "Mesh collider";

    /// <summary>The hull's recentering translation, in the collider's scaled local coordinates.</summary>
    internal override Vector3 BepuShapeCenterOffset => _shapeCenterOffset;
    private Vector3 _shapeCenterOffset;

    /// <summary>
    /// Invalidates this mesh's cached data after an in-place procedural edit and rebuilds a registered shape.
    /// </summary>
    public void Recook()
    {
        Mesh? mesh = ResolveMesh();
        if (mesh is not null)
        {
            CollisionMeshCooker.Invalidate(mesh);
        }

        MeshCollider[] affected = PhysicsSystem.Active?.Colliders
            .OfType<MeshCollider>()
            .Where(collider => !ReferenceEquals(collider, this) && ReferenceEquals(collider.ResolveMesh(), mesh))
            .ToArray() ?? [];
        InvalidateCooked();
        RefreshShape();
        foreach (MeshCollider collider in affected)
        {
            collider.InvalidateCooked();
            collider.RefreshShape();
        }
    }

    internal CookedCollisionMesh? GetCookedMesh()
    {
        Mesh? mesh = ResolveMesh();
        // Always ask the asset cache for the current generation. A per-component memo would leave siblings using the
        // old geometry after Recook invalidated a procedural mesh they share.
        return mesh is null ? null : CollisionMeshCooker.Cook(mesh, CookingOptions, SubmeshMask, Convex);
    }

    internal static Vector3 SafeScale(Vector3 scale) => new(
        SafeComponent(scale.X),
        SafeComponent(scale.Y),
        SafeComponent(scale.Z));

    internal static bool FlipsWinding(Vector3 scale) =>
        (scale.X < 0f) ^ (scale.Y < 0f) ^ (scale.Z < 0f);

    internal override TypedIndex? AddBepuShape(Shapes shapes, BufferPool pool, Vector3 scale)
    {
        _lastConvexHull = null;
        _lastMesh = null;
        _shapeCenterOffset = Vector3.Zero;
        CookedCollisionMesh? cooked = GetCookedMesh();
        if (cooked is null || cooked.TriangleCount == 0)
        {
            return null;
        }

        Vector3 safeScale = SafeScale(scale);
        if (Convex)
        {
            Vector3[] points = new Vector3[cooked.HullPoints.Length];
            for (int index = 0; index < points.Length; index++)
            {
                points[index] = cooked.HullPoints[index] * safeScale;
            }

            try
            {
                ConvexHull hull = new(points, pool, out Vector3 center);
                _lastConvexHull = hull;
                _shapeCenterOffset = center;
                return shapes.Add(hull);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                Logger.Warning($"[MeshCollider] Cannot build a convex hull on '{OwnerName}': {exception.Message}");
                return null;
            }
        }

        pool.Take(cooked.TriangleCount, out Buffer<Triangle> triangles);
        try
        {
            for (int index = 0; index < cooked.TriangleCount; index++)
            {
                CollisionTriangle source = cooked.Triangles[index];
                triangles[index] = new Triangle(source.A, source.B, source.C);
            }

            BepuPhysics.Collidables.Mesh mesh = new(triangles, safeScale, pool);
            _lastMesh = mesh;
            return shapes.Add(mesh);
        }
        catch
        {
            // If the Mesh constructor failed before taking ownership of the triangle buffer, it must not leak. Once
            // constructed, its Dispose returns both the triangles and tree; the boolean records that hand-off.
            if (_lastMesh is null)
            {
                pool.Return(ref triangles);
            }

            throw;
        }
    }

    internal override BodyInertia ComputeInertia(float mass, Vector3 scale)
    {
        if (_lastConvexHull is { } hull)
        {
            return hull.ComputeInertia(mass);
        }

        if (_lastMesh is { } mesh)
        {
            return mesh.ComputeOpenInertia(mass);
        }

        // A body never asks for inertia after a failed shape build. Keeping this failure explicit catches a lifecycle
        // regression rather than silently manufacturing a zero-inertia dynamic body.
        throw new InvalidOperationException("The mesh shape must be created before its inertia is computed.");
    }

    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _lastConvexHull = null;
        _lastMesh = null;
        _shapeCenterOffset = Vector3.Zero;
        // Immutable managed cooking output is safe for a clone to share; native Bepu handles are not.
    }

    internal Mesh? ResolveMesh()
    {
        if (SharedMesh is not null)
        {
            return SharedMesh;
        }

        return UseRenderMesh ? GameObject?.GetComponent<MeshRenderer>()?.Mesh : null;
    }

    private void InvalidateCooked()
    {
        _lastConvexHull = null;
        _lastMesh = null;
        _shapeCenterOffset = Vector3.Zero;
    }

    private static float SafeComponent(float value)
    {
        const float minimum = 1.0e-6f;
        if (!float.IsFinite(value) || MathF.Abs(value) < minimum)
        {
            return minimum;
        }

        return value;
    }
}
