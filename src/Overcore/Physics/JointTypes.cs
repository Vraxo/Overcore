namespace Overcore.Components;

/// <summary>
/// What a <see cref="ConfigurableJoint"/> allows along one of its axes — Unity's <c>ConfigurableJointMotion</c>.
/// </summary>
public enum ConfigurableJointMotion
{
    /// <summary>The axis is unconstrained.</summary>
    Free,

    /// <summary>The axis is clamped to a limit range.</summary>
    Limited,

    /// <summary>The axis is held at its rest value.</summary>
    Locked
}

/// <summary>
/// Unity's <c>JointDrive</c>: a PD drive toward a target. A script convenience over a
/// <see cref="ConfigurableJoint"/>'s flat drive fields — the flat fields are what serialize and show in the
/// inspector. <see cref="PositionSpring"/> above zero makes it a position servo; with no spring, a nonzero target
/// velocity makes it a velocity motor.
/// </summary>
public struct JointDrive
{
    /// <summary>The stiffness toward the target position (N/m for linear, N·m/rad for angular).</summary>
    public float PositionSpring { get; set; }

    /// <summary>The damping toward the target velocity.</summary>
    public float PositionDamper { get; set; }

    /// <summary>The most force (or torque) the drive may apply.</summary>
    public float MaximumForce { get; set; }
}

/// <summary>
/// Unity's <c>JointMotor</c>: how a <see cref="HingeJoint"/> drives itself. A script convenience over the hinge's
/// flat motor fields — the flat fields are what serialize and show in the inspector.
/// </summary>
public struct JointMotor
{
    /// <summary>The target speed, in degrees per second.</summary>
    public float TargetVelocity { get; set; }

    /// <summary>The maximum torque the motor may apply, in newton-metres.</summary>
    public float Force { get; set; }

    /// <summary>When true the motor only accelerates, never brakes (approximated; see docs/joints.md §7).</summary>
    public bool FreeSpin { get; set; }
}

/// <summary>
/// Unity's <c>JointLimits</c>: the swing range of a <see cref="HingeJoint"/>. A script convenience over the hinge's
/// flat limit fields.
/// </summary>
public struct JointLimits
{
    /// <summary>The lower bound, in degrees.</summary>
    public float Min { get; set; }

    /// <summary>The upper bound, in degrees.</summary>
    public float Max { get; set; }

    /// <summary>How much the limit bounces, 0 (dead) to 1 (elastic).</summary>
    public float Bounciness { get; set; }

    /// <summary>The distance at which the limit starts to engage, in degrees (approximate).</summary>
    public float ContactDistance { get; set; }
}

/// <summary>
/// Unity's <c>JointSpring</c>: how a <see cref="HingeJoint"/> springs back to a target angle. A script convenience
/// over the hinge's flat spring fields.
/// </summary>
public struct JointSpring
{
    /// <summary>The target angle, in degrees.</summary>
    public float TargetPosition { get; set; }

    /// <summary>The stiffness, in newton-metres per radian.</summary>
    public float Spring { get; set; }

    /// <summary>The damping, in newton-metre-seconds per radian.</summary>
    public float Damper { get; set; }
}
