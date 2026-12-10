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
/// Decides whether a pair of collidables touches at all — layers, triggers, and joints that suppress
/// collision — and what friction and bounce that contact uses.
/// </summary>
internal sealed class PhysicsContactPolicy
{
    private readonly PhysicsColliderRegistry _registry;

    // Collider pairs a joint with EnableCollision off has told the world to ignore, keyed like collision events.
    private readonly HashSet<long> _jointBlockedPairs = [];

    public PhysicsContactPolicy(PhysicsColliderRegistry registry) => _registry = registry;

    /// <summary>True when contacts between two collidables are solved, which triggers and ignored layers never are.</summary>
    /// <param name="a">One collidable.</param>
    /// <param name="b">The other collidable.</param>
    public bool ContactsAllowed(CollidableReference a, CollidableReference b)
    {
        Collider? colliderA = _registry.FindCollider(a);
        Collider? colliderB = _registry.FindCollider(b);

        if (colliderA is null && colliderB is null)
        {
            // Two bodies without colliders: nothing to report and nothing to filter, so they behave as they always did.
            return true;
        }

        if (colliderA?.IsTrigger == true || colliderB?.IsTrigger == true)
        {
            return false;
        }

        // A joint with EnableCollision off suppresses the contact between its two colliders, solver and events alike.
        if (colliderA is not null && colliderB is not null && _jointBlockedPairs.Contains(PairKey(colliderA, colliderB)))
        {
            return false;
        }

        return colliderA is null || colliderB is null || PhysicsLayerMatrix.LayersInteract(colliderA, colliderB);
    }

    /// <summary>Tells the world to ignore contacts between two colliders, for a joint with collision disabled.</summary>
    public void Block(Collider a, Collider b) => _jointBlockedPairs.Add(PairKey(a, b));

    /// <summary>Lifts a joint's collision suppression, when it detaches, breaks or is disabled.</summary>
    public void Unblock(Collider a, Collider b) => _jointBlockedPairs.Remove(PairKey(a, b));

    /// <summary>The friction and bounce of a pair of collidables, which the solver uses for that contact only.</summary>
    /// <param name="a">One collidable.</param>
    /// <param name="b">The other collidable.</param>
    public PairMaterialProperties MaterialFor(CollidableReference a, CollidableReference b)
    {
        ReadSurface(a, out float frictionA, out float bouncinessA);
        ReadSurface(b, out float frictionB, out float bouncinessB);

        // Friction combines as a geometric mean, so the slippier surface has the larger say; bounce takes the
        // livelier of the two, which is what makes a dropped ball bounce off a floor that does not.
        float friction = MathF.Sqrt(MathF.Max(frictionA, 0.0f) * MathF.Max(frictionB, 0.0f));
        float bounciness = Math.Clamp(MathF.Max(bouncinessA, bouncinessB), 0.0f, 1.0f);

        return new PairMaterialProperties(
            friction,
            2.0f * (1.0f + bounciness),
            new SpringSettings(30.0f, 1.0f));
    }

    public static long PairKey(in CollidablePair pair)
    {
        uint low = Math.Min(pair.A.Packed, pair.B.Packed);
        uint high = Math.Max(pair.A.Packed, pair.B.Packed);
        return ((long)low << 32) | high;
    }

    public static long PairKey(Collider a, Collider b)
    {
        int first = RuntimeHelpers.GetHashCode(a);
        int second = RuntimeHelpers.GetHashCode(b);
        return ((long)Math.Min(first, second) << 32) | (uint)Math.Max(first, second);
    }

    private void ReadSurface(CollidableReference reference, out float friction, out float bounciness)
    {
        if (_registry.FindCollider(reference) is { } collider)
        {
            friction = collider.Friction;
            bounciness = collider.Bounciness;
            return;
        }

        if (_registry.FindRigidBody(reference) is { } body)
        {
            friction = body.Friction;
            bounciness = body.Bounciness;
            return;
        }

        friction = 0.5f;
        bounciness = 0.0f;
    }

    public void Clear() => _jointBlockedPairs.Clear();
}
