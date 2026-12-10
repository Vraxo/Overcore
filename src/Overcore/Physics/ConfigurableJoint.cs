using BepuPhysics;
using BepuPhysics.Constraints;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Unity's <c>ConfigurableJoint</c>: per-axis linear and angular motion (free / limited / locked), linear drives,
/// a twist limit, a swing cone and an orientation (slerp) drive, composed from Bepu's axis constraints.
/// </summary>
/// <remarks>
/// <para>
/// The joint frame is the object's own local frame: X is the primary (twist) axis, Y and Z the swing axes. Each
/// linear axis becomes a <c>LinearAxisLimit</c> (locked or limited) plus a <c>LinearAxisServo</c> position drive or a
/// <c>LinearAxisMotor</c> velocity drive; angular X becomes a <c>TwistLimit</c>; angular Y/Z collapse to one
/// symmetric <c>SwingLimit</c> cone; and the slerp drive becomes an <c>AngularServo</c> toward
/// <see cref="TargetRotation"/>. See <c>docs/joints.md</c> §8.
/// </para>
/// <para>
/// Unity's nested <c>JointDrive</c> structs are flattened into serialized primitives (the generic serializer and
/// inspectors read primitives, enums and vectors); the Unity-shaped <see cref="XDrive"/>/<see cref="YDrive"/>/
/// <see cref="ZDrive"/>/<see cref="SlerpDrive"/> aggregates are script conveniences over the same fields. A drive's
/// maximum force of 0 means unlimited. <see cref="TargetRotation"/> is Euler degrees for clean serialization;
/// <see cref="TargetRotationQuaternion"/> is the quaternion convenience.
/// </para>
/// </remarks>
public sealed class ConfigurableJoint : Joint
{
    private const float Deg2Rad = MathF.PI / 180.0f;

    /// <summary>Motion along the local X axis — Unity's <c>xMotion</c>.</summary>
    public ConfigurableJointMotion XMotion { get; set; } = ConfigurableJointMotion.Locked;

    /// <summary>Motion along the local Y axis — Unity's <c>yMotion</c>.</summary>
    public ConfigurableJointMotion YMotion { get; set; } = ConfigurableJointMotion.Locked;

    /// <summary>Motion along the local Z axis — Unity's <c>zMotion</c>.</summary>
    public ConfigurableJointMotion ZMotion { get; set; } = ConfigurableJointMotion.Locked;

    /// <summary>Twist motion about the local X axis — Unity's <c>angularXMotion</c>.</summary>
    public ConfigurableJointMotion AngularXMotion { get; set; } = ConfigurableJointMotion.Locked;

    /// <summary>Swing motion about the local Y axis — Unity's <c>angularYMotion</c>.</summary>
    public ConfigurableJointMotion AngularYMotion { get; set; } = ConfigurableJointMotion.Locked;

    /// <summary>Swing motion about the local Z axis — Unity's <c>angularZMotion</c>.</summary>
    public ConfigurableJointMotion AngularZMotion { get; set; } = ConfigurableJointMotion.Locked;

    /// <summary>The symmetric linear limit distance, in metres — Unity's <c>linearLimit.limit</c>.</summary>
    public float LinearLimitDistance { get; set; }

    /// <summary>The lower twist bound, in degrees — Unity's <c>lowAngularXLimit.limit</c>.</summary>
    public float LowAngularXLimit { get; set; } = -30.0f;

    /// <summary>The upper twist bound, in degrees — Unity's <c>highAngularXLimit.limit</c>.</summary>
    public float HighAngularXLimit { get; set; } = 30.0f;

    /// <summary>The swing bound about Y, in degrees — Unity's <c>angularYLimit.limit</c>.</summary>
    public float AngularYLimit { get; set; } = 30.0f;

    /// <summary>The swing bound about Z, in degrees — Unity's <c>angularZLimit.limit</c>.</summary>
    public float AngularZLimit { get; set; } = 30.0f;

    /// <summary>The linear drive target, in the joint's local space — Unity's <c>targetPosition</c>.</summary>
    public Vector3 TargetPosition { get; set; } = Vector3.Zero;

    /// <summary>The linear velocity target, in the joint's local space — Unity's <c>targetVelocity</c>.</summary>
    public Vector3 TargetVelocity { get; set; } = Vector3.Zero;

    /// <summary>The orientation drive target as Euler degrees (YXZ) — Unity's <c>targetRotation</c>.</summary>
    public Vector3 TargetRotation { get; set; } = Vector3.Zero;

    /// <summary>The X drive stiffness (N/m); 0 leaves the axis undriven.</summary>
    public float XDriveSpring { get; set; }

    /// <summary>The X drive damping (N·s/m).</summary>
    public float XDriveDamper { get; set; }

    /// <summary>The X drive's maximum force (N); 0 means unlimited.</summary>
    public float XDriveMaximumForce { get; set; }

    /// <summary>The Y drive stiffness (N/m); 0 leaves the axis undriven.</summary>
    public float YDriveSpring { get; set; }

    /// <summary>The Y drive damping (N·s/m).</summary>
    public float YDriveDamper { get; set; }

    /// <summary>The Y drive's maximum force (N); 0 means unlimited.</summary>
    public float YDriveMaximumForce { get; set; }

    /// <summary>The Z drive stiffness (N/m); 0 leaves the axis undriven.</summary>
    public float ZDriveSpring { get; set; }

    /// <summary>The Z drive damping (N·s/m).</summary>
    public float ZDriveDamper { get; set; }

    /// <summary>The Z drive's maximum force (N); 0 means unlimited.</summary>
    public float ZDriveMaximumForce { get; set; }

    /// <summary>The orientation drive stiffness (N·m/rad); 0 leaves the orientation undriven.</summary>
    public float SlerpDriveSpring { get; set; }

    /// <summary>The orientation drive damping (N·m·s/rad).</summary>
    public float SlerpDriveDamper { get; set; }

    /// <summary>The orientation drive's maximum torque (N·m); 0 means unlimited.</summary>
    public float SlerpDriveMaximumForce { get; set; }

    /// <summary>Unity's <c>xDrive</c>, over the flat X drive fields.</summary>
    [HideInInspector]
    public JointDrive XDrive
    {
        get => new() { PositionSpring = XDriveSpring, PositionDamper = XDriveDamper, MaximumForce = XDriveMaximumForce };
        set { XDriveSpring = value.PositionSpring; XDriveDamper = value.PositionDamper; XDriveMaximumForce = value.MaximumForce; }
    }

    /// <summary>Unity's <c>yDrive</c>, over the flat Y drive fields.</summary>
    [HideInInspector]
    public JointDrive YDrive
    {
        get => new() { PositionSpring = YDriveSpring, PositionDamper = YDriveDamper, MaximumForce = YDriveMaximumForce };
        set { YDriveSpring = value.PositionSpring; YDriveDamper = value.PositionDamper; YDriveMaximumForce = value.MaximumForce; }
    }

    /// <summary>Unity's <c>zDrive</c>, over the flat Z drive fields.</summary>
    [HideInInspector]
    public JointDrive ZDrive
    {
        get => new() { PositionSpring = ZDriveSpring, PositionDamper = ZDriveDamper, MaximumForce = ZDriveMaximumForce };
        set { ZDriveSpring = value.PositionSpring; ZDriveDamper = value.PositionDamper; ZDriveMaximumForce = value.MaximumForce; }
    }

    /// <summary>Unity's <c>slerpDrive</c>, over the flat orientation drive fields.</summary>
    [HideInInspector]
    public JointDrive SlerpDrive
    {
        get => new() { PositionSpring = SlerpDriveSpring, PositionDamper = SlerpDriveDamper, MaximumForce = SlerpDriveMaximumForce };
        set { SlerpDriveSpring = value.PositionSpring; SlerpDriveDamper = value.PositionDamper; SlerpDriveMaximumForce = value.MaximumForce; }
    }

    /// <summary>The orientation drive target as a quaternion, over the Euler <see cref="TargetRotation"/>.</summary>
    [HideInInspector]
    public Quaternion TargetRotationQuaternion
    {
        get => EulerToQuaternion(TargetRotation);
        set => TargetRotation = QuaternionToEuler(value);
    }

    private Vector3 _localOffsetA;
    private Vector3 _localOffsetB;
    private Vector3 _swingAxisA;
    private Vector3 _swingAxisB;
    private Quaternion _twistBasisA = Quaternion.Identity;
    private Quaternion _twistBasisB = Quaternion.Identity;
    private Quaternion _attachRelativeRotation = Quaternion.Identity;
    private float _reducedMass = 1.0f;
    private float _effectiveInertia = 1.0f;

    /// <inheritdoc/>
    protected override void ComputeGeometry(in Frame frame)
    {
        _localOffsetA = frame.LocalOffsetA;
        _localOffsetB = frame.LocalOffsetB;

        // The joint frame is the object's local frame, which is body A's frame: X is the primary/twist axis.
        Vector3 worldX = Vector3.Transform(Vector3.UnitX, frame.RotationA);
        Quaternion worldBasis = JointGeometry.BasisFromZ(worldX);
        _twistBasisA = Quaternion.Normalize(Quaternion.Conjugate(frame.RotationA) * worldBasis);
        _twistBasisB = Quaternion.Normalize(Quaternion.Conjugate(frame.RotationB) * worldBasis);
        _swingAxisA = JointGeometry.ToLocalDirection(worldX, frame.RotationA);
        _swingAxisB = JointGeometry.ToLocalDirection(worldX, frame.RotationB);
        _attachRelativeRotation = Quaternion.Conjugate(frame.RotationA) * frame.RotationB;

        float inverseMassTotal = frame.InverseMassA + frame.InverseMassB;
        _reducedMass = inverseMassTotal > 1.0e-8f ? 1.0f / inverseMassTotal : 1.0e8f;

        // An isotropic effective angular inertia for the orientation drive's spring conversion.
        float inverseInertiaTotal = AverageInverseInertia(frame.InverseInertiaA) + AverageInverseInertia(frame.InverseInertiaB);
        _effectiveInertia = inverseInertiaTotal > 1.0e-8f ? 1.0f / inverseInertiaTotal : 1.0e8f;
    }

    /// <inheritdoc/>
    protected override void BuildConstraints(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink)
    {
        AddLinearAxis(simulation, a, b, sink, Vector3.UnitX, XMotion, XDriveSpring, XDriveDamper, XDriveMaximumForce, TargetPosition.X, TargetVelocity.X);
        AddLinearAxis(simulation, a, b, sink, Vector3.UnitY, YMotion, YDriveSpring, YDriveDamper, YDriveMaximumForce, TargetPosition.Y, TargetVelocity.Y);
        AddLinearAxis(simulation, a, b, sink, Vector3.UnitZ, ZMotion, ZDriveSpring, ZDriveDamper, ZDriveMaximumForce, TargetPosition.Z, TargetVelocity.Z);

        if (AngularXMotion == ConfigurableJointMotion.Locked)
        {
            sink.Add((simulation.Solver.Add(a, b, new TwistLimit
            {
                LocalBasisA = _twistBasisA,
                LocalBasisB = _twistBasisB,
                MinimumAngle = 0.0f,
                MaximumAngle = 0.0f,
                SpringSettings = RigidSpring
            }), ImpulseShape.Twist));
        }
        else if (AngularXMotion == ConfigurableJointMotion.Limited)
        {
            sink.Add((simulation.Solver.Add(a, b, new TwistLimit
            {
                LocalBasisA = _twistBasisA,
                LocalBasisB = _twistBasisB,
                MinimumAngle = LowAngularXLimit * Deg2Rad,
                MaximumAngle = HighAngularXLimit * Deg2Rad,
                SpringSettings = RigidSpring
            }), ImpulseShape.Twist));
        }

        // Angular Y/Z collapse to one symmetric cone around the primary axis (docs/joints.md §8).
        float yLimit = SwingLimitOf(AngularYMotion, AngularYLimit);
        float zLimit = SwingLimitOf(AngularZMotion, AngularZLimit);
        float cone = MathF.Max(yLimit, zLimit);
        if (cone < 180.0f)
        {
            sink.Add((simulation.Solver.Add(a, b, new SwingLimit
            {
                AxisLocalA = _swingAxisA,
                AxisLocalB = _swingAxisB,
                MinimumDot = MathF.Cos(Math.Clamp(cone, 0.0f, 180.0f) * Deg2Rad),
                SpringSettings = RigidSpring
            }), ImpulseShape.Swing));
        }

        if (SlerpDriveSpring > 0.0f)
        {
            float frequency = MathF.Sqrt(SlerpDriveSpring / _effectiveInertia) / (2.0f * MathF.PI);
            float dampingRatio = SlerpDriveDamper / (2.0f * MathF.Sqrt(SlerpDriveSpring * _effectiveInertia));
            sink.Add((simulation.Solver.Add(a, b, new AngularServo
            {
                TargetRelativeRotationLocalA = _attachRelativeRotation * EulerToQuaternion(TargetRotation),
                SpringSettings = new SpringSettings(MathF.Max(frequency, 0.1f), MathF.Max(dampingRatio, 0.0f)),
                ServoSettings = new ServoSettings(float.MaxValue, 0.0f, ForceOrUnlimited(SlerpDriveMaximumForce))
            }), ImpulseShape.AngularServo));
        }
    }

    /// <inheritdoc/>
    protected override int GeometryHash() => 0;

    /// <inheritdoc/>
    protected override int DynamicsHash()
    {
        HashCode hash = new();
        hash.Add(XMotion); hash.Add(YMotion); hash.Add(ZMotion);
        hash.Add(AngularXMotion); hash.Add(AngularYMotion); hash.Add(AngularZMotion);
        hash.Add(LinearLimitDistance);
        hash.Add(LowAngularXLimit); hash.Add(HighAngularXLimit);
        hash.Add(AngularYLimit); hash.Add(AngularZLimit);
        hash.Add(TargetPosition); hash.Add(TargetVelocity); hash.Add(TargetRotation);
        hash.Add(XDriveSpring); hash.Add(XDriveDamper); hash.Add(XDriveMaximumForce);
        hash.Add(YDriveSpring); hash.Add(YDriveDamper); hash.Add(YDriveMaximumForce);
        hash.Add(ZDriveSpring); hash.Add(ZDriveDamper); hash.Add(ZDriveMaximumForce);
        hash.Add(SlerpDriveSpring); hash.Add(SlerpDriveDamper); hash.Add(SlerpDriveMaximumForce);
        return hash.ToHashCode();
    }

    private void AddLinearAxis(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink,
        Vector3 axis,
        ConfigurableJointMotion motion,
        float spring,
        float damper,
        float maximumForce,
        float targetOffset,
        float targetVelocity)
    {
        if (motion == ConfigurableJointMotion.Locked)
        {
            sink.Add((simulation.Solver.Add(a, b, new LinearAxisLimit
            {
                LocalOffsetA = _localOffsetA,
                LocalOffsetB = _localOffsetB,
                LocalAxis = axis,
                MinimumOffset = 0.0f,
                MaximumOffset = 0.0f,
                SpringSettings = RigidSpring
            }), ImpulseShape.Distance));
        }
        else if (motion == ConfigurableJointMotion.Limited)
        {
            sink.Add((simulation.Solver.Add(a, b, new LinearAxisLimit
            {
                LocalOffsetA = _localOffsetA,
                LocalOffsetB = _localOffsetB,
                LocalAxis = axis,
                MinimumOffset = -LinearLimitDistance,
                MaximumOffset = LinearLimitDistance,
                SpringSettings = RigidSpring
            }), ImpulseShape.Distance));
        }

        if (spring > 0.0f)
        {
            float frequency = MathF.Sqrt(spring / _reducedMass) / (2.0f * MathF.PI);
            float dampingRatio = damper / (2.0f * MathF.Sqrt(spring * _reducedMass));
            sink.Add((simulation.Solver.Add(a, b, new LinearAxisServo
            {
                LocalOffsetA = _localOffsetA,
                LocalOffsetB = _localOffsetB,
                LocalPlaneNormal = axis,
                // Bepu's servo drives the connected anchor (B) relative to this body (A); Unity's targetPosition is
                // this body relative to the connected anchor, so the offset is negated (docs/joints.md §8).
                TargetOffset = -targetOffset,
                SpringSettings = new SpringSettings(MathF.Max(frequency, 0.1f), MathF.Max(dampingRatio, 0.0f)),
                ServoSettings = new ServoSettings(float.MaxValue, 0.0f, ForceOrUnlimited(maximumForce))
            }), ImpulseShape.Distance));
        }
        else if (targetVelocity != 0.0f)
        {
            sink.Add((simulation.Solver.Add(a, b, new LinearAxisMotor
            {
                LocalOffsetA = _localOffsetA,
                LocalOffsetB = _localOffsetB,
                LocalAxis = axis,
                TargetVelocity = targetVelocity,
                Settings = new MotorSettings(ForceOrUnlimited(maximumForce), 0.0f)
            }), ImpulseShape.Distance));
        }
    }

    private static float SwingLimitOf(ConfigurableJointMotion motion, float limit) => motion switch
    {
        ConfigurableJointMotion.Locked => 0.0f,
        ConfigurableJointMotion.Limited => limit,
        _ => 180.0f
    };

    private static float ForceOrUnlimited(float maximumForce) => maximumForce > 0.0f ? maximumForce : float.MaxValue;

    private static float AverageInverseInertia(BepuUtilities.Symmetric3x3 tensor) =>
        MathF.Max((tensor.XX + tensor.YY + tensor.ZZ) / 3.0f, 0.0f);

    private static Quaternion EulerToQuaternion(Vector3 eulerDegrees) =>
        Quaternion.CreateFromYawPitchRoll(
            eulerDegrees.Y * Deg2Rad,
            eulerDegrees.X * Deg2Rad,
            eulerDegrees.Z * Deg2Rad);

    private static Vector3 QuaternionToEuler(Quaternion rotation)
    {
        // YXZ decomposition, the inverse of CreateFromYawPitchRoll, in degrees. System.Numerics' matrix is the
        // row-vector (transposed) rotation, so the pitch reads from M32 rather than M23.
        Matrix4x4 matrix = Matrix4x4.CreateFromQuaternion(rotation);
        float pitch = MathF.Asin(Math.Clamp(-matrix.M32, -1.0f, 1.0f));
        float yaw, roll;
        if (MathF.Abs(matrix.M32) < 0.99999f)
        {
            yaw = MathF.Atan2(matrix.M31, matrix.M33);
            roll = MathF.Atan2(matrix.M12, matrix.M22);
        }
        else
        {
            yaw = MathF.Atan2(-matrix.M13, matrix.M11);
            roll = 0.0f;
        }

        return new Vector3(pitch, yaw, roll) * (180.0f / MathF.PI);
    }
}
