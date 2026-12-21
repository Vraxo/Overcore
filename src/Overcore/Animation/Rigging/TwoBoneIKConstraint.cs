using Overcore.Animation;
using Overcore.Core;
using System.Collections.Generic;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Puts the end of a two-bone chain on a target — Unity Animation Rigging's
/// <c>TwoBoneIKConstraint</c>, solved by the same <see cref="TwoBoneIK"/> kernel the Animator's IK
/// pass turns limbs with. The mid bone bends toward the hint (the elbow or knee's pole), and
/// <see cref="Stretch"/> lets the bones grow by up to that fraction so a target past the chain's
/// reach still lands, scaled from the pose the animation left rather than compounding across
/// iterations.
/// </summary>
/// <remarks>
/// The chain is named bone by bone (<see cref="RootBone"/>, <see cref="MidBone"/>, <see cref="EndBone"/>)
/// rather than resolved through a humanoid avatar, so it works on any rig — a character's arm, a
/// weapon's two-segment mount, a tail. Only the root and mid rotations are written; the end bone
/// arrives by construction, and its own orientation stays the clip's. The target is read live every
/// evaluation, so an animated target object (or one a script moves each frame) is followed for free.
/// </remarks>
public sealed class TwoBoneIKConstraint : RigConstraint
{
    /// <summary>The chain's root bone — shoulder, hip, or the first segment's joint.</summary>
    public GameObject? RootBone { get; set; }

    /// <summary>The chain's middle bone — elbow or knee.</summary>
    public GameObject? MidBone { get; set; }

    /// <summary>The chain's end bone — the hand or foot the target pulls.</summary>
    public GameObject? EndBone { get; set; }

    /// <summary>The object whose world position the end bone lands on. Null holds the pose.</summary>
    public GameObject? Target { get; set; }

    /// <summary>World-space offset added to the target's position, for grips that sit off the joint.</summary>
    public Vector3 TargetOffset { get; set; }

    /// <summary>
    /// The object the mid bone bends toward — the pole. Null keeps the bend plane the chain is
    /// already bent in.
    /// </summary>
    public GameObject? Hint { get; set; }

    /// <summary>World-space offset added to the hint's position.</summary>
    public Vector3 HintOffset { get; set; }

    /// <summary>
    /// How far past its length the chain may grow to reach a far target, as a fraction: 0.25 grows
    /// the bones by up to a quarter. Zero (the default) never stretches.
    /// </summary>
    public float Stretch
    {
        get => _stretch;
        set => _stretch = float.IsFinite(value) ? MathF.Max(value, 0f) : 0f;
    }

    private float _stretch;

    internal override IEnumerable<Transform> DrivenTransforms()
    {
        if (RootBone is not null)
        {
            yield return RootBone.Transform;
        }

        if (MidBone is not null)
        {
            yield return MidBone.Transform;
        }
    }

    internal override void ApplyConstraint(RigBuilder builder, float effectiveWeight)
    {
        if (RootBone is null || MidBone is null || EndBone is null || Target is null)
        {
            return;
        }

        Transform root = RootBone.Transform;
        Transform mid = MidBone.Transform;
        Transform end = EndBone.Transform;

        Vector3 rootPos = root.WorldPosition;
        Vector3 targetPos = Target.Transform.WorldPosition + TargetOffset;
        Vector3? hintPos = Hint is not null ? Hint.Transform.WorldPosition + HintOffset : null;

        TwoBoneIKSolution solution = TwoBoneIK.Solve(
            rootPos,
            mid.WorldPosition,
            end.WorldPosition,
            targetPos,
            hintPos,
            _stretch);

        // Stretch grows the chain from the root: the root's scale magnifies the mid bone's offset
        // (and, through it, the whole chain), so both segments lengthen by the same factor from one
        // scale. Setting it on the mid bone too would square the factor on the second segment.
        // The scale is set absolutely from the snapshot each pass, so iterations re-derive the same
        // growth instead of compounding it.
        float scale = MathF.Max(1f + (solution.Scale - 1f) * effectiveWeight, 1f);
        if (scale > 1f)
        {
            root.Scale = SnapshotScale(builder, root) * scale;
        }

        RigMath.RotateBoneTowardPoint(root, mid.WorldPosition, solution.MidPosition, effectiveWeight);
        RigMath.RotateBoneTowardPoint(mid, end.WorldPosition, targetPos, effectiveWeight);
    }

    private static Vector3 SnapshotScale(RigBuilder builder, Transform bone) =>
        builder.TryGetSnapshotScale(bone, out Vector3 scale) ? scale : bone.Scale;
}
