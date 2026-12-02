using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Overcore.Components;
using System.Numerics;
using System.Runtime.CompilerServices;
using Mesh = Overcore.Components.Mesh;

namespace Overcore.Core.Physics;

/// <summary>One cooked triangle, with its number in the source mesh's index buffer preserved.</summary>
internal readonly struct CollisionTriangle
{
    public required Vector3 A { get; init; }
    public required Vector3 B { get; init; }
    public required Vector3 C { get; init; }
    public required Vector3 Normal { get; init; }
    public required int SourceIndex { get; init; }
}

/// <summary>
/// Immutable CPU cooking output shared by mesh colliders. Native Bepu buffers are deliberately not kept here: each
/// registered shape owns and disposes those, while this managed geometry and its BVH can safely outlive any instance.
/// </summary>
internal sealed class CookedCollisionMesh
{
    private const int LeafSize = 8;

    private readonly struct BvhNode
    {
        public required Vector3 Min { get; init; }
        public required Vector3 Max { get; init; }
        public required int Left { get; init; }
        public required int Right { get; init; }
        public required int Start { get; init; }
        public required int Count { get; init; }
        public bool IsLeaf => Left < 0;
    }

    private readonly BvhNode[] _nodes;
    private readonly int[] _order;

    private CookedCollisionMesh(
        Vector3[] hullPoints,
        CollisionTriangle[] triangles,
        int selectedTriangleCount,
        int degenerateTriangleCount,
        bool isClosed)
    {
        HullPoints = hullPoints;
        Triangles = triangles;
        SelectedTriangleCount = selectedTriangleCount;
        DegenerateTriangleCount = degenerateTriangleCount;
        IsClosed = isClosed;

        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (CollisionTriangle triangle in triangles)
        {
            min = Vector3.Min(min, Vector3.Min(triangle.A, Vector3.Min(triangle.B, triangle.C)));
            max = Vector3.Max(max, Vector3.Max(triangle.A, Vector3.Max(triangle.B, triangle.C)));
        }

        LocalBounds = triangles.Length == 0
            ? new BoundingBox { Min = Vector3.Zero, Max = Vector3.Zero }
            : new BoundingBox { Min = min, Max = max };

        (_nodes, _order) = BuildBvh(triangles);
    }

    public Vector3[] HullPoints { get; }
    public CollisionTriangle[] Triangles { get; }
    public BoundingBox LocalBounds { get; }
    public int TriangleCount => Triangles.Length;
    public int SelectedTriangleCount { get; }
    public int DegenerateTriangleCount { get; }
    public bool IsClosed { get; }

    internal static CookedCollisionMesh Create(
        Vector3[] hullPoints,
        CollisionTriangle[] triangles,
        int selectedTriangleCount,
        int degenerateTriangleCount,
        bool isClosed) => new(hullPoints, triangles, selectedTriangleCount, degenerateTriangleCount, isClosed);

    /// <summary>Adds leaves whose local bounds overlap the supplied local AABB. Indices address <see cref="Triangles"/>.</summary>
    public void CollectOverlapCandidates(Vector3 min, Vector3 max, List<int> results)
    {
        results.Clear();
        if (_nodes.Length == 0)
        {
            return;
        }

        int[] stack = new int[Math.Max(16, _nodes.Length)];
        int count = 1;
        stack[0] = 0;
        while (count > 0)
        {
            BvhNode node = _nodes[stack[--count]];
            if (!Overlaps(node.Min, node.Max, min, max))
            {
                continue;
            }

            if (node.IsLeaf)
            {
                int end = node.Start + node.Count;
                for (int index = node.Start; index < end; index++)
                {
                    results.Add(_order[index]);
                }

                continue;
            }

            stack[count++] = node.Left;
            stack[count++] = node.Right;
        }
    }

    /// <summary>Casts a local-space ray using Bepu's one-sided triangle test.</summary>
    public bool Raycast(
        Vector3 origin,
        Vector3 direction,
        float maximumDistance,
        out float distance,
        out Vector3 normal,
        out int sourceTriangleIndex,
        bool flipWinding = false)
    {
        distance = maximumDistance;
        normal = Vector3.Zero;
        sourceTriangleIndex = -1;
        if (_nodes.Length == 0 || direction.LengthSquared() < 1.0e-20f)
        {
            return false;
        }

        bool found = false;
        int[] stack = new int[Math.Max(16, _nodes.Length)];
        int count = 1;
        stack[0] = 0;
        while (count > 0)
        {
            BvhNode node = _nodes[stack[--count]];
            if (!RayOverlaps(origin, direction, distance, node.Min, node.Max))
            {
                continue;
            }

            if (!node.IsLeaf)
            {
                stack[count++] = node.Left;
                stack[count++] = node.Right;
                continue;
            }

            int end = node.Start + node.Count;
            for (int index = node.Start; index < end; index++)
            {
                int triangleIndex = _order[index];
                CollisionTriangle triangle = Triangles[triangleIndex];
                Vector3 b = flipWinding ? triangle.C : triangle.B;
                Vector3 c = flipWinding ? triangle.B : triangle.C;
                if (Triangle.RayTest(triangle.A, b, c, origin, direction,
                        out float t, out Vector3 triangleNormal)
                    && t >= 0f && t <= distance)
                {
                    found = true;
                    distance = t;
                    normal = triangleNormal;
                    sourceTriangleIndex = triangle.SourceIndex;
                }
            }
        }

        return found;
    }

    /// <summary>A two-sided parity test used only for closed-mesh point containment.</summary>
    public bool Contains(Vector3 localPoint)
    {
        if (!IsClosed)
        {
            return false;
        }

        // An irrational-looking direction avoids the axis-aligned edge/vertex coincidences common in authored meshes.
        Vector3 direction = Vector3.Normalize(new Vector3(1f, 0.371f, 0.113f));
        int crossings = 0;
        foreach (CollisionTriangle triangle in Triangles)
        {
            if (TwoSidedRayTest(triangle, localPoint, direction, out float t) && t > 1.0e-6f)
            {
                crossings++;
            }
        }

        return (crossings & 1) != 0;
    }

    private static (BvhNode[] Nodes, int[] Order) BuildBvh(CollisionTriangle[] triangles)
    {
        if (triangles.Length == 0)
        {
            return ([], []);
        }

        List<int> order = [.. Enumerable.Range(0, triangles.Length)];
        List<BvhNode> nodes = new(triangles.Length * 2);
        BuildNode(triangles, order, 0, triangles.Length, nodes);
        return ([.. nodes], [.. order]);
    }

    private static int BuildNode(
        CollisionTriangle[] triangles,
        List<int> order,
        int start,
        int count,
        List<BvhNode> nodes)
    {
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        Vector3 centroidMin = new(float.MaxValue);
        Vector3 centroidMax = new(float.MinValue);
        int end = start + count;
        for (int index = start; index < end; index++)
        {
            CollisionTriangle triangle = triangles[order[index]];
            Vector3 triangleMin = Vector3.Min(triangle.A, Vector3.Min(triangle.B, triangle.C));
            Vector3 triangleMax = Vector3.Max(triangle.A, Vector3.Max(triangle.B, triangle.C));
            Vector3 centroid = (triangleMin + triangleMax) * 0.5f;
            min = Vector3.Min(min, triangleMin);
            max = Vector3.Max(max, triangleMax);
            centroidMin = Vector3.Min(centroidMin, centroid);
            centroidMax = Vector3.Max(centroidMax, centroid);
        }

        int nodeIndex = nodes.Count;
        nodes.Add(default);
        if (count <= LeafSize)
        {
            nodes[nodeIndex] = new BvhNode
            {
                Min = min,
                Max = max,
                Left = -1,
                Right = -1,
                Start = start,
                Count = count
            };
            return nodeIndex;
        }

        Vector3 extent = centroidMax - centroidMin;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        order.Sort(start, count, Comparer<int>.Create((left, right) =>
            Component(Centroid(triangles[left]), axis).CompareTo(Component(Centroid(triangles[right]), axis))));

        int half = count / 2;
        int left = BuildNode(triangles, order, start, half, nodes);
        int right = BuildNode(triangles, order, start + half, count - half, nodes);
        nodes[nodeIndex] = new BvhNode
        {
            Min = min,
            Max = max,
            Left = left,
            Right = right,
            Start = 0,
            Count = 0
        };
        return nodeIndex;
    }

    private static Vector3 Centroid(CollisionTriangle triangle) => (triangle.A + triangle.B + triangle.C) / 3f;

    private static float Component(Vector3 value, int axis) => axis == 0 ? value.X : axis == 1 ? value.Y : value.Z;

    private static bool Overlaps(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB) =>
        minA.X <= maxB.X && maxA.X >= minB.X
        && minA.Y <= maxB.Y && maxA.Y >= minB.Y
        && minA.Z <= maxB.Z && maxA.Z >= minB.Z;

    private static bool RayOverlaps(
        Vector3 origin,
        Vector3 direction,
        float maximumDistance,
        Vector3 min,
        Vector3 max)
    {
        float near = 0f;
        float far = maximumDistance;
        for (int axis = 0; axis < 3; axis++)
        {
            float o = Component(origin, axis);
            float d = Component(direction, axis);
            float axisMin = Component(min, axis);
            float axisMax = Component(max, axis);
            if (MathF.Abs(d) < 1.0e-12f)
            {
                if (o < axisMin || o > axisMax)
                {
                    return false;
                }

                continue;
            }

            float inverse = 1f / d;
            float t0 = (axisMin - o) * inverse;
            float t1 = (axisMax - o) * inverse;
            if (t0 > t1)
            {
                (t0, t1) = (t1, t0);
            }

            near = MathF.Max(near, t0);
            far = MathF.Min(far, t1);
            if (near > far)
            {
                return false;
            }
        }

        return far >= 0f;
    }

    private static bool TwoSidedRayTest(
        CollisionTriangle triangle,
        Vector3 origin,
        Vector3 direction,
        out float distance)
    {
        const float epsilon = 1.0e-7f;
        Vector3 edge1 = triangle.B - triangle.A;
        Vector3 edge2 = triangle.C - triangle.A;
        Vector3 p = Vector3.Cross(direction, edge2);
        float determinant = Vector3.Dot(edge1, p);
        if (MathF.Abs(determinant) < epsilon)
        {
            distance = 0f;
            return false;
        }

        float inverse = 1f / determinant;
        Vector3 t = origin - triangle.A;
        float u = Vector3.Dot(t, p) * inverse;
        if (u < -epsilon || u > 1f + epsilon)
        {
            distance = 0f;
            return false;
        }

        Vector3 q = Vector3.Cross(t, edge1);
        float v = Vector3.Dot(direction, q) * inverse;
        if (v < -epsilon || u + v > 1f + epsilon)
        {
            distance = 0f;
            return false;
        }

        distance = Vector3.Dot(edge2, q) * inverse;
        return true;
    }
}

/// <summary>Validated, source-mapped mesh cooking and its asset-lifetime cache.</summary>
internal static class CollisionMeshCooker
{
    private readonly record struct CookKey(MeshColliderCookingOptions Options, int SubmeshMask, bool Convex);

    private static readonly ConditionalWeakTable<Mesh, Dictionary<CookKey, CookedCollisionMesh>> Cache = new();
    private static readonly object Sync = new();

    public static CookedCollisionMesh Cook(
        Mesh mesh,
        MeshColliderCookingOptions options,
        int submeshMask,
        bool convex = false)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        CookKey key = new(options, submeshMask, convex);
        lock (Sync)
        {
            Dictionary<CookKey, CookedCollisionMesh> entries = Cache.GetOrCreateValue(mesh);
            if (!entries.TryGetValue(key, out CookedCollisionMesh? cooked))
            {
                cooked = CookCore(mesh, options, submeshMask, convex);
                entries.Add(key, cooked);
            }

            return cooked;
        }
    }

    public static void Invalidate(Mesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        lock (Sync)
        {
            Cache.Remove(mesh);
        }
    }

    private static CookedCollisionMesh CookCore(
        Mesh mesh,
        MeshColliderCookingOptions options,
        int submeshMask,
        bool convex)
    {
        bool clean = options.HasFlag(MeshColliderCookingOptions.EnableMeshCleaning);
        bool weld = options.HasFlag(MeshColliderCookingOptions.WeldColocatedVertices);
        Dictionary<Vector3, int> welded = [];
        List<Vector3> points = [];
        int nextTopologyPoint = 0;
        Dictionary<Vector3, int> hullPointIndices = [];
        Dictionary<(int, int), int> edges = [];
        List<CollisionTriangle> triangles = [];
        int selected = 0;
        int degenerates = 0;

        for (int submeshIndex = 0; submeshIndex < mesh.Submeshes.Count; submeshIndex++)
        {
            // The public mask is an Int32, just like Unity's. Higher submeshes cannot be selected by it.
            if (submeshIndex >= 32 || (submeshMask & (1 << submeshIndex)) == 0)
            {
                continue;
            }

            MeshSubmesh submesh = mesh.Submeshes[submeshIndex];
            long end = Math.Min((long)submesh.IndexStart + submesh.IndexCount, mesh.Indices.Length);
            long first = Math.Max(0, submesh.IndexStart);
            for (long index = first; index + 2 < end; index += 3)
            {
                selected++;
                uint ia = mesh.Indices[index];
                uint ib = mesh.Indices[index + 1];
                uint ic = mesh.Indices[index + 2];
                if (ia >= (uint)mesh.Vertices.Length || ib >= (uint)mesh.Vertices.Length || ic >= (uint)mesh.Vertices.Length)
                {
                    degenerates++;
                    continue;
                }

                Vector3 a = mesh.Vertices[ia].Position;
                Vector3 b = mesh.Vertices[ib].Position;
                Vector3 c = mesh.Vertices[ic].Position;
                if (!Finite(a) || !Finite(b) || !Finite(c))
                {
                    degenerates++;
                    continue;
                }

                Vector3 cross = Vector3.Cross(c - a, b - a);
                float areaSquared = cross.LengthSquared();
                // Exactly degenerate data is malformed regardless of cleaning. Cleaning additionally removes tiny slivers.
                if (areaSquared <= 1.0e-20f || (clean && areaSquared <= 1.0e-12f))
                {
                    degenerates++;
                    continue;
                }

                int vertexA;
                int vertexB;
                int vertexC;
                if (weld)
                {
                    vertexA = Weld(a, welded, points);
                    vertexB = Weld(b, welded, points);
                    vertexC = Weld(c, welded, points);
                }
                else
                {
                    // Hull construction still benefits from unique positions, but unwelded topology keeps UV/normal
                    // seams distinct. This makes the option observable to closed-surface containment as intended.
                    AddHullPoint(a, hullPointIndices, points);
                    AddHullPoint(b, hullPointIndices, points);
                    AddHullPoint(c, hullPointIndices, points);
                    vertexA = nextTopologyPoint++;
                    vertexB = nextTopologyPoint++;
                    vertexC = nextTopologyPoint++;
                }

                AddEdge(edges, vertexA, vertexB);
                AddEdge(edges, vertexB, vertexC);
                AddEdge(edges, vertexC, vertexA);
                triangles.Add(new CollisionTriangle
                {
                    A = a,
                    B = b,
                    C = c,
                    Normal = Vector3.Normalize(cross),
                    SourceIndex = checked((int)(index / 3))
                });
            }
        }

        // Both paths leave a unique position set for hull generation; only their topology IDs differ.
        bool closed = triangles.Count > 0 && edges.Count > 0 && edges.Values.All(count => count == 2);
        CookedCollisionMesh surface = CookedCollisionMesh.Create(
            [.. points], [.. triangles], selected, degenerates, closed);
        return convex ? CookConvex(surface) : surface;
    }

    /// <summary>
    /// Copies Bepu's generated hull faces into immutable managed data. The convex query path therefore sees the same
    /// hull as the solver instead of accidentally testing the source mesh's concave triangle soup. Native allocations
    /// are temporary and local to cooking; registered shapes still own their own pools and buffers.
    /// </summary>
    private static CookedCollisionMesh CookConvex(CookedCollisionMesh surface)
    {
        if (surface.HullPoints.Length < 4)
        {
            return EmptyConvex(surface);
        }

        BufferPool pool = new();
        try
        {
            ConvexHull hull = new(surface.HullPoints, pool, out Vector3 center);
            List<Vector3> points = [];
            List<CollisionTriangle> triangles = [];
            for (int faceIndex = 0; faceIndex < hull.FaceToVertexIndicesStart.Length; faceIndex++)
            {
                hull.GetVertexIndicesForFace(faceIndex, out Buffer<HullVertexIndex> face);
                if (face.Length < 3)
                {
                    continue;
                }

                hull.GetPoint(face[0], out Vector3 first);
                first += center;
                for (int index = 1; index + 1 < face.Length; index++)
                {
                    hull.GetPoint(face[index], out Vector3 second);
                    hull.GetPoint(face[index + 1], out Vector3 third);
                    second += center;
                    third += center;
                    AddUnique(points, first);
                    AddUnique(points, second);
                    AddUnique(points, third);
                    // Hull faces are counterclockwise in right-handed space; Bepu triangles use the opposite winding.
                    Vector3 normal = Vector3.Normalize(Vector3.Cross(second - first, third - first));
                    triangles.Add(new CollisionTriangle
                    {
                        A = first,
                        B = third,
                        C = second,
                        Normal = normal,
                        SourceIndex = -1
                    });
                }
            }

            hull.Dispose(pool);
            return triangles.Count == 0
                ? EmptyConvex(surface)
                : CookedCollisionMesh.Create(
                    [.. points], [.. triangles], surface.SelectedTriangleCount,
                    surface.DegenerateTriangleCount, isClosed: true);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return EmptyConvex(surface);
        }
        finally
        {
            // Clear also covers a partially constructed hull after invalid input; a successful hull was already returned
            // above, and Clear is idempotent for those returned buffers.
            pool.Clear();
        }
    }

    private static CookedCollisionMesh EmptyConvex(CookedCollisionMesh surface) =>
        CookedCollisionMesh.Create([], [], surface.SelectedTriangleCount, surface.DegenerateTriangleCount, isClosed: false);

    private static void AddUnique(List<Vector3> points, Vector3 point)
    {
        if (!points.Contains(point))
        {
            points.Add(point);
        }
    }

    private static int Weld(Vector3 point, Dictionary<Vector3, int> indices, List<Vector3> points)
    {
        if (indices.TryGetValue(point, out int index))
        {
            return index;
        }

        index = points.Count;
        indices.Add(point, index);
        points.Add(point);
        return index;
    }

    private static int AddHullPoint(Vector3 point, Dictionary<Vector3, int> indices, List<Vector3> points) =>
        Weld(point, indices, points);

    private static void AddEdge(Dictionary<(int, int), int> edges, int a, int b)
    {
        (int, int) key = a < b ? (a, b) : (b, a);
        edges[key] = edges.GetValueOrDefault(key) + 1;
    }

    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
