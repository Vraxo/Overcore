using System.Numerics;
using Overcore.Core;

namespace Overcore.Rendering;

internal readonly record struct LightmapTriangle(Vector3 A, Vector3 B, Vector3 C,
    Vector3 AlbedoA, Vector3 AlbedoB, Vector3 AlbedoC, int Layer)
{
    public Vector3 Centroid => (A + B + C) / 3f;
    public Vector3 Min => Vector3.Min(A, Vector3.Min(B, C));
    public Vector3 Max => Vector3.Max(A, Vector3.Max(B, C));
}

internal readonly record struct LightmapRayHit(Vector3 Position, Vector3 Normal, Vector3 Albedo, int Layer, float Distance);

/// <summary>Small immutable median-split BVH used for bake visibility and diffuse-bounce ray queries.</summary>
internal sealed class LightmapTriangleBvh
{
    private const int LeafSize = 8;
    private readonly LightmapTriangle[] _triangles;
    private readonly int[] _order;
    private readonly Node[] _nodes;

    private readonly record struct Node(Vector3 Min, Vector3 Max, int Left, int Right, int Start, int Count)
    {
        public bool IsLeaf => Count > 0;
    }

    private LightmapTriangleBvh(LightmapTriangle[] triangles)
    {
        _triangles = triangles;
        _order = Enumerable.Range(0, triangles.Length).ToArray();
        var nodes = new List<Node>(Math.Max(1, triangles.Length / LeafSize * 2));
        if (triangles.Length > 0)
            Build(nodes, 0, triangles.Length);
        _nodes = nodes.ToArray();
    }

    public static LightmapTriangleBvh Build(LightmapTriangle[] triangles) => new(triangles);

    public bool IsOccluded(Vector3 origin, Vector3 direction, float maxDistance, int cullingMask) =>
        _nodes.Length > 0 && IntersectsNode(0, origin, direction, maxDistance, cullingMask);

    public bool TryIntersect(Vector3 origin, Vector3 direction, float maxDistance, int cullingMask, out LightmapRayHit hit)
    {
        hit = default;
        if (_nodes.Length == 0)
            return false;
        float nearest = maxDistance;
        return FindNearestNode(0, origin, direction, cullingMask, ref nearest, ref hit);
    }

    private bool FindNearestNode(int nodeIndex, Vector3 origin, Vector3 direction, int cullingMask,
        ref float nearest, ref LightmapRayHit hit)
    {
        Node node = _nodes[nodeIndex];
        if (!IntersectsBounds(origin, direction, node.Min, node.Max, nearest))
            return false;
        bool found = false;
        if (node.IsLeaf)
        {
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                LightmapTriangle triangle = _triangles[_order[i]];
                if ((cullingMask & LayerMask.ToMask(triangle.Layer)) == 0 ||
                    !IntersectTriangle(origin, direction, triangle, nearest, out float distance, out float u, out float v))
                    continue;
                Vector3 cross = Vector3.Cross(triangle.B - triangle.A, triangle.C - triangle.A);
                if (cross.LengthSquared() < 1e-12f)
                    continue;
                nearest = distance;
                Vector3 normal = Vector3.Normalize(cross);
                if (Vector3.Dot(normal, -direction) < 0f)
                    normal = -normal;
                Vector3 albedo = triangle.AlbedoA * (1f - u - v) + triangle.AlbedoB * u + triangle.AlbedoC * v;
                hit = new LightmapRayHit(origin + direction * distance, normal,
                    Vector3.Max(albedo, Vector3.Zero), triangle.Layer, distance);
                found = true;
            }
            return found;
        }
        bool foundLeft = FindNearestNode(node.Left, origin, direction, cullingMask, ref nearest, ref hit);
        bool foundRight = FindNearestNode(node.Right, origin, direction, cullingMask, ref nearest, ref hit);
        return foundLeft || foundRight;
    }

    private int Build(List<Node> nodes, int start, int count)
    {
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        Vector3 centroidMin = new(float.MaxValue);
        Vector3 centroidMax = new(float.MinValue);
        for (int i = start; i < start + count; i++)
        {
            LightmapTriangle triangle = _triangles[_order[i]];
            min = Vector3.Min(min, triangle.Min);
            max = Vector3.Max(max, triangle.Max);
            centroidMin = Vector3.Min(centroidMin, triangle.Centroid);
            centroidMax = Vector3.Max(centroidMax, triangle.Centroid);
        }

        int nodeIndex = nodes.Count;
        nodes.Add(default);
        if (count <= LeafSize)
        {
            nodes[nodeIndex] = new Node(min, max, -1, -1, start, count);
            return nodeIndex;
        }

        Vector3 extent = centroidMax - centroidMin;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        Array.Sort(_order, start, count, Comparer<int>.Create((left, right) =>
            Component(_triangles[left].Centroid, axis).CompareTo(Component(_triangles[right].Centroid, axis))));
        int leftCount = count / 2;
        int leftNode = Build(nodes, start, leftCount);
        int rightNode = Build(nodes, start + leftCount, count - leftCount);
        nodes[nodeIndex] = new Node(min, max, leftNode, rightNode, 0, 0);
        return nodeIndex;
    }

    private bool IntersectsNode(int nodeIndex, Vector3 origin, Vector3 direction, float maxDistance, int cullingMask)
    {
        Node node = _nodes[nodeIndex];
        if (!IntersectsBounds(origin, direction, node.Min, node.Max, maxDistance))
            return false;
        if (node.IsLeaf)
        {
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                LightmapTriangle triangle = _triangles[_order[i]];
                if ((cullingMask & LayerMask.ToMask(triangle.Layer)) != 0 &&
                    IntersectsTriangle(origin, direction, triangle, maxDistance))
                    return true;
            }
            return false;
        }
        return IntersectsNode(node.Left, origin, direction, maxDistance, cullingMask) ||
               IntersectsNode(node.Right, origin, direction, maxDistance, cullingMask);
    }

    private static bool IntersectsBounds(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max, float maxDistance)
    {
        float near = 0f;
        float far = maxDistance;
        for (int axis = 0; axis < 3; axis++)
        {
            float o = Component(origin, axis);
            float d = Component(direction, axis);
            float lo = Component(min, axis);
            float hi = Component(max, axis);
            if (MathF.Abs(d) < 1e-9f)
            {
                if (o < lo || o > hi) return false;
                continue;
            }
            float inverse = 1f / d;
            float first = (lo - o) * inverse;
            float second = (hi - o) * inverse;
            if (first > second) (first, second) = (second, first);
            near = Math.Max(near, first);
            far = Math.Min(far, second);
            if (far < near) return false;
        }
        return far > 1e-5f;
    }

    private static bool IntersectsTriangle(Vector3 origin, Vector3 direction, LightmapTriangle triangle, float maxDistance) =>
        IntersectTriangle(origin, direction, triangle, maxDistance, out _, out _, out _);

    private static bool IntersectTriangle(Vector3 origin, Vector3 direction, LightmapTriangle triangle,
        float maxDistance, out float distance, out float u, out float v)
    {
        distance = u = v = 0f;
        Vector3 edge1 = triangle.B - triangle.A;
        Vector3 edge2 = triangle.C - triangle.A;
        Vector3 p = Vector3.Cross(direction, edge2);
        float determinant = Vector3.Dot(edge1, p);
        if (MathF.Abs(determinant) < 1e-8f)
            return false;
        float inverse = 1f / determinant;
        Vector3 offset = origin - triangle.A;
        u = Vector3.Dot(offset, p) * inverse;
        if (u < 0f || u > 1f)
            return false;
        Vector3 q = Vector3.Cross(offset, edge1);
        v = Vector3.Dot(direction, q) * inverse;
        if (v < 0f || u + v > 1f)
            return false;
        distance = Vector3.Dot(edge2, q) * inverse;
        return distance > 1e-5f && distance < maxDistance;
    }

    private static float Component(Vector3 value, int axis) => axis switch
    {
        0 => value.X,
        1 => value.Y,
        _ => value.Z
    };
}
