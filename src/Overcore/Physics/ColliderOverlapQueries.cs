using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

internal static class ColliderOverlapQueries
{
    /// <summary>True when a sphere overlaps the shape.</summary>
    /// <param name="shape">The shape to test.</param>
    /// <param name="center">The sphere's centre, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    public static bool OverlapsSphere(in ShapeInstance shape, Vector3 center, float radius)
    {
        switch (shape.Kind)
        {
            case ShapeKind.Mesh:
                return MeshColliderGeometry.OverlapsSphere(shape, center, radius);

            case ShapeKind.Box:
            {
                Vector3 closest = ColliderShape.ClosestPoint(shape, center);
                return Vector3.DistanceSquared(closest, center) <= radius * radius;
            }

            case ShapeKind.Capsule:
            {
                float sum = radius + shape.Radius;
                return Vector3.DistanceSquared(
                    ClosestPointOnSegment(shape.SegmentA, shape.SegmentB, center),
                    center) <= sum * sum;
            }

            default:
            {
                float sum = radius + shape.Radius;
                return Vector3.DistanceSquared(shape.Center, center) <= sum * sum;
            }
        }
    }

    /// <summary>True when a box overlaps the shape.</summary>
    /// <param name="shape">The shape to test.</param>
    /// <param name="center">The box's centre, in world space.</param>
    /// <param name="rotation">How the box is turned.</param>
    /// <param name="halfExtents">Half the box's size along its own axes.</param>
    public static bool OverlapsBox(in ShapeInstance shape, Vector3 center, Quaternion rotation, Vector3 halfExtents)
    {
        ShapeInstance box = new()
        {
            Kind = ShapeKind.Box,
            Center = center,
            Rotation = rotation,
            HalfExtents = Vector3.Abs(halfExtents)
        };

        switch (shape.Kind)
        {
            case ShapeKind.Mesh:
                return MeshColliderGeometry.OverlapsBox(shape, center, rotation, halfExtents);

            case ShapeKind.Box:
                return OverlapsBoxShape(shape, box);

            case ShapeKind.Capsule:
                return DistanceSegmentToBox(shape.SegmentA, shape.SegmentB, box) <= shape.Radius;

            default:
                return OverlapsSphere(box, shape.Center, shape.Radius);
        }
    }

    /// <summary>True when two shapes overlap, which is how a trigger collider finds what is inside it.</summary>
    /// <param name="shape">One shape.</param>
    /// <param name="other">The other shape.</param>
    public static bool Overlaps(in ShapeInstance shape, in ShapeInstance other)
    {
        return (shape.Kind, other.Kind) switch
        {
            (ShapeKind.Mesh, _) => MeshColliderGeometry.Overlaps(shape, other),
            (_, ShapeKind.Mesh) => MeshColliderGeometry.Overlaps(other, shape),
            (ShapeKind.Box, ShapeKind.Box) => OverlapsBoxShape(shape, other),
            (ShapeKind.Box, ShapeKind.Sphere) => OverlapsSphere(shape, other.Center, other.Radius),
            (ShapeKind.Box, ShapeKind.Capsule) =>
                DistanceSegmentToBox(other.SegmentA, other.SegmentB, shape) <= other.Radius,
            (ShapeKind.Sphere, ShapeKind.Box) => OverlapsSphere(other, shape.Center, shape.Radius),
            (ShapeKind.Sphere, ShapeKind.Sphere) =>
                Vector3.DistanceSquared(shape.Center, other.Center) <= MathF.Pow(shape.Radius + other.Radius, 2),
            (ShapeKind.Sphere, ShapeKind.Capsule) =>
                Vector3.DistanceSquared(
                    ClosestPointOnSegment(other.SegmentA, other.SegmentB, shape.Center),
                    shape.Center) <= MathF.Pow(shape.Radius + other.Radius, 2),
            (ShapeKind.Capsule, ShapeKind.Box) =>
                DistanceSegmentToBox(shape.SegmentA, shape.SegmentB, other) <= shape.Radius,
            (ShapeKind.Capsule, ShapeKind.Sphere) =>
                Vector3.DistanceSquared(
                    ClosestPointOnSegment(shape.SegmentA, shape.SegmentB, other.Center),
                    other.Center) <= MathF.Pow(shape.Radius + other.Radius, 2),
            _ => DistanceSegmentToSegment(shape.SegmentA, shape.SegmentB, other.SegmentA, other.SegmentB)
                <= shape.Radius + other.Radius
        };
    }

    internal static bool OverlapsBoxShape(in ShapeInstance a, in ShapeInstance b)
    {
        // Separating axis test over the three face axes of each box and the nine edge-edge axes.
        Vector3[] axesA = [a.AxisX, a.AxisY, a.AxisZ];
        Vector3[] axesB = [b.AxisX, b.AxisY, b.AxisZ];
        float[] halfA = [a.HalfExtents.X, a.HalfExtents.Y, a.HalfExtents.Z];
        float[] halfB = [b.HalfExtents.X, b.HalfExtents.Y, b.HalfExtents.Z];

        Vector3 between = b.Center - a.Center;

        for (int i = 0; i < 3; i++)
        {
            if (!Separates(axesA[i], between, axesA, halfA, axesB, halfB))
            {
                return false;
            }
        }

        for (int j = 0; j < 3; j++)
        {
            if (!Separates(axesB[j], between, axesA, halfA, axesB, halfB))
            {
                return false;
            }
        }

        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                Vector3 axis = Vector3.Cross(axesA[i], axesB[j]);

                if (axis.LengthSquared() < 1.0e-8f)
                {
                    continue;
                }

                if (!Separates(Vector3.Normalize(axis), between, axesA, halfA, axesB, halfB))
                {
                    return false;
                }
            }
        }

        return true;
    }

    internal static bool Separates(
        Vector3 axis,
        Vector3 between,
        Vector3[] axesA,
        float[] halfA,
        Vector3[] axesB,
        float[] halfB)
    {
        float projectionA = 0.0f;
        float projectionB = 0.0f;

        for (int i = 0; i < 3; i++)
        {
            projectionA += halfA[i] * MathF.Abs(Vector3.Dot(axis, axesA[i]));
            projectionB += halfB[i] * MathF.Abs(Vector3.Dot(axis, axesB[i]));
        }

        return MathF.Abs(Vector3.Dot(between, axis)) <= projectionA + projectionB + ColliderShape.Epsilon;
    }

    /// <summary>
    /// How far a segment passes from a box, which is how a capsule meets a box: measured by walking the segment
    /// and closing in on the nearest point, which is exact to well under a millimetre.
    /// </summary>
    internal static float DistanceSegmentToBox(Vector3 start, Vector3 end, in ShapeInstance box)
    {
        // The local function below cannot capture an `in` parameter, so the box is copied once.
        ShapeInstance shape = box;
        float low = 0.0f;
        float high = 1.0f;

        for (int iteration = 0; iteration < 40; iteration++)
        {
            float left = low + ((high - low) / 3.0f);
            float right = high - ((high - low) / 3.0f);

            if (DistanceAt(left) < DistanceAt(right))
            {
                high = right;
            }
            else
            {
                low = left;
            }
        }

        return DistanceAt((low + high) * 0.5f);

        float DistanceAt(float t)
        {
            Vector3 point = Vector3.Lerp(start, end, t);
            return Vector3.Distance(point, ColliderShape.ClosestPoint(shape, point));
        }
    }

    internal static Vector3 ClosestPointOnSegment(Vector3 start, Vector3 end, Vector3 point)
    {
        Vector3 segment = end - start;
        float lengthSquared = segment.LengthSquared();

        if (lengthSquared < ColliderShape.Epsilon)
        {
            return start;
        }

        float t = Math.Clamp(Vector3.Dot(point - start, segment) / lengthSquared, 0.0f, 1.0f);
        return start + (segment * t);
    }

    public static float CapsuleSeparation(
        in ShapeInstance target,
        Vector3 point1,
        Vector3 point2,
        float radius,
        out Vector3 normal)
    {
        GetCapsuleSeparation(target, point1, point2, radius, Vector3.UnitY,
            out float separation, out _, out normal, out _);
        return separation;
    }

    internal static void GetBoxSeparation(
        in ShapeInstance target,
        Vector3 center,
        Vector3 halfExtents,
        Quaternion orientation,
        Vector3 movementDirection,
        out float separation,
        out Vector3 contactPoint,
        out Vector3 normal,
        out int triangleIndex,
        List<int>? meshCandidates)
    {
        triangleIndex = -1;
        if (target.Kind == ShapeKind.Mesh)
        {
            separation = MeshColliderGeometry.BoxSeparation(target, center, orientation, halfExtents,
                movementDirection, out contactPoint, out normal, out triangleIndex, meshCandidates);
            return;
        }

        ShapeInstance box = new()
        {
            Kind = ShapeKind.Box,
            Center = center,
            Rotation = orientation,
            HalfExtents = Vector3.Abs(halfExtents)
        };
        Vector3 queryPoint;
        Vector3 targetPoint;
        switch (target.Kind)
        {
            case ShapeKind.Sphere:
                queryPoint = ColliderShape.ClosestPoint(box, target.Center);
                targetPoint = target.Center;
                break;
            case ShapeKind.Capsule:
                ClosestSegmentBox(target.SegmentA, target.SegmentB, box, out targetPoint, out queryPoint);
                break;
            default:
                BoxBoxSeparation(box, target, out queryPoint, out targetPoint);
                break;
        }

        Vector3 difference = queryPoint - targetPoint;
        float distance = difference.Length();
        normal = distance > ColliderShape.Epsilon ? difference / distance : -movementDirection;
        float targetRadius = target.Kind == ShapeKind.Sphere || target.Kind == ShapeKind.Capsule
            ? target.Radius : 0f;
        separation = distance - targetRadius;
        contactPoint = targetPoint + normal * targetRadius;
    }

    internal static void BoxBoxSeparation(
        in ShapeInstance query,
        in ShapeInstance target,
        out Vector3 queryPoint,
        out Vector3 targetPoint)
    {
        Vector3 bestQueryPoint = query.Center;
        Vector3 bestTargetPoint = target.Center;
        float best = float.MaxValue;
        Vector3[] queryVertices = BoxVertices(query);
        Vector3[] targetVertices = BoxVertices(target);

        foreach (Vector3 vertex in targetVertices)
        {
            Consider(ColliderShape.ClosestPoint(query, vertex), vertex);
        }

        foreach (Vector3 vertex in queryVertices)
        {
            Vector3 onTarget = ColliderShape.ClosestPoint(target, vertex);
            Consider(vertex, onTarget);
        }

        for (int edge = 0; edge < 12; edge++)
        {
            int a = BoxEdges[edge * 2];
            int b = BoxEdges[edge * 2 + 1];
            ClosestSegmentBox(targetVertices[a], targetVertices[b], query,
                out Vector3 onTarget, out Vector3 onQuery);
            Consider(onQuery, onTarget);
        }

        queryPoint = bestQueryPoint;
        targetPoint = bestTargetPoint;

        void Consider(Vector3 onQuery, Vector3 onTarget)
        {
            float distance = Vector3.DistanceSquared(onQuery, onTarget);
            if (distance >= best) return;
            best = distance;
            bestQueryPoint = onQuery;
            bestTargetPoint = onTarget;
        }

        static Vector3[] BoxVertices(in ShapeInstance box)
        {
            Vector3[] vertices = new Vector3[8];
            int index = 0;
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
            {
                Vector3 local = new(box.HalfExtents.X * x, box.HalfExtents.Y * y, box.HalfExtents.Z * z);
                vertices[index++] = box.Center + Vector3.Transform(local, box.Rotation);
            }

            return vertices;
        }
    }

    internal static readonly int[] BoxEdges =
    [
        0, 1, 0, 2, 0, 4, 1, 3, 1, 5, 2, 3,
        2, 6, 3, 7, 4, 5, 4, 6, 5, 7, 6, 7
    ];

    internal static void GetCapsuleSeparation(
        in ShapeInstance target,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 movementDirection,
        out float separation,
        out Vector3 contactPoint,
        out Vector3 normal,
        out int triangleIndex,
        List<int>? meshCandidates = null)
    {
        triangleIndex = -1;
        if (target.Kind == ShapeKind.Mesh)
        {
            separation = MeshColliderGeometry.CapsuleSeparation(
                target, point1, point2, radius, movementDirection,
                out contactPoint, out normal, out triangleIndex, meshCandidates);
            return;
        }

        switch (target.Kind)
        {
            case ShapeKind.Box:
            {
                ClosestSegmentBox(point1, point2, target, out Vector3 axisPoint, out Vector3 boxPoint);
                Vector3 difference = axisPoint - boxPoint;
                float distance = difference.Length();
                if (distance > ColliderShape.Epsilon)
                {
                    normal = difference / distance;
                    separation = distance - radius;
                    contactPoint = boxPoint;
                    return;
                }

                // The capsule axis starts inside the box. Use the nearest face as a stable depenetration normal.
                Vector3 local = ColliderShape.ToLocal(target, axisPoint);
                Vector3 clearance = target.HalfExtents - Vector3.Abs(local);
                int faceAxis = clearance.X <= clearance.Y && clearance.X <= clearance.Z ? 0
                    : clearance.Y <= clearance.Z ? 1 : 2;
                float sign = faceAxis switch
                {
                    0 => local.X < 0f ? -1f : 1f,
                    1 => local.Y < 0f ? -1f : 1f,
                    _ => local.Z < 0f ? -1f : 1f
                };
                Vector3 localNormal = faceAxis switch
                {
                    0 => new Vector3(sign, 0f, 0f),
                    1 => new Vector3(0f, sign, 0f),
                    _ => new Vector3(0f, 0f, sign)
                };
                normal = Vector3.Normalize(Vector3.Transform(localNormal, target.Rotation));
                float faceClearance = MathF.Max(0f, faceAxis switch
                {
                    0 => clearance.X,
                    1 => clearance.Y,
                    _ => clearance.Z
                });
                separation = -(radius + faceClearance);
                contactPoint = axisPoint + (normal * faceClearance);
                return;
            }

            case ShapeKind.Sphere:
            {
                Vector3 axisPoint = ClosestPointOnSegment(point1, point2, target.Center);
                Vector3 difference = axisPoint - target.Center;
                float distance = difference.Length();
                normal = distance > ColliderShape.Epsilon ? difference / distance : -movementDirection;
                separation = distance - radius - target.Radius;
                contactPoint = target.Center + (normal * target.Radius);
                return;
            }

            default:
            {
                ClosestSegmentSegment(point1, point2, target.SegmentA, target.SegmentB,
                    out Vector3 capsuleAxisPoint, out Vector3 targetAxisPoint);
                Vector3 difference = capsuleAxisPoint - targetAxisPoint;
                float distance = difference.Length();
                normal = distance > ColliderShape.Epsilon ? difference / distance : -movementDirection;
                separation = distance - radius - target.Radius;
                contactPoint = targetAxisPoint + (normal * target.Radius);
                return;
            }
        }
    }

    internal static void ClosestSegmentBox(
        Vector3 start,
        Vector3 end,
        in ShapeInstance box,
        out Vector3 segmentPoint,
        out Vector3 boxPoint)
    {
        ShapeInstance shape = box;
        float low = 0f;
        float high = 1f;
        for (int iteration = 0; iteration < 40; iteration++)
        {
            float left = low + ((high - low) / 3f);
            float right = high - ((high - low) / 3f);
            Vector3 leftPoint = Vector3.Lerp(start, end, left);
            Vector3 rightPoint = Vector3.Lerp(start, end, right);
            float leftDistance = Vector3.DistanceSquared(leftPoint, ColliderShape.ClosestPoint(shape, leftPoint));
            float rightDistance = Vector3.DistanceSquared(rightPoint, ColliderShape.ClosestPoint(shape, rightPoint));
            if (leftDistance < rightDistance) high = right;
            else low = left;
        }

        segmentPoint = Vector3.Lerp(start, end, (low + high) * 0.5f);
        boxPoint = ColliderShape.ClosestPoint(shape, segmentPoint);
    }

    internal static void ClosestSegmentSegment(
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
        float a = Vector3.Dot(d1, d1);
        float e = Vector3.Dot(d2, d2);
        float f = Vector3.Dot(d2, between);
        float s;
        float t;

        if (a <= ColliderShape.Epsilon && e <= ColliderShape.Epsilon)
        {
            s = 0f;
            t = 0f;
        }
        else if (a <= ColliderShape.Epsilon)
        {
            s = 0f;
            t = Math.Clamp(f / e, 0f, 1f);
        }
        else
        {
            float c = Vector3.Dot(d1, between);
            if (e <= ColliderShape.Epsilon)
            {
                t = 0f;
                s = Math.Clamp(-c / a, 0f, 1f);
            }
            else
            {
                float b = Vector3.Dot(d1, d2);
                float denominator = (a * e) - (b * b);
                s = denominator > ColliderShape.Epsilon ? Math.Clamp(((b * f) - (c * e)) / denominator, 0f, 1f) : 0f;
                t = ((b * s) + f) / e;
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

        pointA = a0 + (d1 * s);
        pointB = b0 + (d2 * t);
    }

    internal static float DistanceToSegment(Vector3 start, Vector3 end, Vector3 point) =>
        Vector3.Distance(ClosestPointOnSegment(start, end, point), point);

    internal static float DistanceSegmentToSegment(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
    {
        Vector3 u = a1 - a0;
        Vector3 v = b1 - b0;
        Vector3 w = a0 - b0;

        float a = Vector3.Dot(u, u);
        float b = Vector3.Dot(u, v);
        float c = Vector3.Dot(v, v);
        float d = Vector3.Dot(u, w);
        float e = Vector3.Dot(v, w);
        float denominator = (a * c) - (b * b);

        float s;
        float t;

        if (denominator < 1.0e-8f)
        {
            s = 0.0f;
            t = c > ColliderShape.Epsilon ? e / c : 0.0f;
        }
        else
        {
            s = ((b * e) - (c * d)) / denominator;
            t = ((a * e) - (b * d)) / denominator;
        }

        s = Math.Clamp(s, 0.0f, 1.0f);
        t = Math.Clamp(t, 0.0f, 1.0f);

        Vector3 pointA = a0 + (u * s);
        Vector3 pointB = b0 + (v * t);
        return Vector3.Distance(pointA, pointB);
    }

    /// <summary>Where a ray comes closest to a segment, and where on the segment that is.</summary>
    internal static void ClosestPointsRayToSegment(
        Vector3 origin,
        Vector3 direction,
        Vector3 start,
        Vector3 end,
        out float alongRay,
        out float alongSegment)
    {
        Vector3 segment = end - start;
        Vector3 toStart = origin - start;

        float a = Vector3.Dot(direction, direction);
        float b = Vector3.Dot(direction, segment);
        float c = Vector3.Dot(segment, segment);
        float d = Vector3.Dot(direction, toStart);
        float e = Vector3.Dot(segment, toStart);
        float denominator = (a * c) - (b * b);

        if (denominator < 1.0e-8f)
        {
            alongSegment = 0.0f;
            alongRay = -d / MathF.Max(a, ColliderShape.Epsilon);
        }
        else
        {
            alongRay = ((b * e) - (c * d)) / denominator;
            alongSegment = ((a * e) - (b * d)) / denominator;
        }

        alongSegment = Math.Clamp(alongSegment, 0.0f, 1.0f);
        alongRay = MathF.Max(-Vector3.Dot(origin - (start + (segment * alongSegment)), direction), 0.0f);
    }
}
