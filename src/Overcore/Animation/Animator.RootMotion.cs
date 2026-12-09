using Overcore.Animation;
using System.Numerics;

namespace Overcore.Components;

public partial class Animator
{
    /// <summary>
    /// Reads the frame's root motion out of the pose and decides what happens to it: scripts with
    /// <c>OnAnimatorMove</c> take it from here, and with none the delta moves the object — Unity's default. The
    /// root-motion bone keeps the pose the frame started from, so a walk cycle travels instead of sliding the
    /// skeleton along the ground (<c>docs/avatar.md</c> §7).
    /// </summary>
    private void AdvanceRootMotion(Avatar avatar, string rootPath, SkeletonBone rootRow, AnimationPose.BonePose baseline, float step)
    {
        if (!_pose.Contains(rootPath))
        {
            DeltaPosition = Vector3.Zero;
            DeltaRotation = Quaternion.Identity;
            _hasRootHistory = false;

            return;
        }

        AnimationPose.BonePose current = _pose.Get(rootPath);

        // Displacement from the T-pose — the frame's root value in the channel §7 names.
        Vector3 position = current.Position - rootRow.Position;
        Quaternion rotation = Quaternion.Multiply(current.Rotation, Quaternion.Conjugate(rootRow.Rotation));

        if (!_hasRootHistory)
        {
            _previousRootPosition = baseline.Position - rootRow.Position;
            _previousRootRotation = Quaternion.Multiply(baseline.Rotation, Quaternion.Conjugate(rootRow.Rotation));
            _hasRootHistory = true;
        }

        // HasTranslationDoF keeps the translation on the skeleton — the description calls it muscle space's own
        // DoF, not root motion — so the translation channel reports nothing for a mover to consume.
        DeltaPosition = avatar.Description.HasTranslationDoF ? Vector3.Zero : position - _previousRootPosition;
        DeltaRotation = Quaternion.Multiply(rotation, Quaternion.Conjugate(_previousRootRotation));

        _previousRootPosition = position;
        _previousRootRotation = rotation;

        _pose.Set(
            rootPath,
            avatar.Description.HasTranslationDoF ? current.Position : baseline.Position,
            baseline.Rotation,
            current.Scale);

        if (_warpRemaining > 0f)
        {
            // Motion warping: the delivered translation is the straight line to the target, prorated over the
            // window — the clip keeps its timing and the travel lands exactly (docs/avatar.md §8).
            float share = MathF.Min(1f, step / _warpRemaining);
            Vector3 worldDelta = (_warpTarget - Transform.WorldPosition) * share;
            DeltaPosition = Vector3.Transform(worldDelta, Quaternion.Inverse(Transform.WorldRotation));
            _warpRemaining = MathF.Max(0f, _warpRemaining - step);
        }

        if (DispatchAnimatorMove())
        {
            return;
        }

        // No script implements OnAnimatorMove, so the delta moves the object. The translation arrived in the
        // object's own frame; the turn composes onto its facing.
        Quaternion facing = Transform.Rotation;
        Transform.Position += Vector3.Transform(DeltaPosition, facing);
        Transform.Rotation = Quaternion.Multiply(facing, DeltaRotation);
    }
}
