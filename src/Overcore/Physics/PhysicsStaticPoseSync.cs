using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using Overcore.Components;
using Overcore.Core.Logging;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Overcore.Core.Physics;

/// <summary>
/// Keeps the Bepu side of the world in agreement with component transforms: fixed shapes follow the object
/// they belong to, and body poses are copied back after the steps.
/// </summary>
internal static class PhysicsStaticPoseSync
{
    /// <summary>
    /// Keeps fixed shapes aligned with transforms, rebuilding them when their world scale changes.
    /// </summary>
    /// <remarks>
    /// A collider with no rigid body is a static in Bepu, and Bepu never looks at the transform again once it has
    /// the pose or shape: this is where both are kept in agreement, so moving, rotating, or scaling a static
    /// collider updates solver contacts as well as query geometry.
    /// </remarks>
    public static void RefreshStaticPoses(Simulation simulation, PhysicsColliderRegistry registry)
    {
        if (registry.StaticColliderCount == 0)
        {
            return;
        }

        foreach ((int handleValue, Collider collider) in registry.StaticColliders.ToArray())
        {
            StaticHandle handle = new(handleValue);

            if (!simulation.Statics.StaticExists(handle) || !registry.TryGetStaticShape(handleValue, out TypedIndex shape))
            {
                continue;
            }

            collider.GetWorldPose(out Vector3 center, out Quaternion rotation, out Vector3 scale);
            if (!registry.TryGetStaticScale(handleValue, out Vector3 previousScale) ||
                Vector3.DistanceSquared(scale, previousScale) > 1e-8f)
            {
                registry.Refresh(collider);
                continue;
            }

            simulation.Statics.GetDescription(handle, out StaticDescription current);
            center += Vector3.Transform(collider.BepuShapeCenterOffset, rotation);

            bool samePlace = (current.Pose.Position - center).LengthSquared() <= 1.0e-8f;
            bool sameTurn = MathF.Abs(Quaternion.Dot(current.Pose.Orientation, rotation)) >= 0.9999995f;

            if (samePlace && sameTurn)
            {
                continue;
            }

            simulation.Statics.ApplyDescription(handle, new StaticDescription(new RigidPose(center, rotation), shape));
        }
    }

    public static void SyncTransforms(Simulation simulation, PhysicsColliderRegistry registry)
    {
        foreach ((BodyHandle handle, RigidBody bodyComponent) in registry.BodyComponents)
        {
            BodyReference bodyReference = simulation.Bodies.GetBodyReference(handle);

            if (!bodyReference.Exists)
            {
                continue;
            }

            bodyComponent.ApplyBodyPose(bodyReference.Pose.Position, bodyReference.Pose.Orientation);
        }
    }
}
