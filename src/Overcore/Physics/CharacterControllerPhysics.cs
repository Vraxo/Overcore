using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

internal static class CharacterControllerPhysics
{
    internal static bool CapsuleCastForController(
        Vector3 point1, Vector3 point2, float radius, Vector3 displacement, GameObject owner, out RaycastHit hit,
        IReadOnlyList<Collider>? candidates = null) =>
        PhysicsCast.CapsuleCastCore(point1, point2, radius, displacement, out hit, displacement.Length(), ~0,
            QueryTriggerInteraction.Ignore, owner, respectCharacterControllerSettings: true, candidates);

    /// <summary>Fills <paramref name="results"/> with the colliders whose bounds touch a box, in world order.</summary>
    internal static void CollectColliders(Vector3 min, Vector3 max, List<Collider> results)
    {
        results.Clear();
        if (!PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world)) return;

        foreach (Collider collider in world.Colliders)
        {
            // A controller that blocks nobody is no obstacle, and there may be a hundred of them.
            if (collider is CharacterController { DetectCollisions: false }
                || collider.IsDestroyed || !collider.IsActive) continue;

            var bounds = collider.QueryBounds;
            if (BoundsOverlap(min, max, bounds.Min, bounds.Max)) results.Add(collider);
        }
    }

    internal static Collider[] ControllerTriggerColliders(GameObject owner)
    {
        if (!PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world)) return [];
        return [.. world.Colliders.Where(collider =>
            collider.IsTrigger && !collider.IsDestroyed && collider.IsActive &&
            collider.GameObject is { ActiveInHierarchy: true } gameObject &&
            !ReferenceEquals(gameObject, owner) && !PhysicsLayerMatrix.IgnoredLayers[owner.Layer, gameObject.Layer])];
    }

    internal static bool CapsuleCastTriggerForController(
        Collider trigger,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 displacement,
        GameObject owner)
    {
        float distance = displacement.Length();
        if (distance <= 1e-6f || trigger.IsDestroyed || !trigger.IsActive ||
            trigger.GameObject is not { ActiveInHierarchy: true } triggerObject ||
            ReferenceEquals(triggerObject, owner) || PhysicsLayerMatrix.IgnoredLayers[owner.Layer, triggerObject.Layer]) return false;

        Vector3 radiusVector = new(radius);
        Vector3 sweepMin = Vector3.Min(Vector3.Min(point1, point2),
            Vector3.Min(point1 + displacement, point2 + displacement)) - radiusVector;
        Vector3 sweepMax = Vector3.Max(Vector3.Max(point1, point2),
            Vector3.Max(point1 + displacement, point2 + displacement)) + radiusVector;
        var triggerBounds = trigger.Bounds;
        if (!BoundsOverlap(sweepMin, sweepMax, triggerBounds.Min, triggerBounds.Max)) return false;

        return ColliderGeometry.CapsuleCast(
            ColliderGeometry.From(trigger), point1, point2, radius, displacement / distance, distance,
            out _, out _, out _);
    }

    internal static Collider[] OverlapTriggersForController(
        Vector3 point1, Vector3 point2, float radius, GameObject owner)
    {
        if (!PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world)) return [];

        ShapeInstance controllerShape = new()
        {
            Kind = ShapeKind.Capsule,
            Center = (point1 + point2) * 0.5f,
            Radius = radius,
            SegmentA = point1,
            SegmentB = point2
        };
        Vector3 radiusVector = new(radius);
        Vector3 controllerMin = Vector3.Min(point1, point2) - radiusVector;
        Vector3 controllerMax = Vector3.Max(point1, point2) + radiusVector;
        List<Collider> overlaps = [];
        foreach (Collider collider in world.Colliders)
        {
            GameObject? gameObject = collider.GameObject;
            if (!collider.IsTrigger || collider.IsDestroyed || !collider.IsActive || gameObject is null ||
                !gameObject.ActiveInHierarchy || ReferenceEquals(gameObject, owner) ||
                PhysicsLayerMatrix.IgnoredLayers[owner.Layer, gameObject.Layer]) continue;

            var triggerBounds = collider.Bounds;
            if (!BoundsOverlap(controllerMin, controllerMax, triggerBounds.Min, triggerBounds.Max)) continue;
            if (ColliderGeometry.Overlaps(controllerShape, ColliderGeometry.From(collider))) overlaps.Add(collider);
        }
        return [.. overlaps];
    }

    private static bool BoundsOverlap(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB) =>
        minA.X <= maxB.X && maxA.X >= minB.X &&
        minA.Y <= maxB.Y && maxA.Y >= minB.Y &&
        minA.Z <= maxB.Z && maxA.Z >= minB.Z;

    internal static bool TryGetCapsulePenetration(
        Vector3 point1, Vector3 point2, float radius, GameObject owner, out Vector3 correction, out float depth,
        IReadOnlyList<Collider>? candidates = null)
    {
        correction = Vector3.Zero;
        depth = 0f;
        if (!PhysicsQueryHelpers.TryGetWorld(out PhysicsSystem? world)) return false;

        Vector3 deepestNormal = Vector3.Zero;
        Vector3 radiusVector = new(radius);
        Vector3 capsuleMin = Vector3.Min(point1, point2) - radiusVector;
        Vector3 capsuleMax = Vector3.Max(point1, point2) + radiusVector;
        foreach (Collider collider in candidates ?? world.Colliders)
        {
            GameObject? gameObject = collider.GameObject;
            if (collider.IsDestroyed || !collider.IsActive || gameObject is null || !gameObject.ActiveInHierarchy ||
                collider.IsTrigger || collider is CharacterController || ReferenceEquals(gameObject, owner) ||
                PhysicsLayerMatrix.IgnoredLayers[owner.Layer, gameObject.Layer] ||
                collider.AttachedRigidBody is { IsStatic: false }) continue;

            var colliderBounds = collider.Bounds;
            if (!BoundsOverlap(capsuleMin, capsuleMax, colliderBounds.Min, colliderBounds.Max)) continue;

            float separation = ColliderGeometry.CapsuleSeparation(
                ColliderGeometry.From(collider), point1, point2, radius, out Vector3 normal);
            if (separation >= -depth) continue;
            depth = -separation;
            deepestNormal = normal;
        }

        if (depth <= 0f) return false;
        correction = deepestNormal * depth;
        return true;
    }
}
