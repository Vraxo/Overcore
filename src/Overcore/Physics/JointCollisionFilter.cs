using Overcore.Core;
using Overcore.Core.Physics;

namespace Overcore.Components;

/// <summary>
/// Suppresses contacts between the two colliders a joint connects, for as long as the joint is attached and
/// <see cref="Joint.EnableCollision"/> is off — the solver and the event dispatch both honour it.
/// </summary>
internal sealed class JointCollisionFilter
{
    private bool _registered;
    private Collider? _filterA;
    private Collider? _filterB;

    /// <summary>Registers or lifts the suppression for the joint's current state.</summary>
    public void Refresh(
        PhysicsSystem? physics,
        bool attached,
        bool enableCollision,
        GameObject? gameObject,
        RigidBody? connectedBody)
    {
        Unregister(physics);

        if (enableCollision || !attached || physics is null || gameObject is null || connectedBody is null)
        {
            return;
        }

        Collider? a = gameObject.GetComponent<Collider>();
        Collider? b = connectedBody.GameObject?.GetComponent<Collider>();
        if (a is null || b is null || ReferenceEquals(a, b))
        {
            return;
        }

        physics.BlockCollisionPair(a, b);
        _filterA = a;
        _filterB = b;
        _registered = true;
    }

    /// <summary>Lifts the suppression, if one is registered.</summary>
    public void Unregister(PhysicsSystem? physics)
    {
        if (_registered && physics is not null && _filterA is not null && _filterB is not null)
        {
            physics.UnblockCollisionPair(_filterA, _filterB);
        }

        _registered = false;
        _filterA = null;
        _filterB = null;
    }

    /// <summary>Forgets the registration without touching the world, for a clone that must not share it.</summary>
    public void Reset()
    {
        _registered = false;
        _filterA = null;
        _filterB = null;
    }
}
