using Overcore.Animation;
using Overcore.Core;
using System.Collections.Generic;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Rotates a whole chain so its tip swings toward a target — Unity Animation Rigging's
/// <c>ChainIKConstraint</c>, solved as iterated cyclic-coordinate descent: from the bone next to
/// the tip back toward the root, each bone turns by its share of the angle between where the tip
/// is and where the target is, measured at that bone. (Tip-ward first is CCD's convergence order;
/// root-first full-weight turns stall on the root-to-target ray.) Distributed by
/// <see cref="StartWeight"/> to <see cref="EndWeight"/> along the chain, a spine takes the aim
/// mostly through its base and finishes it through its top, which is how a torso bends onto a
/// crosshair without folding at one vertebra.
/// </summary>
/// <remarks>
/// The chain is the path from <see cref="RootBone"/> down to <see cref="TipBone"/> in the hierarchy,
/// collected fresh each evaluation, so reparenting the tip re-chains it. The tip bone's own rotation
/// is never written — the constraint exists to place the tip, and a tip that also needs orienting
/// takes a <see cref="MultiAimConstraint"/> of its own. Any bone may be given zero share
/// (<see cref="StartWeight"/> or <see cref="EndWeight"/> at zero leaves that end of the chain to the
/// clip), and the tip's position is re-read after every bone turns, so later bones aim from where
/// earlier ones actually put the tip.
/// </remarks>
public sealed class ChainIKConstraint : RigConstraint
{
    /// <summary>The first bone of the chain — the one the swing starts at.</summary>
    public GameObject? RootBone { get; set; }

    /// <summary>The last bone of the chain — the one whose position the target pulls.</summary>
    public GameObject? TipBone { get; set; }

    /// <summary>The object whose world position the tip swings toward. Null holds the pose.</summary>
    public GameObject? Target { get; set; }

    /// <summary>World-space offset added to the target's position.</summary>
    public Vector3 TargetOffset { get; set; }

    /// <summary>
    /// The root bone's share of the swing, from one (it takes the whole correction) to zero (the
    /// clip keeps it). Shares interpolate linearly to <see cref="EndWeight"/> along the chain.
    /// </summary>
    public float StartWeight
    {
        get => _startWeight;
        set => _startWeight = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 1f;
    }

    /// <summary>The last rotating bone's share of the swing. Defaults to the root's share.</summary>
    public float EndWeight
    {
        get => _endWeight;
        set => _endWeight = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 1f;
    }

    private float _startWeight = 1f;
    private float _endWeight = 1f;

    internal override IEnumerable<Transform> DrivenTransforms()
    {
        List<Transform>? chain = Chain();
        if (chain is null)
        {
            yield break;
        }

        // Every bone but the tip rotates; the tip only arrives.
        for (int index = 0; index < chain.Count - 1; index++)
        {
            yield return chain[index];
        }
    }

    internal override void ApplyConstraint(RigBuilder builder, float effectiveWeight)
    {
        if (Target is null)
        {
            return;
        }

        List<Transform>? chain = Chain();
        if (chain is null || chain.Count < 2)
        {
            return;
        }

        Transform tip = chain[^1];
        Vector3 targetPos = Target.Transform.WorldPosition + TargetOffset;
        int rotating = chain.Count - 1;

        // Tip-ward joint first, back to the root: CCD's convergence order. A root-first pass at
        // full weight leaves every joint on the root-to-target ray, where no later bone has an
        // angle left to correct and the tip stops short of the target.
        for (int index = rotating - 1; index >= 0; index--)
        {
            Transform bone = chain[index];
            float share = rotating == 1
                ? _startWeight
                : ShareAt(index / (float)(rotating - 1));
            float weight = share * effectiveWeight;
            if (weight <= 0f)
            {
                continue;
            }

            Vector3 bonePos = bone.WorldPosition;
            Vector3 toTip = tip.WorldPosition - bonePos;
            Vector3 toTarget = targetPos - bonePos;
            if (toTip.LengthSquared() < 1e-12f || toTarget.LengthSquared() < 1e-12f)
            {
                continue;
            }

            Quaternion delta = RigMath.RotationBetween(
                Vector3.Normalize(toTip),
                Vector3.Normalize(toTarget));
            RigMath.ApplyWorldDelta(bone, delta, weight);
        }
    }

    /// <summary>The chain share at a normalized position along it: the start share lerped to the end share.</summary>
    private float ShareAt(float t) => _startWeight + (_endWeight - _startWeight) * t;

    /// <summary>
    /// The hierarchy path from root to tip, root first — or null when the tip is not under the root,
    /// in which case there is no chain to solve and the constraint holds the pose.
    /// </summary>
    private List<Transform>? Chain()
    {
        if (RootBone is null || TipBone is null)
        {
            return null;
        }

        Transform root = RootBone.Transform;
        List<Transform> path = [];
        Transform? current = TipBone.Transform;
        while (current is not null)
        {
            path.Add(current);
            if (ReferenceEquals(current, root))
            {
                path.Reverse();
                return path;
            }

            current = current.Parent;
        }

        return null;
    }
}
