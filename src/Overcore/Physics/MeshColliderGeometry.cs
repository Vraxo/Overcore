using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>Mesh-specific narrow phases behind <see cref="ColliderGeometry"/>; all public entry points use world space.</summary>
internal static class MeshColliderGeometry
{
    private const float Epsilon = 1.0e-6f;

    public static BoundingBox Bounds(in ShapeInstance shape)
    {
        if (shape.CollisionMesh is not { } cooked || cooked.TriangleCount == 0)
        {
            return new BoundingBox { Min = shape.Center, Max = shape.Center };
        }

        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Vector3 corner in Corners(cooked.LocalBounds.Min, cooked.LocalBounds.Max))
        {
            Vector3 world = ToWorld(shape, corner);
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
        }

        return new BoundingBox { Min = min, Max = max };
    }

    public static bool Contains(in ShapeInstance shape, Vector3 point) =>
        shape.CollisionMesh is { IsClosed: true } cooked && cooked.Contains(ToLocal(shape, point));

    public static bool Raycast(
        in ShapeInstance shape,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal,
        out int triangleIndex)
    {
        distance = 0f;
        point = origin;
        normal = -direction;
        triangleIndex = -1;
        if (shape.CollisionMesh is not { } cooked)
        {
            return false;
        }

        Vector3 localOrigin = ToLocal(shape, origin);
        Vector3 localDirection = DirectionToLocal(shape, direction);
        if (!cooked.Raycast(localOrigin, localDirection, maxDistance,
                out float localDistance, out Vector3 localNormal, out int sourceTriangle,
                MeshCollider.FlipsWinding(shape.MeshScale)))
        {
            return false;
        }

        // The scale and rotation are affine, so the ray parameter is unchanged by transforming both endpoints.
        distance = localDistance;
        point = origin + direction * distance;
        normal = NormalToWorld(shape, localNormal);
        triangleIndex = sourceTriangle;
        return true;
    }

    public static bool OverlapsSphere(in ShapeInstance shape, Vector3 center, float radius)
    {
        if (shape.CollisionMesh is not { } cooked)
        {
            return false;
        }

        float radiusSquared = radius * radius;
        Vector3 extent = new(radius);
        List<int> candidates = [];
        CollectCandidates(shape, center - extent, center + extent, candidates);
        foreach (int index in candidates)
        {
            CollisionTriangle triangle = WorldTriangle(shape, index);
            Vector3 closest = ClosestPointOnTriangle(center, triangle.A, triangle.B, triangle.C);
            if (Vector3.DistanceSquared(closest, center) <= radiusSquared + Epsilon)
            {
                return true;
            }
        }

        // A small query entirely inside a closed mesh touches no triangle, but still overlaps its volume.
        return Contains(shape, center);
    }

    public static bool OverlapsBox(
        in ShapeInstance shape,
        Vector3 center,
        Quaternion rotation,
        Vector3 halfExtents)
    {
        if (shape.CollisionMesh is not { } cooked)
        {
            return false;
        }

        halfExtents = Vector3.Abs(halfExtents);
        Vector3 x = Vector3.Transform(Vector3.UnitX, rotation) * halfExtents.X;
        Vector3 y = Vector3.Transform(Vector3.UnitY, rotation) * halfExtents.Y;
        Vector3 z = Vector3.Transform(Vector3.UnitZ, rotation) * halfExtents.Z;
        Vector3 extent = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
        List<int> candidates = [];
        CollectCandidates(shape, center - extent, center + extent, candidates);
        Quaternion inverse = Quaternion.Inverse(rotation);
        foreach (int index in candidates)
        {
            CollisionTriangle triangle = WorldTriangle(shape, index);
            Vector3 a = Vector3.Transform(triangle.A - center, inverse);
            Vector3 b = Vector3.Transform(triangle.B - center, inverse);
            Vector3 c = Vector3.Transform(triangle.C - center, inverse);
            if (TriangleBoxOverlap(a, b, c, halfExtents))
            {
                return true;
            }
        }

        return Contains(shape, center);
    }

    public static bool Overlaps(in ShapeInstance meshShape, in ShapeInstance other)
    {
        if (other.Kind == ShapeKind.Mesh)
        {
            return OverlapsMeshes(meshShape, other);
        }

        if (other.Kind == ShapeKind.Capsule && meshShape.CollisionMesh is { IsClosed: true }
            && (Contains(meshShape, other.SegmentA) || Contains(meshShape, other.SegmentB)
                || Contains(meshShape, (other.SegmentA + other.SegmentB) * 0.5f)))
        {
            return true;
        }

        return other.Kind switch
        {
            ShapeKind.Box => OverlapsBox(meshShape, other.Center, other.Rotation, other.HalfExtents),
            ShapeKind.Sphere => OverlapsSphere(meshShape, other.Center, other.Radius),
            ShapeKind.Capsule => CapsuleSeparation(meshShape, other.SegmentA, other.SegmentB, other.Radius,
                Vector3.UnitY, out _, out _, out _, oneSided: false) <= Epsilon,
            _ => false
        };
    }

    public static Vector3 ClosestPoint(in ShapeInstance shape, Vector3 point)
    {
        if (shape.CollisionMesh is not { } cooked)
        {
            return shape.Center;
        }

        if (cooked.IsClosed && Contains(shape, point))
        {
            return point;
        }

        float closestDistance = float.MaxValue;
        Vector3 closest = shape.Center;
        for (int index = 0; index < cooked.TriangleCount; index++)
        {
            CollisionTriangle triangle = WorldTriangle(shape, index);
            Vector3 candidate = ClosestPointOnTriangle(point, triangle.A, triangle.B, triangle.C);
            float distance = Vector3.DistanceSquared(point, candidate);
            if (distance < closestDistance)
            {
                closestDistance = distance;
                closest = candidate;
            }
        }

        return closest;
    }

    /// <summary>Builds the broad phase once for an entire capsule sweep, including an unbounded sweep.</summary>
    public static void CollectCapsuleSweepCandidates(
        in ShapeInstance shape,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 direction,
        float maximumDistance,
        List<int> results)
    {
        if (!float.IsFinite(maximumDistance))
        {
            CollectAll(shape, results);
            return;
        }

        Vector3 offset = direction * MathF.Max(0f, maximumDistance);
        Vector3 extent = new(radius);
        Vector3 min = Vector3.Min(
            Vector3.Min(point1, point2), Vector3.Min(point1 + offset, point2 + offset)) - extent;
        Vector3 max = Vector3.Max(
            Vector3.Max(point1, point2), Vector3.Max(point1 + offset, point2 + offset)) + extent;
        CollectCandidates(shape, min, max, results);
    }

    /// <summary>Builds the broad phase once for an entire oriented-box sweep.</summary>
    public static void CollectBoxSweepCandidates(
        in ShapeInstance shape,
        Vector3 center,
        Vector3 halfExtents,
        Quaternion rotation,
        Vector3 direction,
        float maximumDistance,
        List<int> results)
    {
        if (!float.IsFinite(maximumDistance))
        {
            CollectAll(shape, results);
            return;
        }

        Vector3 x = Vector3.Transform(Vector3.UnitX, rotation) * MathF.Abs(halfExtents.X);
        Vector3 y = Vector3.Transform(Vector3.UnitY, rotation) * MathF.Abs(halfExtents.Y);
        Vector3 z = Vector3.Transform(Vector3.UnitZ, rotation) * MathF.Abs(halfExtents.Z);
        Vector3 extent = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
        Vector3 end = center + direction * MathF.Max(0f, maximumDistance);
        Vector3 min = Vector3.Min(center, end) - extent;
        Vector3 max = Vector3.Max(center, end) + extent;
        CollectCandidates(shape, min, max, results);
    }

    private static void CollectAll(in ShapeInstance shape, List<int> results)
    {
        results.Clear();
        if (shape.CollisionMesh is { } cooked)
        {
            results.AddRange(Enumerable.Range(0, cooked.TriangleCount));
        }
    }

    public static float CapsuleSeparation(
        in ShapeInstance shape,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 movementDirection,
        out Vector3 contactPoint,
        out Vector3 normal,
        out int triangleIndex,
        List<int>? scratch = null,
        bool oneSided = true)
    {
        contactPoint = (point1 + point2) * 0.5f;
        normal = -movementDirection;
        triangleIndex = -1;
        if (shape.CollisionMesh is not { } cooked)
        {
            return float.MaxValue;
        }

        Vector3 extent = new(radius);
        Vector3 min = Vector3.Min(point1, point2) - extent;
        Vector3 max = Vector3.Max(point1, point2) + extent;
        List<int> candidates = scratch ?? [];
        if (scratch is null)
        {
            CollectCandidates(shape, min, max, candidates);
        }

        float bestSeparation = float.MaxValue;
        foreach (int index in candidates)
        {
            CollisionTriangle triangle = WorldTriangle(shape, index);
            SegmentTriangleClosest(point1, point2, triangle,
                out Vector3 capsulePoint, out Vector3 trianglePoint);
            Vector3 difference = capsulePoint - trianglePoint;
            float distance = difference.Length();
            float planeSide = Vector3.Dot(capsulePoint - triangle.A, triangle.Normal);
            if (oneSided && planeSide < -1.0e-5f)
            {
                continue;
            }

            Vector3 candidateNormal;
            if (distance > Epsilon)
            {
                candidateNormal = difference / distance;
            }
            else
            {
                candidateNormal = triangle.Normal;
                if (!oneSided && Vector3.Dot(candidateNormal, movementDirection) > 0f)
                {
                    candidateNormal = -candidateNormal;
                }
            }

            float separation = distance - radius;
            if (separation >= bestSeparation)
            {
                continue;
            }

            bestSeparation = separation;
            contactPoint = trianglePoint;
            normal = candidateNormal;
            triangleIndex = triangle.SourceIndex;
        }

        return bestSeparation;
    }

    /// <summary>Exact box/triangle distance for box casts, with the contacted source triangle preserved.</summary>
    public static float BoxSeparation(
        in ShapeInstance shape,
        Vector3 center,
        Quaternion rotation,
        Vector3 halfExtents,
        Vector3 movementDirection,
        out Vector3 contactPoint,
        out Vector3 normal,
        out int triangleIndex,
        List<int>? scratch = null,
        bool oneSided = true)
    {
        contactPoint = center;
        normal = -movementDirection;
        triangleIndex = -1;
        if (shape.CollisionMesh is null)
        {
            return float.MaxValue;
        }

        halfExtents = Vector3.Abs(halfExtents);
        Vector3[] corners = BoxVertices(center, rotation, halfExtents);
        List<int> candidates = scratch ?? [];
        if (scratch is null)
        {
            Vector3 min = center;
            Vector3 max = center;
            foreach (Vector3 corner in corners)
            {
                min = Vector3.Min(min, corner);
                max = Vector3.Max(max, corner);
            }

            CollectCandidates(shape, min, max, candidates);
        }

        float best = float.MaxValue;
        Vector3 bestContact = center;
        Vector3 bestNormal = -movementDirection;
        int bestTriangle = -1;
        Quaternion inverse = Quaternion.Inverse(rotation);
        foreach (int index in candidates)
        {
            CollisionTriangle triangle = WorldTriangle(shape, index);
            Vector3 localA = Vector3.Transform(triangle.A - center, inverse);
            Vector3 localB = Vector3.Transform(triangle.B - center, inverse);
            Vector3 localC = Vector3.Transform(triangle.C - center, inverse);
            if (TriangleBoxOverlap(localA, localB, localC, halfExtents))
            {
                float side = Vector3.Dot(center - triangle.A, triangle.Normal);
                if (oneSided && side < -Epsilon) continue;
                best = -Epsilon;
                bestContact = ClosestPointOnTriangle(center, triangle.A, triangle.B, triangle.C);
                bestNormal = !oneSided && side < 0f ? -triangle.Normal : triangle.Normal;
                bestTriangle = triangle.SourceIndex;
                continue;
            }

            Consider(ClosestPointOnBox(triangle.A), triangle.A, triangle);
            Consider(ClosestPointOnBox(triangle.B), triangle.B, triangle);
            Consider(ClosestPointOnBox(triangle.C), triangle.C, triangle);
            for (int edge = 0; edge < 12; edge++)
            {
                Vector3 edgeA = corners[MeshBoxEdges[edge * 2]];
                Vector3 edgeB = corners[MeshBoxEdges[edge * 2 + 1]];
                SegmentTriangleClosest(edgeA, edgeB, triangle,
                    out Vector3 boxPoint, out Vector3 trianglePoint);
                Consider(boxPoint, trianglePoint, triangle);
            }
        }

        contactPoint = bestContact;
        normal = bestNormal;
        triangleIndex = bestTriangle;
        return best;

        Vector3 ClosestPointOnBox(Vector3 point)
        {
            Vector3 local = Vector3.Transform(point - center, inverse);
            return center + Vector3.Transform(Vector3.Clamp(local, -halfExtents, halfExtents), rotation);
        }

        void Consider(
            Vector3 boxPoint,
            Vector3 trianglePoint,
            CollisionTriangle triangle)
        {
            if (best < 0f) return;
            float side = Vector3.Dot(boxPoint - triangle.A, triangle.Normal);
            if (oneSided && side < -Epsilon) return;
            Vector3 difference = boxPoint - trianglePoint;
            float distanceSquared = difference.LengthSquared();
            if (distanceSquared >= best * best) return;
            float distance = MathF.Sqrt(distanceSquared);
            best = distance;
            bestContact = trianglePoint;
            bestNormal = distance > Epsilon ? difference / distance : triangle.Normal;
            bestTriangle = triangle.SourceIndex;
        }
    }

    private static Vector3[] BoxVertices(Vector3 center, Quaternion rotation, Vector3 halfExtents)
    {
        Vector3[] vertices = new Vector3[8];
        int index = 0;
        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
        for (int z = -1; z <= 1; z += 2)
        {
            Vector3 local = new(halfExtents.X * x, halfExtents.Y * y, halfExtents.Z * z);
            vertices[index++] = center + Vector3.Transform(local, rotation);
        }

        return vertices;
    }

    private static readonly int[] MeshBoxEdges =
    [
        0, 1, 0, 2, 0, 4, 1, 3, 1, 5, 2, 3,
        2, 6, 3, 7, 4, 5, 4, 6, 5, 7, 6, 7
    ];

    private static bool OverlapsMeshes(in ShapeInstance aShape, in ShapeInstance bShape)
    {
        if (aShape.CollisionMesh is not { } a || bShape.CollisionMesh is not { } b)
        {
            return false;
        }

        BoundingBox aBounds = Bounds(aShape);
        List<int> candidates = [];
        CollectCandidates(bShape, aBounds.Min, aBounds.Max, candidates);
        for (int aIndex = 0; aIndex < a.TriangleCount; aIndex++)
        {
            CollisionTriangle aTriangle = WorldTriangle(aShape, aIndex);
            foreach (int bIndex in candidates)
            {
                CollisionTriangle bTriangle = WorldTriangle(bShape, bIndex);
                if (TrianglesOverlap(aTriangle, bTriangle))
                {
                    return true;
                }
            }
        }

        // Closed volumes can wholly contain one another without any surface triangles crossing.
        if (a.TriangleCount > 0 && b.TriangleCount > 0)
        {
            Vector3 aPointInB = WorldTriangle(aShape, 0).A;
            if (b.IsClosed && Contains(bShape, aPointInB))
            {
                return true;
            }

            Vector3 bPointInA = WorldTriangle(bShape, 0).A;
            if (a.IsClosed && Contains(aShape, bPointInA))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectCandidates(
        in ShapeInstance shape,
        Vector3 worldMin,
        Vector3 worldMax,
        List<int> results)
    {
        if (shape.CollisionMesh is not { } cooked)
        {
            results.Clear();
            return;
        }

        Vector3 localMin = new(float.MaxValue);
        Vector3 localMax = new(float.MinValue);
        foreach (Vector3 corner in Corners(worldMin, worldMax))
        {
            Vector3 local = ToLocal(shape, corner);
            localMin = Vector3.Min(localMin, local);
            localMax = Vector3.Max(localMax, local);
        }

        cooked.CollectOverlapCandidates(localMin, localMax, results);
    }

    private static CollisionTriangle WorldTriangle(in ShapeInstance shape, int index)
    {
        CollisionTriangle source = shape.CollisionMesh!.Triangles[index];
        return new CollisionTriangle
        {
            A = ToWorld(shape, source.A),
            B = ToWorld(shape, source.B),
            C = ToWorld(shape, source.C),
            Normal = NormalToWorld(shape, source.Normal)
                * (MeshCollider.FlipsWinding(shape.MeshScale) ? -1f : 1f),
            SourceIndex = source.SourceIndex
        };
    }

    private static Vector3 ToLocal(in ShapeInstance shape, Vector3 point) =>
        Vector3.Transform(point - shape.Center, Quaternion.Inverse(shape.Rotation)) / shape.MeshScale;

    private static Vector3 DirectionToLocal(in ShapeInstance shape, Vector3 direction) =>
        Vector3.Transform(direction, Quaternion.Inverse(shape.Rotation)) / shape.MeshScale;

    private static Vector3 ToWorld(in ShapeInstance shape, Vector3 point) =>
        shape.Center + Vector3.Transform(point * shape.MeshScale, shape.Rotation);

    private static Vector3 NormalToWorld(in ShapeInstance shape, Vector3 normal)
    {
        Vector3 transformed = Vector3.Transform(normal / shape.MeshScale, shape.Rotation);
        return transformed.LengthSquared() > 1.0e-20f ? Vector3.Normalize(transformed) : normal;
    }

    private static IEnumerable<Vector3> Corners(Vector3 min, Vector3 max)
    {
        yield return new Vector3(min.X, min.Y, min.Z);
        yield return new Vector3(max.X, min.Y, min.Z);
        yield return new Vector3(min.X, max.Y, min.Z);
        yield return new Vector3(max.X, max.Y, min.Z);
        yield return new Vector3(min.X, min.Y, max.Z);
        yield return new Vector3(max.X, min.Y, max.Z);
        yield return new Vector3(min.X, max.Y, max.Z);
        yield return new Vector3(max.X, max.Y, max.Z);
    }

    private static void SegmentTriangleClosest(
        Vector3 segmentA,
        Vector3 segmentB,
        CollisionTriangle triangle,
        out Vector3 segmentPoint,
        out Vector3 trianglePoint)
    {
        Vector3 bestSegmentPoint = segmentA;
        Vector3 bestTrianglePoint = triangle.A;
        float best = float.MaxValue;

        // Crossing the triangle's interior is the zero-distance case and also handles a segment passing through a face.
        Vector3 segment = segmentB - segmentA;
        float denominator = Vector3.Dot(triangle.Normal, segment);
        if (MathF.Abs(denominator) > 1.0e-10f)
        {
            float t = Vector3.Dot(triangle.Normal, triangle.A - segmentA) / denominator;
            if (t >= 0f && t <= 1f)
            {
                Vector3 intersection = segmentA + segment * t;
                Vector3 onTriangle = ClosestPointOnTriangle(intersection, triangle.A, triangle.B, triangle.C);
                if (Vector3.DistanceSquared(intersection, onTriangle) <= 1.0e-10f)
                {
                    segmentPoint = intersection;
                    trianglePoint = intersection;
                    return;
                }
            }
        }

        ConsiderPoint(segmentA);
        ConsiderPoint(segmentB);
        ConsiderEdges(segmentA, segmentB, triangle.A, triangle.B);
        ConsiderEdges(segmentA, segmentB, triangle.B, triangle.C);
        ConsiderEdges(segmentA, segmentB, triangle.C, triangle.A);
        segmentPoint = bestSegmentPoint;
        trianglePoint = bestTrianglePoint;

        void ConsiderPoint(Vector3 point)
        {
            Vector3 closest = ClosestPointOnTriangle(point, triangle.A, triangle.B, triangle.C);
            float distance = Vector3.DistanceSquared(point, closest);
            if (distance < best)
            {
                best = distance;
                bestSegmentPoint = point;
                bestTrianglePoint = closest;
            }
        }

        void ConsiderEdges(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            ClosestPointsOnSegments(a, b, c, d, out Vector3 onSegment, out Vector3 onEdge);
            float distance = Vector3.DistanceSquared(onSegment, onEdge);
            if (distance < best)
            {
                best = distance;
                bestSegmentPoint = onSegment;
                bestTrianglePoint = onEdge;
            }
        }
    }

    private static Vector3 ClosestPointOnTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        // Christer Ericson's Voronoi-region test: exact at faces, edges and vertices, with no broad-phase approximation.
        Vector3 ab = b - a;
        Vector3 ac = c - a;
        Vector3 ap = point - a;
        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;

        Vector3 bp = point - b;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            float v = d1 / (d1 - d3);
            return a + v * ab;
        }

        Vector3 cp = point - c;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            float w = d2 / (d2 - d6);
            return a + w * ac;
        }

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
        {
            float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return b + w * (c - b);
        }

        float denominator = 1f / (va + vb + vc);
        float vWeight = vb * denominator;
        float wWeight = vc * denominator;
        return a + ab * vWeight + ac * wWeight;
    }

    private static void ClosestPointsOnSegments(
        Vector3 a0,
        Vector3 a1,
        Vector3 b0,
        Vector3 b1,
        out Vector3 pointA,
        out Vector3 pointB)
    {
        Vector3 d1 = a1 - a0;
        Vector3 d2 = b1 - b0;
        Vector3 between = a0 - b0;
        float a = d1.LengthSquared();
        float e = d2.LengthSquared();
        float f = Vector3.Dot(d2, between);
        float s;
        float t;
        if (a <= Epsilon && e <= Epsilon)
        {
            s = t = 0f;
        }
        else if (a <= Epsilon)
        {
            s = 0f;
            t = Math.Clamp(f / e, 0f, 1f);
        }
        else
        {
            float c = Vector3.Dot(d1, between);
            if (e <= Epsilon)
            {
                t = 0f;
                s = Math.Clamp(-c / a, 0f, 1f);
            }
            else
            {
                float b = Vector3.Dot(d1, d2);
                float denominator = a * e - b * b;
                s = denominator > Epsilon ? Math.Clamp((b * f - c * e) / denominator, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f)
                {
                    t = 0f;
                    s = Math.Clamp(-c / a, 0f, 1f);
                }
                else if (t > 1f)
                {
                    t = 1f;
                    s = Math.Clamp((b - c) / a, 0f, 1f);
                }
            }
        }

        pointA = a0 + d1 * s;
        pointB = b0 + d2 * t;
    }

    private static bool TriangleBoxOverlap(Vector3 a, Vector3 b, Vector3 c, Vector3 halfExtents)
    {
        Vector3 min = Vector3.Min(a, Vector3.Min(b, c));
        Vector3 max = Vector3.Max(a, Vector3.Max(b, c));
        if (min.X > halfExtents.X || max.X < -halfExtents.X
            || min.Y > halfExtents.Y || max.Y < -halfExtents.Y
            || min.Z > halfExtents.Z || max.Z < -halfExtents.Z)
        {
            return false;
        }

        Vector3 ab = b - a;
        Vector3 bc = c - b;
        Vector3 ca = a - c;
        Vector3 normal = Vector3.Cross(ab, bc);
        if (Separated(normal, a, b, c, halfExtents)) return false;

        Vector3[] edges = [ab, bc, ca];
        foreach (Vector3 edge in edges)
        {
            if (Separated(Vector3.Cross(edge, Vector3.UnitX), a, b, c, halfExtents)) return false;
            if (Separated(Vector3.Cross(edge, Vector3.UnitY), a, b, c, halfExtents)) return false;
            if (Separated(Vector3.Cross(edge, Vector3.UnitZ), a, b, c, halfExtents)) return false;
        }

        return true;
    }

    private static bool TrianglesOverlap(CollisionTriangle a, CollisionTriangle b)
    {
        if (Separated(a.Normal, a.A, a.B, a.C, b)) return false;
        if (Separated(b.Normal, a.A, a.B, a.C, b)) return false;

        Vector3[] aEdges = [a.B - a.A, a.C - a.B, a.A - a.C];
        Vector3[] bEdges = [b.B - b.A, b.C - b.B, b.A - b.C];
        foreach (Vector3 aEdge in aEdges)
        {
            foreach (Vector3 bEdge in bEdges)
            {
                if (Separated(Vector3.Cross(aEdge, bEdge), a.A, a.B, a.C, b)) return false;
            }

            // Coplanar triangles need in-plane edge normals; the nine edge-cross axes collapse in that case.
            if (Separated(Vector3.Cross(a.Normal, aEdge), a.A, a.B, a.C, b)) return false;
        }

        foreach (Vector3 bEdge in bEdges)
        {
            if (Separated(Vector3.Cross(b.Normal, bEdge), a.A, a.B, a.C, b)) return false;
        }

        return true;
    }

    private static bool Separated(Vector3 axis, Vector3 a, Vector3 b, Vector3 c, Vector3 halfExtents)
    {
        if (axis.LengthSquared() < 1.0e-16f) return false;
        float p0 = Vector3.Dot(a, axis);
        float p1 = Vector3.Dot(b, axis);
        float p2 = Vector3.Dot(c, axis);
        float min = MathF.Min(p0, MathF.Min(p1, p2));
        float max = MathF.Max(p0, MathF.Max(p1, p2));
        float radius = halfExtents.X * MathF.Abs(axis.X)
            + halfExtents.Y * MathF.Abs(axis.Y)
            + halfExtents.Z * MathF.Abs(axis.Z);
        return min > radius + Epsilon || max < -radius - Epsilon;
    }

    private static bool Separated(Vector3 axis, Vector3 a0, Vector3 a1, Vector3 a2, CollisionTriangle b)
    {
        if (axis.LengthSquared() < 1.0e-16f) return false;
        float aMin = MathF.Min(Vector3.Dot(a0, axis), MathF.Min(Vector3.Dot(a1, axis), Vector3.Dot(a2, axis)));
        float aMax = MathF.Max(Vector3.Dot(a0, axis), MathF.Max(Vector3.Dot(a1, axis), Vector3.Dot(a2, axis)));
        float bMin = MathF.Min(Vector3.Dot(b.A, axis), MathF.Min(Vector3.Dot(b.B, axis), Vector3.Dot(b.C, axis)));
        float bMax = MathF.Max(Vector3.Dot(b.A, axis), MathF.Max(Vector3.Dot(b.B, axis), Vector3.Dot(b.C, axis)));
        return aMin > bMax + Epsilon || bMin > aMax + Epsilon;
    }
}
