using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuUtilities;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// The degrees of freedom a constraint solves, in the order Bepu stores its accumulated impulses. The joint layer
/// reads them back to split a break check into linear force and angular torque — see <c>docs/joints.md</c> §4.
/// </summary>
public enum ImpulseShape
{
    /// <summary>Weld: three orientation (angular) impulses, then three offset (linear) impulses.</summary>
    Weld,

    /// <summary>Hinge: three ball-socket (linear) impulses, then two hinge (angular) impulses.</summary>
    Hinge,

    /// <summary>BallSocket: three linear impulses.</summary>
    BallSocket,

    /// <summary>TwistLimit / TwistServo / TwistMotor: one angular impulse.</summary>
    Twist,

    /// <summary>SwingLimit: one angular impulse.</summary>
    Swing,

    /// <summary>DistanceServo / DistanceLimit / LinearAxisLimit / LinearAxisServo / LinearAxisMotor: one linear impulse.</summary>
    Distance,

    /// <summary>AngularServo: three orientation (angular) impulses.</summary>
    AngularServo
}

/// <summary>
/// What ties a rigid body to another body or to the world, Unity's <c>Joint</c> base: the anchor, the connected
/// body, collision filtering and break forces, on top of the BepuPhysics v2 constraint solver.
/// </summary>
/// <remarks>
/// <para>
/// A joint is a <see cref="Script"/> on an object that also carries a <see cref="RigidBody"/>. It attaches lazily on
/// its first <see cref="FixedUpdate"/>, by which time every body has started, and reads the solver's accumulated
/// impulses after each step to report <see cref="CurrentForce"/>/<see cref="CurrentTorque"/> and to break. The
/// attachment geometry is computed once and reused when only dynamics (a motor target, a spring target) change, so a
/// hinge's zero-angle reference survives a motor edit — see <c>docs/joints.md</c> §1.3.
/// </para>
/// <para>
/// A <c>null</c> or static connected body has no dynamic handle, so the joint constrains against an invisible
/// kinematic proxy body at the connected anchor (§1.2). The shared fields are Unity's <c>Joint</c> base; the
/// per-type constraints are built by the subclasses.
/// </para>
/// </remarks>
public abstract class Joint : Script
{
    /// <summary>The body to constrain to. Null anchors to the world; a static body is a world anchor that follows it.</summary>
    public RigidBody? ConnectedBody
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }

            field = value;
            _connectedAnchorConfigured = false;
        }
    }

    /// <summary>The attachment point in this object's local space, Unity's <c>Joint.anchor</c>.</summary>
    public Vector3 Anchor { get; set; } = Vector3.Zero;

    /// <summary>
    /// When true, the connected anchor is computed from the current relative pose on first attach and the flag is
    /// then cleared — Unity's <c>autoConfigureConnectedAnchor</c>.
    /// </summary>
    public bool AutoConfigureConnectedAnchor { get; set; } = true;

    /// <summary>
    /// The attachment point in the connected body's local space, or in world space when <see cref="ConnectedBody"/>
    /// is null — Unity's <c>connectedAnchor</c>.
    /// </summary>
    public Vector3 ConnectedAnchor { get; set; } = Vector3.Zero;

    /// <summary>
    /// When false (the default, as in Unity), contacts between the two connected colliders are suppressed.
    /// </summary>
    public bool EnableCollision
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            RefreshCollisionFilter();
        }
    }

    /// <summary>The linear force, in newtons, above which the joint breaks. Positive infinity never breaks.</summary>
    public float BreakForce { get; set; } = float.PositiveInfinity;

    /// <summary>The angular force, in newton-metres, above which the joint breaks. Positive infinity never breaks.</summary>
    public float BreakTorque { get; set; } = float.PositiveInfinity;

    /// <summary>
    /// Unity's <c>massScale</c>. Accepted and serialized, but not yet applied to the solver — see
    /// <c>docs/joints.md</c> §7.
    /// </summary>
    public float MassScale { get; set; } = 1.0f;

    /// <summary>Unity's <c>connectedMassScale</c>. Accepted and serialized, not yet applied (§7).</summary>
    public float ConnectedMassScale { get; set; } = 1.0f;

    /// <summary>The linear force the solver applied last step, in newtons. Script-readable.</summary>
    [HideInInspector]
    public float CurrentForce { get; private set; }

    /// <summary>The angular force the solver applied last step, in newton-metres. Script-readable.</summary>
    [HideInInspector]
    public float CurrentTorque { get; private set; }

    /// <summary>True once the joint has broken. A broken joint stays inert until recreated.</summary>
    [HideInInspector]
    public bool IsBroken { get; private set; }

    /// <summary>True while the joint's constraints are in the simulation.</summary>
    [HideInInspector]
    public bool IsAttached => _attached;

    private readonly List<(ConstraintHandle Handle, ImpulseShape Shape)> _constraints = [];

    private PhysicsSystem? _physics;
    private RigidBody? _ownBody;
    private BodyHandle _handleA;
    private BodyHandle _handleB;
    private BodyHandle? _proxyHandle;
    private bool _attached;
    private int _geometryHash;
    private int _dynamicsHash;
    private bool _connectedAnchorConfigured;
    private bool _warnedNoBody;
    private bool _warnedStaticBody;
    private bool _warnedConnectedBody;
    private bool _filterRegistered;
    private Collider? _filterA;
    private Collider? _filterB;

    /// <summary>The stiff, critically damped spring the rigid constraint parts use — see <c>docs/joints.md</c> §6.</summary>
    protected static SpringSettings RigidSpring => new(30.0f, 1.0f);

    /// <summary>
    /// The two solver bodies the joint is attached to, for a readout that needs the current pose or velocity (a
    /// hinge's angle). False while the joint is not attached.
    /// </summary>
    protected bool TryGetAttachedBodies(out BodyReference a, out BodyReference b)
    {
        a = default;
        b = default;
        if (!_attached || _physics is null)
        {
            return false;
        }

        a = _physics.Simulation.Bodies.GetBodyReference(_handleA);
        b = _physics.Simulation.Bodies.GetBodyReference(_handleB);
        return a.Exists && b.Exists;
    }

    /// <summary>
    /// The attachment geometry, computed once at attach and reused when only dynamics change. Positions and
    /// orientations are the solver bodies' poses; the local offsets are the anchors in each body's frame.
    /// </summary>
    protected readonly struct Frame
    {
        public BodyHandle HandleA { get; init; }
        public BodyHandle HandleB { get; init; }
        public Vector3 PositionA { get; init; }
        public Vector3 PositionB { get; init; }
        public Quaternion RotationA { get; init; }
        public Quaternion RotationB { get; init; }
        public Vector3 LocalOffsetA { get; init; }
        public Vector3 LocalOffsetB { get; init; }
        public Vector3 WorldAnchorA { get; init; }
        public Vector3 WorldAnchorB { get; init; }
        public float InverseMassA { get; init; }
        public float InverseMassB { get; init; }
        public Symmetric3x3 InverseInertiaA { get; init; }
        public Symmetric3x3 InverseInertiaB { get; init; }
    }

    /// <summary>Computes the type's attachment geometry (axes, bases, rest length) from a fresh frame.</summary>
    protected abstract void ComputeGeometry(in Frame frame);

    /// <summary>Builds the type's constraints from the stored geometry and the current dynamics properties.</summary>
    protected abstract void BuildConstraints(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink);

    /// <summary>A hash of the type's geometry-affecting properties (its axis), combined with the base's.</summary>
    protected abstract int GeometryHash();

    /// <summary>A hash of the type's dynamics properties (motor, spring, limits, toggles).</summary>
    protected abstract int DynamicsHash();

    /// <summary>
    /// Attaches, rebuilds or refreshes the joint before the step is simulated. Runs every fixed step while active.
    /// </summary>
    public override void FixedUpdate()
    {
        if (IsBroken || !IsActive || IsSuspended)
        {
            return;
        }

        _physics = PhysicsSystem.Active;
        if (_physics is null || GameObject is null)
        {
            return;
        }

        _ownBody = GameObject.GetComponent<RigidBody>();
        if (_ownBody is null)
        {
            if (!_warnedNoBody)
            {
                _warnedNoBody = true;
                Logger.Warning($"[Joint] '{GameObject.Name}' has a {GetType().Name} but no RigidBody; it does nothing.");
            }

            Detach();
            return;
        }

        if (_ownBody.IsStatic || _ownBody.BepuBodyHandle is not { } ownHandle)
        {
            if (!_warnedStaticBody && _ownBody.IsStatic)
            {
                _warnedStaticBody = true;
                Logger.Warning($"[Joint] '{GameObject.Name}' has a static RigidBody; a joint on a static body does nothing.");
            }

            Detach();
            return;
        }

        // Auto-configure the connected anchor once, before the geometry hash is taken, so the configured value is
        // what the hash records — otherwise the flag flipping to false would look like a change every step.
        ConfigureConnectedAnchorOnce();

        // Resolve the connected side: a real body handle, or a kinematic proxy for a world/static anchor.
        if (!TryResolveConnected(out BodyHandle connectedHandle, out RigidPose proxyPose, out bool needsProxy))
        {
            Detach();
            return;
        }

        if (needsProxy)
        {
            // EnsureProxy also re-poses an existing proxy, so a static anchor's proxy follows its body every step.
            EnsureProxy(proxyPose);
            connectedHandle = _proxyHandle!.Value;
        }
        else if (_proxyHandle is { } staleProxy)
        {
            RemoveProxy(staleProxy);
        }

        int geometryHash = ComputeGeometryHash(ownHandle, connectedHandle);
        if (!_attached || geometryHash != _geometryHash || ConstraintsWereRemoved())
        {
            RemoveConstraints();
            Frame frame = BuildFrame(ownHandle, connectedHandle);
            ComputeGeometry(frame);
            BuildConstraints(_physics.Simulation, ownHandle, connectedHandle, _constraints);
            _handleA = ownHandle;
            _handleB = connectedHandle;
            _geometryHash = geometryHash;
            _dynamicsHash = DynamicsHash();

            // Subscribe once: a geometry rebuild keeps the existing subscription, a first attach adds it.
            if (!_attached)
            {
                _physics.AfterFixedStep += OnAfterStep;
            }

            _attached = true;
            RefreshCollisionFilter();
            return;
        }

        // Geometry is stable: refresh dynamics only when they changed, reusing the stored geometry.
        int dynamicsHash = DynamicsHash();
        if (dynamicsHash != _dynamicsHash)
        {
            RemoveConstraints();
            BuildConstraints(_physics.Simulation, _handleA, _handleB, _constraints);
            _dynamicsHash = dynamicsHash;
        }
    }

    /// <summary>
    /// Computes the connected anchor from the current relative pose the first time the joint is configured, then
    /// clears <see cref="AutoConfigureConnectedAnchor"/> — Unity's behaviour, so the anchor is captured once rather
    /// than chasing the bodies every step.
    /// </summary>
    private void ConfigureConnectedAnchorOnce()
    {
        if (!AutoConfigureConnectedAnchor || _connectedAnchorConfigured || GameObject is null)
        {
            return;
        }

        Vector3 worldAnchorA = GameObject.Transform.TransformPoint(Anchor);
        ConnectedAnchor = ConnectedBody is { } connected
            ? connected.Transform.InverseTransformPoint(worldAnchorA)
            : worldAnchorA;
        AutoConfigureConnectedAnchor = false;
        _connectedAnchorConfigured = true;
    }

    /// <summary>Detaches when the component is switched off, so a disabled joint constrains nothing.</summary>
    public override void OnDisable()
    {
        Detach();
        base.OnDisable();
    }

    /// <summary>Detaches and forgets runtime state when the component goes away.</summary>
    public override void OnDestroy()
    {
        Detach();
        base.OnDestroy();
    }

    /// <summary>Forgets the handles and subscriptions a clone would otherwise share with the original.</summary>
    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _constraints.Clear();
        _physics = null;
        _ownBody = null;
        _proxyHandle = null;
        _attached = false;
        _connectedAnchorConfigured = false;
        _warnedNoBody = false;
        _warnedStaticBody = false;
        _warnedConnectedBody = false;
        _filterRegistered = false;
        _filterA = null;
        _filterB = null;
        CurrentForce = 0.0f;
        CurrentTorque = 0.0f;
        IsBroken = false;
    }

    /// <summary>
    /// Reads the solver's accumulated impulses after a step, reports the force/torque, and breaks the joint if a
    /// threshold was exceeded. Subscribed while attached.
    /// </summary>
    private void OnAfterStep(float step)
    {
        if (!_attached || _physics is null || step <= 0.0f)
        {
            return;
        }

        float linearSquared = 0.0f;
        float angularSquared = 0.0f;
        ImpulseCollector collector = new();

        foreach ((ConstraintHandle handle, ImpulseShape shape) in _constraints)
        {
            if (!_physics.Simulation.Solver.ConstraintExists(handle))
            {
                continue;
            }

            collector.Count = 0;
            _physics.Simulation.Solver.EnumerateAccumulatedImpulses(handle, ref collector);
            AccumulateImpulses(shape, in collector, ref linearSquared, ref angularSquared);
        }

        float inverseStep = 1.0f / step;
        CurrentForce = MathF.Sqrt(linearSquared) * inverseStep;
        CurrentTorque = MathF.Sqrt(angularSquared) * inverseStep;

        if (CurrentForce > BreakForce || CurrentTorque > BreakTorque)
        {
            float magnitude = MathF.Max(CurrentForce, CurrentTorque);
            Break();
            DispatchJointBreak(magnitude);
        }
    }

    /// <summary>Removes the constraints, marks the joint broken, and leaves it inert.</summary>
    private void Break()
    {
        IsBroken = true;
        Detach();
    }

    /// <summary>Fires <see cref="Script.OnJointBreak(float)"/> on every active script on this object, once.</summary>
    private void DispatchJointBreak(float breakForce)
    {
        if (GameObject is null)
        {
            return;
        }

        foreach (Script script in GameObject.GetComponents<Script>())
        {
            if (!script.IsActive || script.IsSuspended)
            {
                continue;
            }

            try
            {
                script.OnJointBreak(breakForce);
            }
            catch (Exception exception)
            {
                Logger.Error($"[Joint] {script.GetType().Name}.OnJointBreak threw on '{GameObject.Name}': {exception.Message}");
            }
        }
    }

    private bool TryResolveConnected(out BodyHandle handle, out RigidPose proxyPose, out bool needsProxy)
    {
        handle = default;
        proxyPose = default;
        needsProxy = false;

        if (ConnectedBody is not { } connected)
        {
            // A world anchor: the connected anchor is a fixed world point.
            needsProxy = true;
            proxyPose = new RigidPose(ConnectedAnchor, Quaternion.Identity);
            return true;
        }

        if (connected.BepuBodyHandle is { } connectedHandle)
        {
            handle = connectedHandle;
            return true;
        }

        if (connected.IsStatic)
        {
            // A static body is a world anchor that follows the body's transform.
            needsProxy = true;
            proxyPose = new RigidPose(
                connected.Transform.WorldPosition,
                connected.Transform.WorldRotation);
            return true;
        }

        if (!_warnedConnectedBody)
        {
            _warnedConnectedBody = true;
            Logger.Warning($"[Joint] '{GameObject?.Name}' is connected to '{connected.GameObject?.Name}', which has no body yet.");
        }

        return false;
    }

    private void EnsureProxy(RigidPose pose)
    {
        if (_physics is null)
        {
            return;
        }

        if (_proxyHandle is { } existing)
        {
            BodyReference body = _physics.Simulation.Bodies.GetBodyReference(existing);
            if (body.Exists)
            {
                body.Pose = pose;
                return;
            }

            _proxyHandle = null;
        }

        // A kinematic body with no shape: infinite mass, no collisions, just an anchor to constrain against.
        BodyDescription description = BodyDescription.CreateKinematic(
            pose,
            new CollidableDescription(default, 0.1f),
            new BodyActivityDescription(0.01f));
        _proxyHandle = _physics.Simulation.Bodies.Add(description);
    }

    private void RemoveProxy(BodyHandle proxy)
    {
        if (_physics is not null && _physics.Simulation.Bodies.BodyExists(proxy))
        {
            _physics.Simulation.Bodies.Remove(proxy);
        }

        _proxyHandle = null;
    }

    private Frame BuildFrame(BodyHandle a, BodyHandle b)
    {
        Simulation simulation = _physics!.Simulation;
        BodyReference bodyA = simulation.Bodies.GetBodyReference(a);
        BodyReference bodyB = simulation.Bodies.GetBodyReference(b);

        Vector3 anchorA = GameObject!.Transform.TransformPoint(Anchor);
        Vector3 anchorB = ConnectedBody is { } connectedBody
            ? connectedBody.Transform.TransformPoint(ConnectedAnchor)
            : ConnectedAnchor;

        Quaternion inverseA = Quaternion.Conjugate(bodyA.Pose.Orientation);
        Quaternion inverseB = Quaternion.Conjugate(bodyB.Pose.Orientation);

        return new Frame
        {
            HandleA = a,
            HandleB = b,
            PositionA = bodyA.Pose.Position,
            PositionB = bodyB.Pose.Position,
            RotationA = bodyA.Pose.Orientation,
            RotationB = bodyB.Pose.Orientation,
            LocalOffsetA = Vector3.Transform(anchorA - bodyA.Pose.Position, inverseA),
            LocalOffsetB = Vector3.Transform(anchorB - bodyB.Pose.Position, inverseB),
            WorldAnchorA = anchorA,
            WorldAnchorB = anchorB,
            InverseMassA = bodyA.LocalInertia.InverseMass,
            InverseMassB = bodyB.LocalInertia.InverseMass,
            InverseInertiaA = bodyA.LocalInertia.InverseInertiaTensor,
            InverseInertiaB = bodyB.LocalInertia.InverseInertiaTensor
        };
    }

    private int ComputeGeometryHash(BodyHandle a, BodyHandle b)
    {
        HashCode hash = new();
        hash.Add(Anchor);
        hash.Add(ConnectedAnchor);
        hash.Add(AutoConfigureConnectedAnchor);
        hash.Add(ConnectedBody is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(ConnectedBody));
        hash.Add(a.Value);
        hash.Add(b.Value);
        hash.Add(GeometryHash());
        return hash.ToHashCode();
    }

    /// <summary>
    /// True when the solver has dropped one of the joint's constraints. Bepu removes a body's constraints when the
    /// body is removed, and a rebuilt body can reuse the same handle value — so the geometry hash alone would not
    /// notice. Detecting the missing constraint lets the joint re-attach instead of staying silently broken.
    /// </summary>
    private bool ConstraintsWereRemoved()
    {
        if (_physics is null)
        {
            return false;
        }

        foreach ((ConstraintHandle handle, _) in _constraints)
        {
            if (!_physics.Simulation.Solver.ConstraintExists(handle))
            {
                return true;
            }
        }

        return false;
    }

    private void RemoveConstraints()
    {
        if (_physics is not null)
        {
            foreach ((ConstraintHandle handle, _) in _constraints)
            {
                if (_physics.Simulation.Solver.ConstraintExists(handle))
                {
                    _physics.Simulation.Solver.Remove(handle);
                }
            }
        }

        _constraints.Clear();
    }

    private void Detach()
    {
        if (_physics is not null)
        {
            _physics.AfterFixedStep -= OnAfterStep;
        }

        RemoveConstraints();

        if (_proxyHandle is { } proxy)
        {
            RemoveProxy(proxy);
        }

        UnregisterCollisionFilter();
        _attached = false;
        CurrentForce = 0.0f;
        CurrentTorque = 0.0f;
    }

    private void RefreshCollisionFilter()
    {
        UnregisterCollisionFilter();

        if (EnableCollision || !_attached || _physics is null || GameObject is null || ConnectedBody is null)
        {
            return;
        }

        Collider? a = GameObject.GetComponent<Collider>();
        Collider? b = ConnectedBody.GameObject?.GetComponent<Collider>();
        if (a is null || b is null || ReferenceEquals(a, b))
        {
            return;
        }

        _physics.BlockCollisionPair(a, b);
        _filterA = a;
        _filterB = b;
        _filterRegistered = true;
    }

    private void UnregisterCollisionFilter()
    {
        if (_filterRegistered && _physics is not null && _filterA is not null && _filterB is not null)
        {
            _physics.UnblockCollisionPair(_filterA, _filterB);
        }

        _filterRegistered = false;
        _filterA = null;
        _filterB = null;
    }

    /// <summary>Splits a constraint's accumulated impulses into linear and angular squared magnitudes by layout.</summary>
    private static void AccumulateImpulses(ImpulseShape shape, in ImpulseCollector c, ref float linear, ref float angular)
    {
        switch (shape)
        {
            case ImpulseShape.Weld:
                // Orientation (angular) first, then offset (linear).
                angular += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                linear += c.V3 * c.V3 + c.V4 * c.V4 + c.V5 * c.V5;
                break;

            case ImpulseShape.Hinge:
                // Ball socket (linear) first, then hinge (angular).
                linear += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                angular += c.V3 * c.V3 + c.V4 * c.V4;
                break;

            case ImpulseShape.BallSocket:
                linear += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                break;

            case ImpulseShape.Twist:
            case ImpulseShape.Swing:
                angular += c.V0 * c.V0;
                break;

            case ImpulseShape.Distance:
                linear += c.V0 * c.V0;
                break;

            case ImpulseShape.AngularServo:
                angular += c.V0 * c.V0 + c.V1 * c.V1 + c.V2 * c.V2;
                break;
        }
    }

    /// <summary>
    /// Converts a world direction into a body-local direction, and a world point into a body-local offset. The
    /// body frame, not the transform origin, is what the solver constrains — see <c>docs/joints.md</c> §1.1.
    /// </summary>
    protected static Vector3 ToLocalDirection(Vector3 world, Quaternion bodyRotation) =>
        Vector3.Transform(world, Quaternion.Conjugate(bodyRotation));

    /// <summary>A unit axis, falling back when the author left it zero so the solver never sees a NaN direction.</summary>
    protected static Vector3 SafeAxis(Vector3 axis, Vector3 fallback) =>
        axis.LengthSquared() > 1.0e-8f ? Vector3.Normalize(axis) : fallback;

    /// <summary>
    /// A rotation whose Z axis is <paramref name="z"/> — Bepu's twist basis convention (X = 0°, Y = 90°, Z = twist).
    /// Built from one shared world basis on both sides so the measured twist is zero at rest.
    /// </summary>
    protected static Quaternion BasisFromZ(Vector3 z)
    {
        z = Vector3.Normalize(z);
        float dot = Vector3.Dot(Vector3.UnitZ, z);
        if (dot > 0.999999f)
        {
            return Quaternion.Identity;
        }

        if (dot < -0.999999f)
        {
            return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        }

        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, z));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(Math.Clamp(dot, -1.0f, 1.0f)));
    }

    /// <summary>
    /// The signed twist angle between two bodies' bases, replicating Bepu's <c>TwistServo</c> measurement so a
    /// hinge's <c>Angle</c> readout matches what the solver enforces. Right-hand positive around the twist axis.
    /// </summary>
    protected static float TwistAngle(Quaternion rotationA, Quaternion rotationB, Quaternion basisA, Quaternion basisB)
    {
        Quaternion worldA = rotationA * basisA;
        Quaternion worldB = rotationB * basisB;

        Vector3 ax = Vector3.Transform(Vector3.UnitX, worldA);
        Vector3 ay = Vector3.Transform(Vector3.UnitY, worldA);
        Vector3 az = Vector3.Transform(Vector3.UnitZ, worldA);
        Vector3 bx = Vector3.Transform(Vector3.UnitX, worldB);
        Vector3 bz = Vector3.Transform(Vector3.UnitZ, worldB);

        Quaternion align = RotationBetween(bz, az);
        Vector3 alignedBx = Vector3.Transform(bx, align);

        float x = Vector3.Dot(alignedBx, ax);
        float y = Vector3.Dot(alignedBx, ay);
        float absolute = MathF.Acos(Math.Clamp(x, -1.0f, 1.0f));
        return y < 0.0f ? -absolute : absolute;
    }

    /// <summary>The shortest-arc rotation taking one unit vector to another, Bepu's aligning rotation.</summary>
    private static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        float dot = Vector3.Dot(from, to);
        if (dot > 0.999999f)
        {
            return Quaternion.Identity;
        }

        if (dot < -0.999999f)
        {
            Vector3 perpendicular = Vector3.Cross(from, Vector3.UnitX);
            if (perpendicular.LengthSquared() < 1.0e-6f)
            {
                perpendicular = Vector3.Cross(from, Vector3.UnitY);
            }

            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(perpendicular), MathF.PI);
        }

        Vector3 axis = Vector3.Normalize(Vector3.Cross(from, to));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(Math.Clamp(dot, -1.0f, 1.0f)));
    }

    /// <summary>
    /// Collects a constraint's accumulated impulses, one float per degree of freedom, without allocating. The
    /// widest constraint (Weld) has six.
    /// </summary>
    private struct ImpulseCollector : IForEach<float>
    {
        public float V0;
        public float V1;
        public float V2;
        public float V3;
        public float V4;
        public float V5;
        public int Count;

        public void LoopBody(float item)
        {
            switch (Count)
            {
                case 0: V0 = item; break;
                case 1: V1 = item; break;
                case 2: V2 = item; break;
                case 3: V3 = item; break;
                case 4: V4 = item; break;
                case 5: V5 = item; break;
            }

            Count++;
        }
    }
}
