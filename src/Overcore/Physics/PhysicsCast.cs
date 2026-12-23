using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

internal static class PhysicsCast
{

    // ---- Casts ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sweeps a sphere along a ray and reports the first collider it would touch, Unity's <c>Physics.SphereCast</c>.
    /// </summary>
    /// <param name="origin">Where the sphere starts, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the sphere is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool SphereCast(
        Vector3 origin,
        float radius,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        hit = default;

        if (radius <= 0.0f || direction.LengthSquared() < 1.0e-12f || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return false;
        }

        Vector3 unit = Vector3.Normalize(direction);
        float reach = PhysicsQueryHelpers.Limit(maxDistance);
        float closest = reach;
        bool found = false;

        foreach (Collider collider in world.Colliders)
        {
            if (!PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction))
            {
                continue;
            }

            ShapeInstance originalShape = ColliderGeometry.From(collider);
            float distance;
            Vector3 point;
            Vector3 normal;
            int triangleIndex = -1;
            if (originalShape.Kind == ShapeKind.Mesh)
            {
                if (!ColliderGeometry.CapsuleCast(originalShape, origin, origin, radius, unit, closest,
                        out distance, out Vector3 surfacePoint, out normal, out triangleIndex))
                {
                    continue;
                }

                // The common hit construction below subtracts the radius to recover the surface point.
                point = surfacePoint + normal * radius;
            }
            else
            {
                ShapeInstance shape = PhysicsQueryHelpers.Inflate(originalShape, radius);
                if (!ColliderGeometry.Raycast(shape, origin, unit, closest, out distance, out point, out normal))
                {
                    continue;
                }
            }

            if (distance > closest)
            {
                continue;
            }

            closest = distance;
            found = true;
            hit = new RaycastHit
            {
                Collider = collider,
                Point = point - (normal * radius),
                Normal = normal,
                Distance = distance,
                Origin = origin,
                TriangleIndex = triangleIndex
            };
        }

        return found;
    }

    /// <summary>Every collider a swept sphere would touch, nearest first, Unity's <c>Physics.SphereCastAll</c>.</summary>
    /// <param name="origin">Where the sphere starts, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="maxDistance">How far the sphere is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static RaycastHit[] SphereCastAll(
        Vector3 origin,
        float radius,
        Vector3 direction,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (radius <= 0.0f || direction.LengthSquared() < 1.0e-12f || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return [];
        }

        Vector3 unit = Vector3.Normalize(direction);
        float reach = PhysicsQueryHelpers.Limit(maxDistance);
        List<RaycastHit> hits = [];

        foreach (Collider collider in world.Colliders)
        {
            if (!PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction))
            {
                continue;
            }

            ShapeInstance originalShape = ColliderGeometry.From(collider);
            float distance;
            Vector3 point;
            Vector3 normal;
            int triangleIndex = -1;
            if (originalShape.Kind == ShapeKind.Mesh)
            {
                if (!ColliderGeometry.CapsuleCast(originalShape, origin, origin, radius, unit, reach,
                        out distance, out Vector3 surfacePoint, out normal, out triangleIndex))
                {
                    continue;
                }

                point = surfacePoint + normal * radius;
            }
            else
            {
                ShapeInstance shape = PhysicsQueryHelpers.Inflate(originalShape, radius);
                if (!ColliderGeometry.Raycast(shape, origin, unit, reach, out distance, out point, out normal))
                {
                    continue;
                }
            }

            hits.Add(new RaycastHit
            {
                Collider = collider,
                Point = point - (normal * radius),
                Normal = normal,
                Distance = distance,
                Origin = origin,
                TriangleIndex = triangleIndex
            });
        }

        hits.Sort((left, right) => left.Distance.CompareTo(right.Distance));
        return [.. hits];
    }

    /// <summary>
    /// Sweeps an upright or arbitrarily oriented capsule through the active physics world using conservative
    /// advancement over capsule-to-collider separation. The controller component uses the internal overload to
    /// ignore its own object.
    /// </summary>
    public static bool CapsuleCast(
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        CapsuleCastCore(point1, point2, radius, direction, out hit, maxDistance, layerMask, queryTriggerInteraction, null);
    internal static bool CapsuleCastCore(
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance,
        int layerMask,
        QueryTriggerInteraction queryTriggerInteraction,
        GameObject? ignoredObject,
        bool respectCharacterControllerSettings = false,
        IReadOnlyList<Collider>? candidates = null)
    {
        hit = default;
        if (radius <= 0f || direction.LengthSquared() < 1e-12f || float.IsNaN(maxDistance) || maxDistance <= 0f ||
            !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world)) return false;

        float distanceLimit = maxDistance;
        bool hitTriggers = queryTriggerInteraction switch
        {
            QueryTriggerInteraction.Ignore => false,
            QueryTriggerInteraction.Collide => true,
            _ => PhysicsSettings.QueriesHitTriggers
        };
        Vector3 unit = Vector3.Normalize(direction);
        bool boundedSweep = float.IsFinite(distanceLimit);
        Vector3 sweepDisplacement = boundedSweep ? unit * distanceLimit : Vector3.Zero;
        Vector3 radiusVector = new(radius);
        Vector3 sweepMin = Vector3.Min(Vector3.Min(point1, point2),
            Vector3.Min(point1 + sweepDisplacement, point2 + sweepDisplacement)) - radiusVector;
        Vector3 sweepMax = Vector3.Max(Vector3.Max(point1, point2),
            Vector3.Max(point1 + sweepDisplacement, point2 + sweepDisplacement)) + radiusVector;
        bool hitAnything = false;
        float closest = distanceLimit;

        foreach (Collider collider in candidates ?? world.Colliders)
        {
            GameObject? gameObject = collider.GameObject;
            if (collider.IsDestroyed || !collider.IsActive || gameObject is null || !gameObject.ActiveInHierarchy ||
                (collider.IsTrigger && !hitTriggers) || ReferenceEquals(gameObject, ignoredObject) ||
                (respectCharacterControllerSettings && collider is CharacterController { DetectCollisions: false }) ||
                (layerMask & (1 << gameObject.Layer)) == 0 ||
                (ignoredObject is not null && PhysicsLayerMatrix.IgnoredLayers[ignoredObject.Layer, gameObject.Layer]))
                continue;

            if (boundedSweep)
            {
                var colliderBounds = collider.Bounds;
                if (!PhysicsQueryHelpers.BoundsOverlap(sweepMin, sweepMax, colliderBounds.Min, colliderBounds.Max)) continue;
            }

            ShapeInstance shape = ColliderGeometry.From(collider);
            if (!ColliderGeometry.CapsuleCast(shape, point1, point2, radius, unit, closest,
                out float travelled, out Vector3 point, out Vector3 normal, out int triangleIndex)) continue;
            if (travelled > closest) continue;

            closest = travelled;
            hitAnything = true;
            hit = new RaycastHit
            {
                Collider = collider,
                Distance = travelled,
                Point = point,
                Normal = normal,
                Origin = point1,
                TriangleIndex = triangleIndex
            };
        }
        return hitAnything;
    }

    /// <summary>Sweeps an oriented box and reports the nearest collider it touches.</summary>
    public static bool BoxCast(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 direction,
        out RaycastHit hit,
        Quaternion orientation = default,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        BoxCastCore(center, halfExtents, direction, orientation, maxDistance, layerMask,
            queryTriggerInteraction, out hit, null);

    /// <summary>Every collider an oriented box sweep touches, nearest first.</summary>
    public static RaycastHit[] BoxCastAll(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 direction,
        Quaternion orientation = default,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        List<RaycastHit> hits = [];
        BoxCastCore(center, halfExtents, direction, orientation, maxDistance, layerMask,
            queryTriggerInteraction, out _, hits);
        hits.Sort((left, right) => left.Distance.CompareTo(right.Distance));
        return [.. hits];
    }

    internal static bool BoxCastCore(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 direction,
        Quaternion orientation,
        float maxDistance,
        int layerMask,
        QueryTriggerInteraction queryTriggerInteraction,
        out RaycastHit hit,
        List<RaycastHit>? allHits)
    {
        hit = default;
        if (direction.LengthSquared() < 1e-12f
            || halfExtents.X <= 0f || halfExtents.Y <= 0f || halfExtents.Z <= 0f
            || !float.IsFinite(halfExtents.X) || !float.IsFinite(halfExtents.Y) || !float.IsFinite(halfExtents.Z)
            || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return false;
        }

        Quaternion rotation = orientation == default ? Quaternion.Identity : orientation;
        Vector3 unit = Vector3.Normalize(direction);
        float reach = PhysicsQueryHelpers.Limit(maxDistance);
        float closest = reach;
        bool found = false;
        Vector3 x = Vector3.Transform(Vector3.UnitX, rotation) * halfExtents.X;
        Vector3 y = Vector3.Transform(Vector3.UnitY, rotation) * halfExtents.Y;
        Vector3 z = Vector3.Transform(Vector3.UnitZ, rotation) * halfExtents.Z;
        Vector3 extent = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
        Vector3 end = float.IsFinite(reach) ? center + unit * reach : center;
        Vector3 sweepMin = Vector3.Min(center, end) - extent;
        Vector3 sweepMax = Vector3.Max(center, end) + extent;

        foreach (Collider collider in world.Colliders)
        {
            if (!PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction)) continue;
            if (float.IsFinite(reach))
            {
                BoundingBox bounds = collider.Bounds;
                if (!PhysicsQueryHelpers.BoundsOverlap(sweepMin, sweepMax, bounds.Min, bounds.Max)) continue;
            }

            if (!ColliderGeometry.BoxCast(ColliderGeometry.From(collider), center, halfExtents, rotation,
                    unit, allHits is null ? closest : reach,
                    out float travelled, out Vector3 point, out Vector3 normal, out int triangleIndex)
                || travelled > closest)
            {
                continue;
            }

            found = true;
            RaycastHit current = new()
            {
                Collider = collider,
                Distance = travelled,
                Point = point,
                Normal = normal,
                Origin = center,
                TriangleIndex = triangleIndex
            };
            if (allHits is not null)
            {
                allHits.Add(current);
            }
            else
            {
                closest = travelled;
                hit = current;
            }
        }

        return found;
    }
}
