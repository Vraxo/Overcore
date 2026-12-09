using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

public static partial class Physics
{
    private static int LayerOf(Collider collider) => collider.GameObject?.Layer ?? Layers.Default;

    private static bool TryGetWorld(out PhysicsSystem world)
    {
        if (PhysicsSystem.Active is { } active)
        {
            world = active;
            return true;
        }

        world = null!;
        return false;
    }

    private static bool IsCandidate(Collider collider, int layerMask, QueryTriggerInteraction queryTriggerInteraction)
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
            _ => QueriesHitTriggers
        };

        return !collider.IsTrigger || hitTriggers;
    }

    private static float Limit(float maxDistance) =>
        maxDistance <= 0.0f || float.IsInfinity(maxDistance) ? float.PositiveInfinity : maxDistance;

    /// <summary>Grows a shape by a radius, which is what turning a ray into a sphere cast means.</summary>
    private static ShapeInstance Inflate(in ShapeInstance shape, float radius)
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
}
