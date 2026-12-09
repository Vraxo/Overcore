using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>
/// Shared helpers for physics query evaluation: world lookup, candidate filtering, and shape/range utilities.
/// </summary>
internal static class PhysicsQueryHelpers
{
    internal static int LayerOf(Collider collider) => collider.GameObject?.Layer ?? Layers.Default;

    internal static bool TryGetWorld(out PhysicsSystem world)
    {
        if (PhysicsSystem.Active is { } active)
        {
            world = active;
            return true;
        }

        world = null!;
        return false;
    }

    internal static bool IsCandidate(Collider collider, int layerMask, QueryTriggerInteraction queryTriggerInteraction)
    {
        if (collider.IsDestroyed || !collider.IsActive || collider.GameObject is not { } gameObject)
        {
            return false;
        }

        if (!gameObject.ActiveInHierarchy)
        {
            return false;
        }

        if ((layerMask & (1 << gameObject.Layer)) == 0)
        {
            return false;
        }

        bool hitTriggers = queryTriggerInteraction switch
        {
            QueryTriggerInteraction.Ignore => false,
            QueryTriggerInteraction.Collide => true,
            _ => PhysicsSettings.QueriesHitTriggers
        };

        if (collider.IsTrigger && !hitTriggers)
        {
            return false;
        }

        return true;
    }

    internal static float Limit(float maxDistance) =>
        maxDistance <= 0.0f || float.IsInfinity(maxDistance) ? float.PositiveInfinity : maxDistance;

    /// <summary>Grows a shape by a radius, which is what turning a ray into a sphere cast means.</summary>
    internal static ShapeInstance Inflate(in ShapeInstance shape, float radius)
    {
        return shape.Kind switch
        {
            ShapeKind.Box => new ShapeInstance
            {
                Kind = ShapeKind.Box,
                Center = shape.Center,
                Rotation = shape.Rotation,
                HalfExtents = shape.HalfExtents + new Vector3(radius)
            },
            ShapeKind.Capsule => new ShapeInstance
            {
                Kind = ShapeKind.Capsule,
                Center = shape.Center,
                Rotation = shape.Rotation,
                Radius = shape.Radius + radius,
                SegmentA = shape.SegmentA,
                SegmentB = shape.SegmentB
            },
            _ => new ShapeInstance
            {
                Kind = ShapeKind.Sphere,
                Center = shape.Center,
                Rotation = shape.Rotation,
                Radius = shape.Radius + radius
            }
        };
    }

    internal static bool BoundsOverlap(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB) =>
        minA.X <= maxB.X && maxA.X >= minB.X
        && minA.Y <= maxB.Y && maxA.Y >= minB.Y
        && minA.Z <= maxB.Z && maxA.Z >= minB.Z;
}
