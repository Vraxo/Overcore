using BepuPhysics;
using BepuPhysics.Constraints;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A one-degree-of-freedom revolute joint, Unity's <c>HingeJoint</c>: a Bepu <c>Hinge</c> around <see cref="Axis"/>,
/// with an optional twist limit, spring servo and motor around the same axis.
/// </summary>
/// <remarks>
/// <para>
/// Unity's nested <c>motor</c>, <c>limits</c> and <c>spring</c> structs are flattened into serialized primitives so
/// the generic serializer and both inspectors read them; the Unity-shaped aggregates (<see cref="Motor"/>,
/// <see cref="Limits"/>, <see cref="Spring"/>) are script conveniences over the same fields. Angles are degrees at the
/// API and radians in the solver. <see cref="UseSpring"/> takes precedence over <see cref="UseMotor"/> when both are
/// on — Unity's rule. See <c>docs/joints.md</c> §3.2.
/// </para>
/// </remarks>
public sealed class HingeJoint : Joint
{
    private const float Deg2Rad = MathF.PI / 180.0f;
    private const float Rad2Deg = 180.0f / MathF.PI;

    /// <summary>The hinge axis in this object's local space. Defaults to a vertical door hinge.</summary>
    public Vector3 Axis { get; set; } = Vector3.UnitY;

    /// <summary>True when the motor drives the hinge toward <see cref="MotorTargetVelocity"/>.</summary>
    public bool UseMotor { get; set; }

    /// <summary>The motor's target speed, in degrees per second — Unity's <c>motor.targetVelocity</c>.</summary>
    public float MotorTargetVelocity { get; set; }

    /// <summary>The motor's maximum torque, in newton-metres — Unity's <c>motor.force</c>.</summary>
    public float MotorForce { get; set; } = 100.0f;

    /// <summary>Unity's <c>motor.freeSpin</c>; approximated by motor softness (docs/joints.md §7).</summary>
    public bool MotorFreeSpin { get; set; }

    /// <summary>True when the swing is clamped to [<see cref="LimitsMin"/>, <see cref="LimitsMax"/>].</summary>
    public bool UseLimits { get; set; }

    /// <summary>The lower swing bound, in degrees — Unity's <c>limits.min</c>.</summary>
    public float LimitsMin { get; set; } = -90.0f;

    /// <summary>The upper swing bound, in degrees — Unity's <c>limits.max</c>.</summary>
    public float LimitsMax { get; set; } = 90.0f;

    /// <summary>How much the limit bounces, 0 (dead) to 1 (elastic) — Unity's <c>limits.bounciness</c>.</summary>
    public float LimitsBounciness { get; set; }

    /// <summary>Unity's <c>limits.contactDistance</c>; accepted, approximate (§7).</summary>
    public float LimitsContactDistance { get; set; }

    /// <summary>True when a spring servo drives the hinge toward <see cref="SpringTargetPosition"/>.</summary>
    public bool UseSpring { get; set; }

    /// <summary>The spring's target angle, in degrees — Unity's <c>spring.targetPosition</c>.</summary>
    public float SpringTargetPosition { get; set; }

    /// <summary>The spring's stiffness, in newton-metres per radian — Unity's <c>spring.spring</c>.</summary>
    public float SpringStrength { get; set; } = 100.0f;

    /// <summary>The spring's damping, in newton-metre-seconds per radian — Unity's <c>spring.damper</c>.</summary>
    public float SpringDamper { get; set; } = 10.0f;

    /// <summary>The current hinge angle in degrees relative to the rest pose — Unity's <c>HingeJoint.angle</c>.</summary>
    [HideInInspector]
    public float Angle
    {
        get
        {
            if (!TryGetAttachedBodies(out BodyReference a, out BodyReference b))
            {
                return 0.0f;
            }

            // Bepu measures the twist of B relative to A; Unity's angle is this body's rotation relative to the
            // connected anchor (A relative to B), the same right-hand sense as the Velocity readout below.
            return -JointGeometry.TwistAngle(a.Pose.Orientation, b.Pose.Orientation, _basisA, _basisB) * Rad2Deg;
        }
    }

    /// <summary>The current hinge speed in degrees per second — Unity's <c>HingeJoint.velocity</c>.</summary>
    [HideInInspector]
    public float Velocity
    {
        get
        {
            if (!TryGetAttachedBodies(out BodyReference a, out BodyReference b))
            {
                return 0.0f;
            }

            Vector3 worldAxis = Vector3.Transform(_localAxisA, a.Pose.Orientation);
            return Vector3.Dot(a.Velocity.Angular - b.Velocity.Angular, worldAxis) * Rad2Deg;
        }
    }

    /// <summary>Unity's <c>HingeJoint.motor</c>, over the flat motor fields.</summary>
    [HideInInspector]
    public JointMotor Motor
    {
        get => new() { TargetVelocity = MotorTargetVelocity, Force = MotorForce, FreeSpin = MotorFreeSpin };
        set
        {
            MotorTargetVelocity = value.TargetVelocity;
            MotorForce = value.Force;
            MotorFreeSpin = value.FreeSpin;
        }
    }

    /// <summary>Unity's <c>HingeJoint.limits</c>, over the flat limit fields.</summary>
    [HideInInspector]
    public JointLimits Limits
    {
        get => new() { Min = LimitsMin, Max = LimitsMax, Bounciness = LimitsBounciness, ContactDistance = LimitsContactDistance };
        set
        {
            LimitsMin = value.Min;
            LimitsMax = value.Max;
            LimitsBounciness = value.Bounciness;
            LimitsContactDistance = value.ContactDistance;
        }
    }

    /// <summary>Unity's <c>HingeJoint.spring</c>, over the flat spring fields.</summary>
    [HideInInspector]
    public JointSpring Spring
    {
        get => new() { TargetPosition = SpringTargetPosition, Spring = SpringStrength, Damper = SpringDamper };
        set
        {
            SpringTargetPosition = value.TargetPosition;
            SpringStrength = value.Spring;
            SpringDamper = value.Damper;
        }
    }

    private Vector3 _localOffsetA;
    private Vector3 _localOffsetB;
    private Vector3 _localAxisA;
    private Vector3 _localAxisB;
    private Quaternion _basisA = Quaternion.Identity;
    private Quaternion _basisB = Quaternion.Identity;
    private float _effectiveInertia = 1.0f;

    /// <inheritdoc/>
    protected override void ComputeGeometry(in Frame frame)
    {
        _localOffsetA = frame.LocalOffsetA;
        _localOffsetB = frame.LocalOffsetB;

        Vector3 worldAxis = JointGeometry.SafeAxis(Vector3.Transform(JointGeometry.SafeAxis(Axis, Vector3.UnitY), frame.RotationA), Vector3.UnitY);
        Quaternion worldBasis = JointGeometry.BasisFromZ(worldAxis);

        _basisA = Quaternion.Normalize(Quaternion.Conjugate(frame.RotationA) * worldBasis);
        _basisB = Quaternion.Normalize(Quaternion.Conjugate(frame.RotationB) * worldBasis);
        _localAxisA = JointGeometry.ToLocalDirection(worldAxis, frame.RotationA);
        _localAxisB = JointGeometry.ToLocalDirection(worldAxis, frame.RotationB);

        // The effective angular inertia around the hinge axis, for the spring's frequency/damping conversion.
        float inverseA = AxisInverseInertia(_localAxisA, frame.InverseInertiaA);
        float inverseB = AxisInverseInertia(_localAxisB, frame.InverseInertiaB);
        float inverseTotal = inverseA + inverseB;
        _effectiveInertia = inverseTotal > 1.0e-8f ? 1.0f / inverseTotal : 1.0e8f;
    }

    /// <inheritdoc/>
    protected override void BuildConstraints(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink)
    {
        Hinge hinge = new()
        {
            LocalOffsetA = _localOffsetA,
            LocalOffsetB = _localOffsetB,
            LocalHingeAxisA = _localAxisA,
            LocalHingeAxisB = _localAxisB,
            SpringSettings = RigidSpring
        };
        sink.Add((simulation.Solver.Add(a, b, hinge), ImpulseShape.Hinge));

        if (UseLimits)
        {
            // A limit is one-sided: once the swing is pushed back inside the range the constraint goes slack, so any
            // rebound velocity from the push-back coasts forever on a frictionless hinge. Heavily overdamp the dead
            // stop (bounciness 0) so the push-back is gentle and the swing settles at the bound instead of drifting.
            float dampingRatio = 10.0f * (1.0f - Math.Clamp(LimitsBounciness, 0.0f, 1.0f));
            TwistLimit limit = new()
            {
                LocalBasisA = _basisA,
                LocalBasisB = _basisB,
                MinimumAngle = LimitsMin * Deg2Rad,
                MaximumAngle = LimitsMax * Deg2Rad,
                SpringSettings = new SpringSettings(30.0f, dampingRatio)
            };
            sink.Add((simulation.Solver.Add(a, b, limit), ImpulseShape.Twist));
        }

        if (UseSpring && SpringStrength > 0.0f)
        {
            float frequency = MathF.Sqrt(SpringStrength / _effectiveInertia) / (2.0f * MathF.PI);
            float dampingRatio = SpringDamper / (2.0f * MathF.Sqrt(SpringStrength * _effectiveInertia));
            TwistServo servo = new()
            {
                LocalBasisA = _basisA,
                LocalBasisB = _basisB,
                TargetAngle = SpringTargetPosition * Deg2Rad,
                SpringSettings = new SpringSettings(MathF.Max(frequency, 0.1f), MathF.Max(dampingRatio, 0.0f)),
                ServoSettings = ServoSettings.Default
            };
            sink.Add((simulation.Solver.Add(a, b, servo), ImpulseShape.Twist));
        }
        else if (UseMotor)
        {
            TwistMotor motor = new()
            {
                LocalAxisA = _localAxisA,
                LocalAxisB = _localAxisB,
                TargetVelocity = MotorTargetVelocity * Deg2Rad,
                Settings = new MotorSettings(MathF.Max(MotorForce, 0.0f), MotorFreeSpin ? 10.0f : 0.0f)
            };
            sink.Add((simulation.Solver.Add(a, b, motor), ImpulseShape.Twist));
        }
    }

    /// <inheritdoc/>
    protected override int GeometryHash()
    {
        HashCode hash = new();
        hash.Add(Axis);
        return hash.ToHashCode();
    }

    /// <inheritdoc/>
    protected override int DynamicsHash()
    {
        HashCode hash = new();
        hash.Add(UseMotor);
        hash.Add(MotorTargetVelocity);
        hash.Add(MotorForce);
        hash.Add(MotorFreeSpin);
        hash.Add(UseLimits);
        hash.Add(LimitsMin);
        hash.Add(LimitsMax);
        hash.Add(LimitsBounciness);
        hash.Add(LimitsContactDistance);
        hash.Add(UseSpring);
        hash.Add(SpringTargetPosition);
        hash.Add(SpringStrength);
        hash.Add(SpringDamper);
        return hash.ToHashCode();
    }

    private static float AxisInverseInertia(Vector3 axis, BepuUtilities.Symmetric3x3 inverseInertia)
    {
        BepuUtilities.Symmetric3x3.TransformWithoutOverlap(axis, inverseInertia, out Vector3 transformed);
        return MathF.Max(Vector3.Dot(axis, transformed), 0.0f);
    }
}
