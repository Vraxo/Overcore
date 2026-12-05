using BepuPhysics;
using BepuPhysics.Constraints;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A spring that holds two anchors at a rest length, Unity's <c>SpringJoint</c>: a Bepu <c>DistanceServo</c> with an
/// optional <c>DistanceLimit</c> clamping the allowed range.
/// </summary>
/// <remarks>
/// The rest length is the anchor distance at attach. Unity's raw <see cref="Spring"/> (N/m) and <see cref="Damper"/>
/// (N·s/m) are converted to Bepu's physically meaningful frequency and damping ratio through the pair's reduced mass
/// <c>1/(invMassA + invMassB)</c>, so a world anchor (zero inverse mass) leaves the moving body's mass. See
/// <c>docs/joints.md</c> §3.3.
/// </remarks>
public sealed class SpringJoint : Joint
{
    /// <summary>The spring stiffness, in newtons per metre — Unity's <c>SpringJoint.spring</c>.</summary>
    public float Spring { get; set; } = 100.0f;

    /// <summary>The damping, in newton-seconds per metre — Unity's <c>SpringJoint.damper</c>.</summary>
    public float Damper { get; set; } = 10.0f;

    /// <summary>The minimum allowed anchor distance; 0 leaves the lower bound open — Unity's <c>minDistance</c>.</summary>
    public float MinDistance { get; set; }

    /// <summary>The maximum allowed anchor distance; 0 leaves the upper bound open — Unity's <c>maxDistance</c>.</summary>
    public float MaxDistance { get; set; }

    /// <summary>Unity's <c>tolerance</c>, mapped to the servo's base-speed deadband (§7).</summary>
    public float Tolerance { get; set; }

    private Vector3 _localOffsetA;
    private Vector3 _localOffsetB;
    private float _restLength;
    private float _reducedMass = 1.0f;

    /// <inheritdoc/>
    protected override void ComputeGeometry(in Frame frame)
    {
        _localOffsetA = frame.LocalOffsetA;
        _localOffsetB = frame.LocalOffsetB;
        _restLength = Vector3.Distance(frame.WorldAnchorA, frame.WorldAnchorB);

        float inverseTotal = frame.InverseMassA + frame.InverseMassB;
        _reducedMass = inverseTotal > 1.0e-8f ? 1.0f / inverseTotal : 1.0e8f;
    }

    /// <inheritdoc/>
    protected override void BuildConstraints(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink)
    {
        if (Spring > 0.0f)
        {
            float frequency = MathF.Sqrt(Spring / _reducedMass) / (2.0f * MathF.PI);
            float dampingRatio = Damper / (2.0f * MathF.Sqrt(Spring * _reducedMass));
            DistanceServo servo = new()
            {
                LocalOffsetA = _localOffsetA,
                LocalOffsetB = _localOffsetB,
                TargetDistance = _restLength,
                SpringSettings = new SpringSettings(MathF.Max(frequency, 0.1f), MathF.Max(dampingRatio, 0.0f)),
                ServoSettings = new ServoSettings(float.MaxValue, MathF.Max(Tolerance, 0.0f), float.MaxValue)
            };
            sink.Add((simulation.Solver.Add(a, b, servo), ImpulseShape.Distance));
        }

        if (MinDistance > 0.0f || MaxDistance > 0.0f)
        {
            DistanceLimit limit = new()
            {
                LocalOffsetA = _localOffsetA,
                LocalOffsetB = _localOffsetB,
                MinimumDistance = MathF.Max(MinDistance, 0.0f),
                MaximumDistance = MaxDistance > 0.0f ? MaxDistance : float.MaxValue,
                SpringSettings = RigidSpring
            };
            sink.Add((simulation.Solver.Add(a, b, limit), ImpulseShape.Distance));
        }
    }

    /// <inheritdoc/>
    protected override int GeometryHash() => 0;

    /// <inheritdoc/>
    protected override int DynamicsHash()
    {
        HashCode hash = new();
        hash.Add(Spring);
        hash.Add(Damper);
        hash.Add(MinDistance);
        hash.Add(MaxDistance);
        hash.Add(Tolerance);
        return hash.ToHashCode();
    }
}
