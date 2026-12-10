using BepuPhysics;
using BepuPhysics.Constraints;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A ball-and-socket joint with a swing cone and a twist range, Unity's <c>CharacterJoint</c> — the ragdoll joint.
/// Built from Bepu's own ragdoll recipe: a <c>BallSocket</c>, a <c>SwingLimit</c> cone around the bone axis, and a
/// <c>TwistLimit</c> around the same axis.
/// </summary>
/// <remarks>
/// <see cref="Axis"/> is the bone/twist axis in local space (default <c>(1, 0, 0)</c>, the glTF bone direction).
/// Unity's asymmetric <c>swing1Limit</c>/<c>swing2Limit</c> collapse to one symmetric cone of the larger angle, and
/// <see cref="EnableProjection"/> is a no-op because Bepu's solver does not need Unity's projection hack — see
/// <c>docs/joints.md</c> §3.4 and §7.
/// </remarks>
public sealed class CharacterJoint : Joint
{
    private const float Deg2Rad = MathF.PI / 180.0f;

    /// <summary>The bone/twist axis in this object's local space.</summary>
    public Vector3 Axis { get; set; } = Vector3.UnitX;

    /// <summary>The lower twist bound, in degrees — Unity's <c>lowTwistLimit.limit</c>.</summary>
    public float LowTwistLimit { get; set; } = -20.0f;

    /// <summary>The upper twist bound, in degrees — Unity's <c>highTwistLimit.limit</c>.</summary>
    public float HighTwistLimit { get; set; } = 20.0f;

    /// <summary>The first swing bound, in degrees — Unity's <c>swing1Limit.limit</c>.</summary>
    public float Swing1Limit { get; set; } = 40.0f;

    /// <summary>The second swing bound, in degrees — Unity's <c>swing2Limit.limit</c>.</summary>
    public float Swing2Limit { get; set; } = 40.0f;

    /// <summary>Unity's <c>enableProjection</c>; a no-op on Bepu's solver (§7).</summary>
    public bool EnableProjection { get; set; }

    private Vector3 _localOffsetA;
    private Vector3 _localOffsetB;
    private Vector3 _swingAxisA;
    private Vector3 _swingAxisB;
    private Quaternion _basisA = Quaternion.Identity;
    private Quaternion _basisB = Quaternion.Identity;

    /// <inheritdoc/>
    protected override void ComputeGeometry(in Frame frame)
    {
        _localOffsetA = frame.LocalOffsetA;
        _localOffsetB = frame.LocalOffsetB;

        Vector3 worldAxis = JointGeometry.SafeAxis(Vector3.Transform(JointGeometry.SafeAxis(Axis, Vector3.UnitX), frame.RotationA), Vector3.UnitX);
        Quaternion worldBasis = JointGeometry.BasisFromZ(worldAxis);

        _swingAxisA = JointGeometry.ToLocalDirection(worldAxis, frame.RotationA);
        _swingAxisB = JointGeometry.ToLocalDirection(worldAxis, frame.RotationB);
        _basisA = Quaternion.Normalize(Quaternion.Conjugate(frame.RotationA) * worldBasis);
        _basisB = Quaternion.Normalize(Quaternion.Conjugate(frame.RotationB) * worldBasis);
    }

    /// <inheritdoc/>
    protected override void BuildConstraints(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink)
    {
        BallSocket socket = new()
        {
            LocalOffsetA = _localOffsetA,
            LocalOffsetB = _localOffsetB,
            SpringSettings = RigidSpring
        };
        sink.Add((simulation.Solver.Add(a, b, socket), ImpulseShape.BallSocket));

        float maxSwing = Math.Clamp(MathF.Max(Swing1Limit, Swing2Limit), 0.0f, 180.0f) * Deg2Rad;
        SwingLimit swing = new()
        {
            AxisLocalA = _swingAxisA,
            AxisLocalB = _swingAxisB,
            MinimumDot = MathF.Cos(maxSwing),
            SpringSettings = RigidSpring
        };
        sink.Add((simulation.Solver.Add(a, b, swing), ImpulseShape.Swing));

        TwistLimit twist = new()
        {
            LocalBasisA = _basisA,
            LocalBasisB = _basisB,
            MinimumAngle = LowTwistLimit * Deg2Rad,
            MaximumAngle = HighTwistLimit * Deg2Rad,
            SpringSettings = RigidSpring
        };
        sink.Add((simulation.Solver.Add(a, b, twist), ImpulseShape.Twist));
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
        hash.Add(LowTwistLimit);
        hash.Add(HighTwistLimit);
        hash.Add(Swing1Limit);
        hash.Add(Swing2Limit);
        hash.Add(EnableProjection);
        return hash.ToHashCode();
    }
}
