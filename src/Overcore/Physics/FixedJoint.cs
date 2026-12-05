using BepuPhysics;
using BepuPhysics.Constraints;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Locks two bodies' relative position and orientation, Unity's <c>FixedJoint</c>: a single Bepu <c>Weld</c> that
/// holds the pose the bodies had when the joint attached.
/// </summary>
/// <remarks>
/// The weld constrains all six degrees of freedom at once. Its offset is the connected body's centre in this body's
/// frame and its orientation is the connected body's rotation relative to this body's — both captured at attach, so
/// the joint freezes whatever relative pose the author left the objects in. Break forces apply to the weld's linear
/// (offset) and angular (orientation) impulses separately — see <c>docs/joints.md</c> §3.1.
/// </remarks>
public sealed class FixedJoint : Joint
{
    private Vector3 _localOffset;
    private Quaternion _localOrientation = Quaternion.Identity;

    /// <inheritdoc/>
    protected override void ComputeGeometry(in Frame frame)
    {
        _localOffset = Vector3.Transform(
            frame.PositionB - frame.PositionA,
            Quaternion.Conjugate(frame.RotationA));
        _localOrientation = Quaternion.Conjugate(frame.RotationA) * frame.RotationB;
    }

    /// <inheritdoc/>
    protected override void BuildConstraints(
        Simulation simulation,
        BodyHandle a,
        BodyHandle b,
        List<(ConstraintHandle Handle, ImpulseShape Shape)> sink)
    {
        Weld weld = new()
        {
            LocalOffset = _localOffset,
            LocalOrientation = _localOrientation,
            SpringSettings = RigidSpring
        };

        sink.Add((simulation.Solver.Add(a, b, weld), ImpulseShape.Weld));
    }

    /// <inheritdoc/>
    protected override int GeometryHash() => 0;

    /// <inheritdoc/>
    protected override int DynamicsHash() => 0;
}
