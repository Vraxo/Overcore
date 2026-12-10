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
/// The colliders and bodies a <see cref="PhysicsSystem"/> knows about: which shape each fixed collider added,
/// which body holds which collider, and the lookups the solver callbacks and queries use.
/// </summary>
internal sealed class PhysicsColliderRegistry
{
    private readonly Simulation _simulation;
    private readonly BufferPool _bufferPool;

    private readonly Dictionary<BodyHandle, RigidBody> _bodyHandleToComponent = [];
    private readonly Dictionary<StaticHandle, RigidBody> _staticHandleToComponent = [];
    private readonly Dictionary<int, Collider> _bodyColliders = [];
    private readonly Dictionary<int, Collider> _staticColliders = [];
    private readonly Dictionary<int, TypedIndex> _staticShapes = [];
    private readonly Dictionary<int, Vector3> _staticScales = [];
    private readonly List<Collider> _colliders = [];
    private readonly List<Collider> _triggers = [];

    public PhysicsColliderRegistry(Simulation simulation, BufferPool bufferPool)
    {
        _simulation = simulation;
        _bufferPool = bufferPool;
    }

    /// <summary>Every collider the world knows about, fixed or held by a body.</summary>
    public IReadOnlyList<Collider> Colliders => _colliders;

    /// <summary>The trigger volumes, which are reported by overlap rather than by contact.</summary>
    public List<Collider> Triggers => _triggers;

    /// <summary>The fixed shapes and the colliders behind them, for the per-frame pose sync.</summary>
    public IEnumerable<KeyValuePair<int, Collider>> StaticColliders => _staticColliders;

    public IEnumerable<KeyValuePair<BodyHandle, RigidBody>> BodyComponents => _bodyHandleToComponent;

    public int StaticColliderCount => _staticColliders.Count;

    public bool TryGetStaticShape(int handle, out TypedIndex shape) =>
        _staticShapes.TryGetValue(handle, out shape);

    public bool TryGetStaticScale(int handle, out Vector3 scale) =>
        _staticScales.TryGetValue(handle, out scale);

    /// <summary>
    /// Adds a collider to the world. One without a <see cref="RigidBody"/> becomes a fixed shape here; one with a
    /// body is given its shape by that body, unless it is a trigger, which is a volume and never a surface.
    /// </summary>
    /// <param name="collider">The collider to add.</param>
    public void Register(Collider collider)
    {
        ArgumentNullException.ThrowIfNull(collider);

        if (collider.IsRegistered || collider.IsDestroyed || _colliders.Contains(collider))
        {
            return;
        }

        _colliders.Add(collider);
        collider.IsRegistered = true;

        if (collider.IsTrigger && collider is not CharacterController)
        {
            _triggers.Add(collider);
        }

        if (collider.AttachedRigidBody is { } body)
        {
            // A body that is already running has to be told its shape changed; one that has not started yet
            // takes the collider's shape when it does.
            if (body.HasStarted)
            {
                body.Rebuild();
            }

            return;
        }

        // Controller motion is constrained by Move, but its static solver shape still blocks incoming rigid bodies.
        if (!collider.IsTrigger && (collider is not CharacterController controller || controller.DetectCollisions))
        {
            AddStaticShape(collider);
        }
    }

    /// <summary>Takes a collider, and any fixed shape made for it, out of the world.</summary>
    /// <param name="collider">The collider to remove.</param>
    public void Unregister(Collider collider)
    {
        ArgumentNullException.ThrowIfNull(collider);

        _colliders.Remove(collider);
        _triggers.Remove(collider);
        collider.IsRegistered = false;
        collider.RegisteredWorld = null;

        if (collider.StaticBody is { } handle)
        {
            if (_simulation.Statics.StaticExists(handle))
            {
                _simulation.Statics.Remove(handle);
            }

            if (_staticShapes.Remove(handle.Value, out TypedIndex shape))
            {
                _simulation.Shapes.RemoveAndDispose(shape, _bufferPool);
            }

            _staticScales.Remove(handle.Value);
            _staticColliders.Remove(handle.Value);
            collider.StaticBody = null;
        }

        RemoveColliderFromBodies(collider);
    }

    /// <summary>
    /// Rebuilds a collider's shape after a setting moved: a different size, a different centre, or a switch to or
    /// from being a trigger. A body on the same object is rebuilt with it.
    /// </summary>
    /// <param name="collider">The collider whose shape moved.</param>
    public void Refresh(Collider collider)
    {
        if (!collider.IsRegistered)
        {
            return;
        }

        Unregister(collider);
        Register(collider);
    }

    /// <summary>Remembers a rigid body's collidable so contacts and queries can find the object behind it.</summary>
    /// <param name="bodyComponent">The body that was just added to the simulation.</param>
    public void RegisterBody(RigidBody bodyComponent)
    {
        ArgumentNullException.ThrowIfNull(bodyComponent);

        Collider? collider = bodyComponent.GameObject?.GetComponent<Collider>();

        if (bodyComponent.BepuBodyHandle is { } bodyHandle)
        {
            _bodyHandleToComponent[bodyHandle] = bodyComponent;

            if (collider is not null)
            {
                _bodyColliders[bodyHandle.Value] = collider;
            }
        }
        else if (bodyComponent.BepuStaticHandle is { } staticHandle)
        {
            _staticHandleToComponent[staticHandle] = bodyComponent;

            if (collider is not null)
            {
                _staticColliders[staticHandle.Value] = collider;
            }
        }
    }

    /// <summary>Forgets a rigid body's collidable, because the body is leaving the simulation.</summary>
    /// <param name="bodyComponent">The body that is going away.</param>
    public void UnregisterBody(RigidBody bodyComponent)
    {
        ArgumentNullException.ThrowIfNull(bodyComponent);

        if (bodyComponent.BepuBodyHandle is { } bodyHandle)
        {
            _bodyHandleToComponent.Remove(bodyHandle);
            _bodyColliders.Remove(bodyHandle.Value);
        }

        if (bodyComponent.BepuStaticHandle is { } staticHandle)
        {
            _staticHandleToComponent.Remove(staticHandle);
            _staticColliders.Remove(staticHandle.Value);
        }
    }

    /// <summary>The collider behind a collidable, or null when the collidable is a body without one.</summary>
    /// <param name="reference">The collidable to look up.</param>
    internal Collider? FindCollider(CollidableReference reference)
    {
        int handle = reference.RawHandleValue;

        return reference.Mobility == CollidableMobility.Static
            ? _staticColliders.GetValueOrDefault(handle)
            : _bodyColliders.GetValueOrDefault(handle);
    }

    /// <summary>The rigid body behind a collidable, or null when the collidable is a fixed shape.</summary>
    /// <param name="reference">The collidable to look up.</param>
    internal RigidBody? FindRigidBody(CollidableReference reference) =>
        reference.Mobility == CollidableMobility.Static
            ? _staticHandleToComponent.GetValueOrDefault(new StaticHandle(reference.RawHandleValue))
            : _bodyHandleToComponent.GetValueOrDefault(new BodyHandle(reference.RawHandleValue));

    private void AddStaticShape(Collider collider)
    {
        collider.GetWorldPose(out Vector3 center, out Quaternion rotation, out Vector3 scale);
        if (collider.AddBepuShape(_simulation.Shapes, _bufferPool, scale) is not { } shape)
        {
            // An unassigned or empty mesh remains a registered component for queries, but has no native surface.
            return;
        }

        center += Vector3.Transform(collider.BepuShapeCenterOffset, rotation);
        StaticHandle handle = _simulation.Statics.Add(new StaticDescription(new RigidPose(center, rotation), shape));

        collider.StaticBody = handle;
        _staticColliders[handle.Value] = collider;
        _staticShapes[handle.Value] = shape;
        _staticScales[handle.Value] = scale;
    }

    private void RemoveColliderFromBodies(Collider collider)
    {
        foreach (int handle in _bodyColliders.Where(pair => pair.Value == collider).Select(pair => pair.Key).ToList())
        {
            _bodyColliders.Remove(handle);
        }

        foreach (int handle in _staticColliders.Where(pair => pair.Value == collider).Select(pair => pair.Key).ToList())
        {
            _staticColliders.Remove(handle);
        }
    }

    /// <summary>Forgets every collider, leaving the components ready to join the next world.</summary>
    public void Clear()
    {
        // Components outlive the world in editor play/stop. A disposed world must not leave them thinking their
        // shape is still registered, or the next world would skip them.
        foreach (Collider collider in _colliders)
        {
            collider.IsRegistered = false;
            collider.RegisteredWorld = null;
        }

        _colliders.Clear();
        _triggers.Clear();
        _bodyColliders.Clear();
        _staticColliders.Clear();
        _staticShapes.Clear();
        _staticScales.Clear();
        _bodyHandleToComponent.Clear();
        _staticHandleToComponent.Clear();
    }
}
