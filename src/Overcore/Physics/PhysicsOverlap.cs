using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

internal static class PhysicsOverlap
{
    // ---- Volumes ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Every collider overlapping a sphere, Unity's <c>Physics.OverlapSphere</c>.
    /// </summary>
    /// <param name="position">The sphere's centre, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static Collider[] OverlapSphere(
        Vector3 position,
        float radius,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (radius <= 0.0f || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return [];
        }

        List<Collider> found = [];

        foreach (Collider collider in world.Colliders)
        {
            if (PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction)
                && ColliderGeometry.OverlapsSphere(ColliderGeometry.From(collider), position, radius))
            {
                found.Add(collider);
            }
        }

        return [.. found];
    }

    /// <summary>True when anything overlaps a sphere, Unity's <c>Physics.CheckSphere</c>.</summary>
    /// <param name="position">The sphere's centre, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool CheckSphere(
        Vector3 position,
        float radius,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (radius <= 0.0f || !PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return false;
        }

        foreach (Collider collider in world.Colliders)
        {
            if (PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction)
                && ColliderGeometry.OverlapsSphere(ColliderGeometry.From(collider), position, radius))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Every collider overlapping a box, Unity's <c>Physics.OverlapBox</c>.</summary>
    /// <param name="center">The box's centre, in world space.</param>
    /// <param name="halfExtents">Half the box's size along each of its axes.</param>
    /// <param name="orientation">How the box is turned; an unrotated box when omitted.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static Collider[] OverlapBox(
        Vector3 center,
        Vector3 halfExtents,
        Quaternion orientation = default,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (!PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return [];
        }

        Quaternion rotation = orientation == default ? Quaternion.Identity : orientation;
        List<Collider> found = [];

        foreach (Collider collider in world.Colliders)
        {
            if (PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction)
                && ColliderGeometry.OverlapsBox(ColliderGeometry.From(collider), center, rotation, halfExtents))
            {
                found.Add(collider);
            }
        }

        return [.. found];
    }

    /// <summary>True when anything overlaps a box, Unity's <c>Physics.CheckBox</c>.</summary>
    /// <param name="center">The box's centre, in world space.</param>
    /// <param name="halfExtents">Half the box's size along each of its axes.</param>
    /// <param name="orientation">How the box is turned; an unrotated box when omitted.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool CheckBox(
        Vector3 center,
        Vector3 halfExtents,
        Quaternion orientation = default,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        if (!PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world))
        {
            return false;
        }

        Quaternion rotation = orientation == default ? Quaternion.Identity : orientation;

        foreach (Collider collider in world.Colliders)
        {
            if (PhysicsQueryHelpers.IsCandidate(collider, layerMask, queryTriggerInteraction)
                && ColliderGeometry.OverlapsBox(ColliderGeometry.From(collider), center, rotation, halfExtents))
            {
                return true;
            }
        }

        return false;
    }
}
