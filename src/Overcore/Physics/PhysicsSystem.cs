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
/// The world bodies move in, stepped at a fixed rate: the simulation itself and the fixed-step clock, on top of
/// <see cref="PhysicsColliderRegistry"/>, <see cref="PhysicsContactPolicy"/>,
/// <see cref="PhysicsStaticPoseSync"/>, <see cref="PhysicsContactStore"/> and
/// <see cref="PhysicsEventDispatcher"/>.
/// </summary>
/// <remarks>
/// <para>
/// A frame is cut into fixed steps of <see cref="FixedTimeStep"/>, usually 1/60 s, and each step runs
/// <see cref="FixedStep"/> (where scripts get their <c>FixedUpdate</c>), then simulates, so a slow frame runs the
/// step more than once and a fast one not at all. Bodies' transforms are copied back once the steps are done.
/// </para>
/// <para>
/// The world a frame runs against is <see cref="Active"/>: one per running scene, set when the scene starts, and
/// the thing <see cref="Physics"/> and every <see cref="Collider"/> reach for.
/// </para>
/// </remarks>
public partial class PhysicsSystem : IDisposable
{
    /// <summary>The default pull of gravity, in metres per second squared, straight down.</summary>
    public static readonly Vector3 DefaultGravity = new(0.0f, -9.81f, 0.0f);

    /// <summary>
    /// The world scripts query and register with — the last one started. Null while nothing is running, which is
    /// why every query answers "nothing" rather than throwing.
    /// </summary>
    public static PhysicsSystem? Active { get; internal set; }

    /// <summary>The live simulation, for code that needs to reach past this wrapper.</summary>
    public Simulation Simulation { get; private set; }

    /// <summary>How long one step is, in seconds. Raise it for a coarser, cheaper world; lower it for a finer one.</summary>
    public float FixedTimeStep
    {
        get => _fixedTimeStep;
        set => _fixedTimeStep = Math.Clamp(value, 1.0e-4f, 1.0f);
    }

    /// <summary>Gravity, in metres per second squared: the acceleration every dynamic body falls at.</summary>
    public Vector3 Gravity
    {
        get => Settings.Gravity;
        set => Settings.Gravity = value;
    }

    /// <summary>
    /// Raised before every fixed step is simulated. The scene ticks <c>FixedUpdate</c> here, and coroutines waiting
    /// on <see cref="WaitForFixedUpdate"/> carry on here.
    /// </summary>
    public event Action<float>? FixedStep;

    /// <summary>
    /// Raised after every fixed step is simulated, once the solver's accumulated impulses are available. Joints read
    /// their force/torque here and break if a threshold was exceeded — see <c>docs/joints.md</c> §4.
    /// </summary>
    public event Action<float>? AfterFixedStep;

    /// <summary>Every collider the world knows about, fixed or held by a body.</summary>
    public IReadOnlyList<Collider> Colliders => _registry.Colliders;


    internal SimulationState Settings { get; }

    /// <summary>The pool shapes and buffers come from, for a body that has to give one back.</summary>
    internal BufferPool BufferPool => _bufferPool;

    private readonly BufferPool _bufferPool;
    private readonly ThreadDispatcher _threadDispatcher;
    private readonly PhysicsColliderRegistry _registry;
    private readonly PhysicsContactPolicy _contactPolicy;
    private readonly PhysicsContactStore _contacts;
    private readonly PhysicsEventDispatcher _dispatcher;

    private float _fixedTimeStep = 1.0f / 60.0f;
    private float _accumulator;

    private const float MaxDeltaTime = 0.25f;

    public PhysicsSystem()
    {
        _bufferPool = new BufferPool();

        int threadCount = Math.Max(1, Environment.ProcessorCount - 1);
        _threadDispatcher = new ThreadDispatcher(threadCount);

        Settings = new SimulationState(Physics.Gravity);

        Simulation = Simulation.Create(
            _bufferPool,
            new NarrowPhaseCallbacks(this),
            new PoseIntegratorCallbacks(Settings),
            new(8, 1));

        _registry = new PhysicsColliderRegistry(Simulation, _bufferPool);
        _contactPolicy = new PhysicsContactPolicy(_registry);
        _contacts = new PhysicsContactStore();
        _dispatcher = new PhysicsEventDispatcher(_registry, _contacts);
    }

    /// <summary>Makes this the world scripts reach for. The scene does this when it starts.</summary>
    public void MakeActive() => Active = this;

    /// <summary>Steps the world by the time that has passed, and reports what touched what.</summary>
    /// <param name="deltaTime">Seconds since the previous frame.</param>
    public void Update(float deltaTime)
    {
        PhysicsStaticPoseSync.RefreshStaticPoses(Simulation, _registry);

        float effectiveDeltaTime = Math.Min(MathF.Max(deltaTime, 0.0f), MaxDeltaTime);
        _accumulator += effectiveDeltaTime;

        float step = FixedTimeStep;
        int steps = 0;

        while (_accumulator >= step)
        {
            global::Overcore.InputSystem.InputSystem.Default.BeginFixedUpdate();
            try
            {
                FixedStep?.Invoke(step);
                Simulation.Timestep(step, _threadDispatcher);
                AfterFixedStep?.Invoke(step);
                Time.AdvanceFixed(step);
            }
            finally { global::Overcore.InputSystem.InputSystem.Default.EndFixedUpdate(); }

            _accumulator -= step;
            steps++;
        }

        if (steps == 0)
        {
            return;
        }

        PhysicsStaticPoseSync.SyncTransforms(Simulation, _registry);
        _dispatcher.DispatchCollisions();
        _dispatcher.DispatchTriggers();
        _contacts.Clear();
    }

    /// <summary>
    /// Adds a collider to the world. One without a <see cref="RigidBody"/> becomes a fixed shape here; one with a
    /// body is given its shape by that body, unless it is a trigger, which is a volume and never a surface.
    /// </summary>
    /// <param name="collider">The collider to add.</param>
    public void RegisterCollider(Collider collider) => _registry.Register(collider);

    /// <summary>Takes a collider, and any fixed shape made for it, out of the world.</summary>
    /// <param name="collider">The collider to remove.</param>
    public void UnregisterCollider(Collider collider) => _registry.Unregister(collider);

    /// <summary>
    /// Rebuilds a collider's shape after a setting moved: a different size, a different centre, or a switch to or
    /// from being a trigger. A body on the same object is rebuilt with it.
    /// </summary>
    /// <param name="collider">The collider whose shape moved.</param>
    public void RefreshCollider(Collider collider) => _registry.Refresh(collider);

    /// <summary>Remembers a rigid body's collidable so contacts and queries can find the object behind it.</summary>
    /// <param name="bodyComponent">The body that was just added to the simulation.</param>
    public void RegisterBody(RigidBody bodyComponent) => _registry.RegisterBody(bodyComponent);

    /// <summary>Forgets a rigid body's collidable, because the body is leaving the simulation.</summary>
    /// <param name="bodyComponent">The body that is going away.</param>
    public void UnregisterBody(RigidBody bodyComponent) => _registry.UnregisterBody(bodyComponent);

    /// <summary>The collider behind a collidable, or null when the collidable is a body without one.</summary>
    /// <param name="reference">The collidable to look up.</param>
    internal Collider? FindCollider(CollidableReference reference) => _registry.FindCollider(reference);

    /// <summary>The rigid body behind a collidable, or null when the collidable is a fixed shape.</summary>
    internal RigidBody? FindRigidBody(CollidableReference reference) => _registry.FindRigidBody(reference);

    /// <summary>True when contacts between two collidables are solved, which triggers and ignored layers never are.</summary>
    /// <param name="a">One collidable.</param>
    /// <param name="b">The other collidable.</param>
    internal bool ContactsAllowed(CollidableReference a, CollidableReference b) =>
        _contactPolicy.ContactsAllowed(a, b);

    /// <summary>Tells the world to ignore contacts between two colliders, for a joint with collision disabled.</summary>
    internal void BlockCollisionPair(Collider a, Collider b) => _contactPolicy.Block(a, b);

    /// <summary>Lifts a joint's collision suppression, when it detaches, breaks or is disabled.</summary>
    internal void UnblockCollisionPair(Collider a, Collider b) => _contactPolicy.Unblock(a, b);

    /// <summary>The friction and bounce of a pair of collidables, which the solver uses for that contact only.</summary>
    /// <param name="a">One collidable.</param>
    /// <param name="b">The other collidable.</param>
    internal PairMaterialProperties MaterialFor(CollidableReference a, CollidableReference b) =>
        _contactPolicy.MaterialFor(a, b);

    /// <summary>Records a manifold's contacts, so the objects behind them can be told after the step.</summary>
    /// <param name="workerIndex">The worker that found them, which decides which buffer they go in.</param>
    /// <param name="pair">The collidables that met.</param>
    /// <param name="manifold">Their contacts.</param>
    internal void RecordContact<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold)
        where TManifold : unmanaged, IContactManifold<TManifold> =>
        _contacts.Record(workerIndex, pair, ref manifold);

    public void Dispose()
    {
        FixedStep = null;
        AfterFixedStep = null;
        _contactPolicy.Clear();

        // Components outlive the world in editor play/stop, so the registry releases them before the world goes.
        _registry.Clear();

        Simulation.Dispose();
        _threadDispatcher.Dispose();
        _bufferPool.Clear();

        if (ReferenceEquals(Active, this))
        {
            Active = null;
        }
    }
}
