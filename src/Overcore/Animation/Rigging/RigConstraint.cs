using Overcore.Core;
using System.Collections.Generic;

namespace Overcore.Components;

/// <summary>
/// One procedural bone solver in a <see cref="RigBuilder"/>'s rig — Unity Animation Rigging's
/// constraint components (<c>TwoBoneIKConstraint</c>, <c>MultiAimConstraint</c>, <c>ChainIKConstraint</c>),
/// reimplemented for Overcore's hierarchy. A constraint names the bones it drives and a target, and the
/// builder evaluates it after the Animator has written the frame's pose, so the clip keeps owning the
/// limb and the rig bends it toward the goal. See <c>docs/rigging.md</c> for the full contract.
/// </summary>
/// <remarks>
/// A constraint is a component like any other: <see cref="Component.Enabled"/> switches it off without
/// taking it off the object, and <see cref="Weight"/> blends its result against the animated pose — one
/// is the constraint fully applied, zero leaves the pose the clip wrote. The effective weight a solver
/// sees is this weight, times the nearest <see cref="Rig"/> layer's weight, times the builder's.
/// </remarks>
public abstract class RigConstraint : Component
{
    private float _weight = 1f;

    /// <summary>How much of this constraint reaches the pose: one full, zero none.</summary>
    public float Weight
    {
        get => _weight;
        set
        {
            if (float.IsFinite(value))
            {
                _weight = Math.Clamp(value, 0f, 1f);
            }
        }
    }

    /// <summary>
    /// Evaluation order inside the builder: lower runs earlier. Constraints that share an order run in
    /// hierarchy order, so a constraint on a spine bone naturally precedes one on the arm hanging from
    /// it. A rig that aims a spine and then puts a hand on the gun runs the aim first — the order the
    /// hand solver reads its target in is the order this property declares.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// The bones this constraint writes. The builder snapshots these transforms before it applies
    /// anything and hands them back at the start of the next frame, the same restore the Animator's IK
    /// pass performs — a rig that is not restored would accumulate its own corrections frame over
    /// frame, and a clip that does not address a bone would inherit last frame's bend as its baseline.
    /// </summary>
    internal virtual IEnumerable<Transform> DrivenTransforms()
    {
        yield break;
    }

    /// <summary>
    /// Applies the solver once, at the weight the builder folded together from this constraint, its rig
    /// layer and the builder itself. Called once per builder iteration; a builder with more iterations
    /// re-runs every constraint against the pose the previous pass left, which is what lets a chain of
    /// fractional aims converge instead of merely leaning.
    /// </summary>
    internal abstract void ApplyConstraint(RigBuilder builder, float effectiveWeight);
}
