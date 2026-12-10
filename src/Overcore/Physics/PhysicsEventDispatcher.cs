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
using BoundingBox = Overcore.Components.BoundingBox;

namespace Overcore.Core.Physics;

/// <summary>
/// Turns the contacts buffered during a step into collision and trigger callbacks: enter, stay and exit,
/// told to every live script on the objects involved.
/// </summary>
internal sealed class PhysicsEventDispatcher
{
    private readonly PhysicsColliderRegistry _registry;
    private readonly PhysicsContactStore _contacts;

    // Swapped at the end of every step, so yesterday's pairs become the ones to compare against.
    private Dictionary<long, CollisionPair> _activeCollisions = [];
    private Dictionary<long, CollisionPair> _currentCollisions = [];
    private Dictionary<long, TriggerPair> _activeTriggers = [];
    private Dictionary<long, TriggerPair> _currentTriggers = [];

    public PhysicsEventDispatcher(PhysicsColliderRegistry registry, PhysicsContactStore contacts)
    {
        _registry = registry;
        _contacts = contacts;
    }

    /// <summary>Turns the contacts recorded during the steps into enter, stay and exit calls on the scripts involved.</summary>
    public void DispatchCollisions()
    {
        _currentCollisions.Clear();

        foreach (ContactSample sample in _contacts.Samples())
        {
            long key = PhysicsContactPolicy.PairKey(sample.Pair);

            if (!_currentCollisions.TryGetValue(key, out CollisionPair? pair))
            {
                Collider? colliderA = _registry.FindCollider(sample.Pair.A);
                Collider? colliderB = _registry.FindCollider(sample.Pair.B);

                if (colliderA is null || colliderB is null)
                {
                    continue;
                }

                pair = new CollisionPair(colliderA, colliderB);
                _currentCollisions[key] = pair;
            }

            pair.Add(sample);
        }

        foreach ((long key, CollisionPair pair) in _currentCollisions)
        {
            bool enter = !_activeCollisions.ContainsKey(key);
            NotifyCollision(pair, enter ? CollisionPhase.Enter : CollisionPhase.Stay);
        }

        foreach ((long key, CollisionPair pair) in _activeCollisions)
        {
            if (!_currentCollisions.ContainsKey(key))
            {
                NotifyCollision(pair, CollisionPhase.Exit);
            }
        }

        (_activeCollisions, _currentCollisions) = (_currentCollisions, _activeCollisions);
        _currentCollisions.Clear();
    }

    /// <summary>Reports the trigger volumes that have something inside them, and those that just lost it.</summary>
    public void DispatchTriggers()
    {
        _currentTriggers.Clear();

        foreach (Collider trigger in _registry.Triggers)
        {
            if (trigger.GameObject is null)
            {
                continue;
            }

            ShapeInstance triggerShape = ColliderGeometry.From(trigger);
            BoundingBox bounds = ColliderGeometry.Bounds(triggerShape);

            foreach (Collider other in _registry.Colliders)
            {
                if (ReferenceEquals(other, trigger)
                    || other.IsTrigger
                    || other is CharacterController
                    || other.GameObject is null
                    || ReferenceEquals(other.GameObject, trigger.GameObject)
                    || !PhysicsLayerMatrix.LayersInteract(trigger, other))
                {
                    continue;
                }

                BoundingBox otherBounds = ColliderGeometry.Bounds(ColliderGeometry.From(other));

                if (!BoxesOverlap(bounds, otherBounds))
                {
                    continue;
                }

                if (!ColliderGeometry.Overlaps(triggerShape, ColliderGeometry.From(other)))
                {
                    continue;
                }

                long key = PhysicsContactPolicy.PairKey(trigger, other);

                if (!_currentTriggers.ContainsKey(key))
                {
                    _currentTriggers[key] = new TriggerPair(trigger, other);
                }
            }
        }

        foreach ((long key, TriggerPair pair) in _currentTriggers)
        {
            NotifyTrigger(pair, _activeTriggers.ContainsKey(key) ? CollisionPhase.Stay : CollisionPhase.Enter);
        }

        foreach ((long key, TriggerPair pair) in _activeTriggers)
        {
            if (!_currentTriggers.ContainsKey(key))
            {
                NotifyTrigger(pair, CollisionPhase.Exit);
            }
        }

        (_activeTriggers, _currentTriggers) = (_currentTriggers, _activeTriggers);
        _currentTriggers.Clear();
    }

    private void NotifyCollision(CollisionPair pair, CollisionPhase phase)
    {
        Vector3 relativeVelocity = VelocityOf(pair.A) - VelocityOf(pair.B);

        if (pair.A is not CharacterController)
            Notify(pair.A, pair.B, pair.ContactsForA(), relativeVelocity, phase);
        if (pair.B is not CharacterController)
            Notify(pair.B, pair.A, pair.ContactsForB(), -relativeVelocity, phase);
    }

    private void NotifyTrigger(TriggerPair pair, CollisionPhase phase)
    {
        NotifyTrigger(pair.A, pair.B, phase);
        NotifyTrigger(pair.B, pair.A, phase);
    }

    private void NotifyTrigger(Collider receiver, Collider other, CollisionPhase phase)
    {
        foreach (Script script in ScriptsOf(receiver))
        {
            try
            {
                switch (phase)
                {
                    case CollisionPhase.Enter:
                        script.OnTriggerEnter(other);
                        break;
                    case CollisionPhase.Stay:
                        script.OnTriggerStay(other);
                        break;
                    default:
                        script.OnTriggerExit(other);
                        break;
                }
            }
            catch (Exception exception)
            {
                ReportCallbackFailure(script, phase, exception);
            }
        }
    }

    private void Notify(
        Collider receiver,
        Collider other,
        IReadOnlyList<ContactPoint> contacts,
        Vector3 relativeVelocity,
        CollisionPhase phase)
    {
        foreach (Script script in ScriptsOf(receiver))
        {
            try
            {
                switch (phase)
                {
                    case CollisionPhase.Enter:
                        script.OnCollisionEnter(new Collision(other, contacts, relativeVelocity));
                        break;
                    case CollisionPhase.Stay:
                        script.OnCollisionStay(new Collision(other, contacts, relativeVelocity));
                        break;
                    default:
                        // An exit has no contacts left to report; Unity keeps the last set, and so does this.
                        script.OnCollisionExit(new Collision(other, [], relativeVelocity));
                        break;
                }
            }
            catch (Exception exception)
            {
                ReportCallbackFailure(script, phase, exception);
            }
        }
    }

    private static IReadOnlyList<Script> ScriptsOf(Collider collider)
    {
        if (collider.GameObject is not { } gameObject || !collider.IsActive)
        {
            return [];
        }

        List<Script> scripts = [];

        foreach (Script script in gameObject.GetComponents<Script>())
        {
            // A script the author switched off, or its object did, hears nothing: Unity's rule.
            if (script.IsActive && !script.IsSuspended)
            {
                scripts.Add(script);
            }
        }

        return scripts;
    }

    private static void ReportCallbackFailure(Script script, CollisionPhase phase, Exception exception) =>
        Logger.Error(
            $"[Physics] {script.GetType().Name}.{phase} threw on " +
            $"'{script.GameObject?.Name}': {exception.Message}");

    private Vector3 VelocityOf(Collider collider) => collider.AttachedRigidBody?.GetVelocity() ?? Vector3.Zero;

    private static bool BoxesOverlap(BoundingBox a, BoundingBox b) =>
        a.Min.X <= b.Max.X && a.Max.X >= b.Min.X
        && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y
        && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

    /// <summary>Which of the three callbacks a pair of colliders is being reported with.</summary>
    private enum CollisionPhase
    {
        Enter,
        Stay,
        Exit
    }

    /// <summary>Two colliders that are touching in this step, with the places where they touch.</summary>
    /// <remarks>
    /// <see cref="A"/> is always the collider of the pair's first collidable, which is the one the solver measures
    /// its contact offsets from, so a contact point is that object's centre plus the offset.
    /// </remarks>
    private sealed class CollisionPair
    {
        public Collider A { get; }
        public Collider B { get; }

        private readonly List<(Vector3 Offset, Vector3 Normal, float Depth)> _contacts = [];

        public CollisionPair(Collider a, Collider b)
        {
            A = a;
            B = b;
        }

        public void Add(ContactSample sample)
        {
            if (_contacts.Count < ContactSample.MaxPerPair)
            {
                _contacts.Add((sample.Offset, sample.Normal, sample.Depth));
            }
        }

        /// <summary>The contacts as A sees them: the normals already point away from B.</summary>
        public IReadOnlyList<ContactPoint> ContactsForA() => Build(A, B, flip: false);

        /// <summary>The contacts as B sees them: the normals are turned round to point away from A.</summary>
        public IReadOnlyList<ContactPoint> ContactsForB() => Build(B, A, flip: true);

        private List<ContactPoint> Build(Collider receiver, Collider other, bool flip)
        {
            List<ContactPoint> points = new(_contacts.Count);

            foreach ((Vector3 offset, Vector3 normal, float depth) in _contacts)
            {
                points.Add(new ContactPoint
                {
                    ThisCollider = receiver,
                    OtherCollider = other,
                    Point = A.WorldCenter + offset,
                    Normal = flip ? -normal : normal,
                    Separation = -depth
                });
            }

            return points;
        }
    }

    /// <summary>Two colliders overlapping because one of them is a trigger.</summary>
    private sealed class TriggerPair
    {
        public Collider A { get; }
        public Collider B { get; }

        public TriggerPair(Collider a, Collider b)
        {
            A = a;
            B = b;
        }
    }
}
