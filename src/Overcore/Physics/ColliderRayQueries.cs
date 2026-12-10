using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

internal static class ColliderRayQueries
{
    /// <summary>
    /// Casts a ray at the shape.
    /// </summary>
    /// <param name="shape">The shape to cast at.</param>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes; must be a unit vector.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="distance">Receives how far along the ray the hit is.</param>
    /// <param name="point">Receives where the ray met the shape.</param>
    /// <param name="normal">Receives which way the surface faces at the hit.</param>
    /// <returns>True when the ray met the shape inside <paramref name="maxDistance"/>.</returns>
    public static bool Raycast(
        in ShapeInstance shape,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal) =>
        Raycast(shape, origin, direction, maxDistance, out distance, out point, out normal, out _);

    /// <summary>Raycast overload which also identifies the source triangle, or -1 for a primitive.</summary>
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
        if (shape.Kind == ShapeKind.Mesh)
        {
            return MeshColliderGeometry.Raycast(
                shape, origin, direction, maxDistance, out distance, out point, out normal, out triangleIndex);
        }

        triangleIndex = -1;
        return shape.Kind switch
        {
            ShapeKind.Box => RaycastBox(shape, origin, direction, maxDistance, out distance, out point, out normal),
            ShapeKind.Capsule => RaycastCapsule(shape, origin, direction, maxDistance, out distance, out point, out normal),
            _ => RaycastSphere(shape.Center, shape.Radius, origin, direction, maxDistance, out distance, out point, out normal)
        };
    }

    /// <summary>
    /// Sweeps a capsule against a convex collider with conservative advancement over the geometric separation between
    /// the capsule axis and the target shape. Unlike sphere-sampled casts, this preserves the capsule profile at box
    /// corners and does not create gaps along its axis.
    /// </summary>
    public static bool CapsuleCast(
        in ShapeInstance target,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal) =>
        CapsuleCast(target, point1, point2, radius, direction, maxDistance,
            out distance, out point, out normal, out _);

    /// <summary>Capsule cast overload which also identifies the contacted source triangle.</summary>
    public static bool CapsuleCast(
        in ShapeInstance target,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal,
        out int triangleIndex)
    {
        distance = 0f;
        point = point1;
        normal = -direction;
        triangleIndex = -1;
        Vector3 axis = Vector3.Normalize(direction);
        const float contactTolerance = 1e-4f;
        const float minimumAdvance = 1e-5f;
        float travelled = 0f;
        List<int>? meshCandidates = target.Kind == ShapeKind.Mesh ? [] : null;
        if (target.Kind == ShapeKind.Mesh)
        {
            MeshColliderGeometry.CollectCapsuleSweepCandidates(
                target, point1, point2, radius, axis, maxDistance, meshCandidates!);
        }

        for (int iteration = 0; iteration < 64; iteration++)
        {
            Vector3 offset = axis * travelled;
            ColliderOverlapQueries.GetCapsuleSeparation(
                target, point1 + offset, point2 + offset, radius, axis,
                out float separation, out Vector3 contact, out Vector3 surfaceNormal,
                out int sourceTriangle, meshCandidates);

            float approachSpeed = -Vector3.Dot(axis, surfaceNormal);
            bool initiallyOverlappingAndLeaving = travelled == 0f && separation < -contactTolerance && approachSpeed <= 0f;
            if (initiallyOverlappingAndLeaving)
            {
                return false;
            }

            if (separation <= contactTolerance)
            {
                if (travelled > 0f || approachSpeed > 1e-5f || separation < -contactTolerance)
                {
                    distance = travelled;
                    point = contact;
                    normal = surfaceNormal;
                    triangleIndex = sourceTriangle;
                    return travelled <= maxDistance;
                }
                return false;
            }

            if (approachSpeed <= 1e-6f)
            {
                return false;
            }

            // Separation is a 1-Lipschitz distance under unit translation, so advancing by no more than the
            // current gap cannot tunnel past a feature whose normal changes (for example, a rounded box corner).
            float advance = MathF.Max(separation, minimumAdvance);
            travelled += advance;
            if (travelled > maxDistance)
            {
                return false;
            }
        }

        // Failure to converge is treated as a miss rather than inventing a contact at an arbitrary point.
        return false;
    }

    /// <summary>Sweeps an oriented box using the same conservative-advancement contract as capsule casts.</summary>
    public static bool BoxCast(
        in ShapeInstance target,
        Vector3 center,
        Vector3 halfExtents,
        Quaternion orientation,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal,
        out int triangleIndex)
    {
        distance = 0f;
        point = center;
        normal = -direction;
        triangleIndex = -1;
        Vector3 axis = Vector3.Normalize(direction);
        const float contactTolerance = 1e-4f;
        float travelled = 0f;
        List<int>? meshCandidates = target.Kind == ShapeKind.Mesh ? [] : null;
        if (target.Kind == ShapeKind.Mesh)
        {
            MeshColliderGeometry.CollectBoxSweepCandidates(
                target, center, halfExtents, orientation, axis, maxDistance, meshCandidates!);
        }

        for (int iteration = 0; iteration < 64; iteration++)
        {
            Vector3 offset = axis * travelled;
            ColliderOverlapQueries.GetBoxSeparation(target, center + offset, halfExtents, orientation, axis,
                out float separation, out Vector3 contact, out Vector3 surfaceNormal,
                out int sourceTriangle, meshCandidates);
            float approachSpeed = -Vector3.Dot(axis, surfaceNormal);
            if (travelled == 0f && separation < -contactTolerance && approachSpeed <= 0f)
            {
                return false;
            }

            if (separation <= contactTolerance)
            {
                if (travelled > 0f || approachSpeed > 1e-5f || separation < -contactTolerance)
                {
                    distance = travelled;
                    point = contact;
                    normal = surfaceNormal;
                    triangleIndex = sourceTriangle;
                    return travelled <= maxDistance;
                }

                return false;
            }

            if (approachSpeed <= 1e-6f)
            {
                return false;
            }

            travelled += MathF.Max(separation, 1e-5f);
            if (travelled > maxDistance)
            {
                return false;
            }
        }

        return false;
    }


    internal static bool RaycastSphere(
        Vector3 center,
        float radius,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal)
    {
        distance = 0.0f;
        point = origin;
        normal = -direction;

        Vector3 toCenter = center - origin;
        float along = Vector3.Dot(toCenter, direction);
        float closestSquared = toCenter.LengthSquared() - (along * along);

        if (closestSquared > radius * radius)
        {
            return false;
        }

        float half = MathF.Sqrt(MathF.Max(radius * radius - closestSquared, 0.0f));
        float entry = along - half;
        float exit = along + half;

        if (exit < 0.0f || entry > maxDistance)
        {
            return false;
        }

        if (entry < 0.0f)
        {
            // The ray starts inside the sphere: the hit is where it starts, and the surface faces back at it.
            distance = 0.0f;
            point = origin;
            normal = Vector3.Normalize(origin - center);
            return true;
        }

        distance = entry;
        point = origin + (direction * entry);
        normal = Vector3.Normalize(point - center);
        return true;
    }

    internal static bool RaycastBox(
        in ShapeInstance shape,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal)
    {
        distance = 0.0f;
        point = origin;
        normal = -direction;

        Quaternion inverse = Quaternion.Inverse(shape.Rotation);
        Vector3 localOrigin = Vector3.Transform(origin - shape.Center, inverse);
        Vector3 localDirection = Vector3.Transform(direction, inverse);
        Vector3 half = shape.HalfExtents;

        float entry = float.NegativeInfinity;
        float exit = float.PositiveInfinity;
        int entryAxis = -1;
        float entrySign = 0.0f;

        for (int axis = 0; axis < 3; axis++)
        {
            float directionOnAxis = Component(localDirection, axis);
            float originOnAxis = Component(localOrigin, axis);
            float halfOnAxis = Component(half, axis);

            if (MathF.Abs(directionOnAxis) < ColliderShape.Epsilon)
            {
                if (MathF.Abs(originOnAxis) > halfOnAxis)
                {
                    return false;
                }

                continue;
            }

            float inverseDirection = 1.0f / directionOnAxis;
            float near = (-halfOnAxis - originOnAxis) * inverseDirection;
            float far = (halfOnAxis - originOnAxis) * inverseDirection;

            if (near > far)
            {
                (near, far) = (far, near);
            }

            if (near > entry)
            {
                entry = near;
                entryAxis = axis;
                // A ray going down +X enters through the −X face, whose normal is −X.
                entrySign = directionOnAxis > 0.0f ? -1.0f : 1.0f;
            }

            exit = MathF.Min(exit, far);

            if (entry > exit)
            {
                return false;
            }
        }

        if (exit < 0.0f || entry > maxDistance)
        {
            return false;
        }

        if (entry < 0.0f || entryAxis < 0)
        {
            // Starting inside the box, or moving parallel to every face it is between.
            distance = 0.0f;
            point = origin;
            normal = -direction;
            return true;
        }

        distance = entry;
        point = origin + (direction * entry);

        Vector3 localNormal = Vector3.Zero;
        SetComponent(ref localNormal, entryAxis, entrySign);
        normal = Vector3.Normalize(Vector3.Transform(localNormal, shape.Rotation));
        return true;
    }

    internal static bool RaycastCapsule(
        in ShapeInstance shape,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal)
    {
        distance = 0.0f;
        point = origin;
        normal = -direction;

        ColliderOverlapQueries.ClosestPointsRayToSegment(origin, direction, shape.SegmentA, shape.SegmentB, out float alongRay, out float alongSegment);
        Vector3 onRay = origin + (direction * alongRay);
        Vector3 onSegment = shape.SegmentA + ((shape.SegmentB - shape.SegmentA) * alongSegment);
        float gap = Vector3.Distance(onRay, onSegment);

        if (gap > shape.Radius)
        {
            return false;
        }

        float half = MathF.Sqrt(MathF.Max(shape.Radius * shape.Radius - gap * gap, 0.0f));
        float entry = alongRay - half;

        if (entry < 0.0f)
        {
            entry = 0.0f;
        }

        if (entry > maxDistance)
        {
            return false;
        }

        distance = entry;
        point = origin + (direction * entry);

        Vector3 towardsLine = ColliderOverlapQueries.ClosestPointOnSegment(shape.SegmentA, shape.SegmentB, point) - point;
        normal = towardsLine.LengthSquared() < ColliderShape.Epsilon ? -direction : Vector3.Normalize(towardsLine);
        return true;
    }


    internal static float Component(Vector3 value, int axis) => axis switch
    {
        0 => value.X,
        1 => value.Y,
        _ => value.Z
    };

    internal static void SetComponent(ref Vector3 value, int axis, float component)
    {
        switch (axis)
        {
            case 0:
                value.X = component;
                break;
            case 1:
                value.Y = component;
                break;
            default:
                value.Z = component;
                break;
        }
    }
}
