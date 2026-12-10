using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

internal static class PhysicsRaycast
{
    // ---- Rays -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Casts a ray and reports the closest collider it meets, Unity's <c>Physics.Raycast</c>.
    /// </summary>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes; it is normalized, so its length does not matter.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    /// <returns>True when the ray met something.</returns>
    public static bool Raycast(
        Vector3 origin,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        hit = default;

        if (direction.LengthSquared() < 1.0e-12f || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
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

            if (!ColliderGeometry.Raycast(
                ColliderGeometry.From(collider), origin, unit, closest,
                out float distance, out Vector3 point, out Vector3 normal, out int triangleIndex))
            {
                continue;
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
                Point = point,
                Normal = normal,
                Distance = distance,
                Origin = origin,
                TriangleIndex = triangleIndex
            };
        }

        return found;
    }

    /// <summary>Casts a ray and reports the closest collider it meets.</summary>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask = ~0) =>
        Raycast(origin, direction, out _, maxDistance, layerMask);

    /// <summary>Casts a prepared ray and reports the closest collider it meets.</summary>
    /// <param name="ray">The ray to cast.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool Raycast(
        Ray ray,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        Raycast(ray.Origin, ray.Direction, out hit, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Every collider a ray meets, nearest first, Unity's <c>Physics.RaycastAll</c>.</summary>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static RaycastHit[] RaycastAll(
        Vector3 origin,
        Vector3 direction,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (direction.LengthSquared() < 1.0e-12f || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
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

            if (!ColliderGeometry.Raycast(
                ColliderGeometry.From(collider), origin, unit, reach,
                out float distance, out Vector3 point, out Vector3 normal, out int triangleIndex))
            {
                continue;
            }

            hits.Add(new RaycastHit
            {
                Collider = collider,
                Point = point,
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
    /// Checks the straight line between two places and reports the first collider on it, Unity's <c>Physics.Linecast</c>.
    /// </summary>
    /// <param name="start">Where the line starts, in world space.</param>
    /// <param name="end">Where it ends, in world space.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool Linecast(
        Vector3 start,
        Vector3 end,
        out RaycastHit hit,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        Vector3 direction = end - start;
        return Raycast(start, direction, out hit, direction.Length(), layerMask, queryTriggerInteraction);
    }

    /// <summary>Checks the straight line between two places, Unity's <c>Physics.Linecast</c>.</summary>
    /// <param name="start">Where the line starts, in world space.</param>
    /// <param name="end">Where it ends, in world space.</param>
    /// <param name="layerMask">The layers to look at.</param>
    public static bool Linecast(Vector3 start, Vector3 end, int layerMask = ~0) =>
        Linecast(start, end, out _, layerMask);
}
