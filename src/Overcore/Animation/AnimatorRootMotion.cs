using Overcore.Animation;
using System.Numerics;

namespace Overcore.Components;

internal sealed class AnimatorRootMotion
{
    private readonly Animator _animator;
    internal AnimatorRootMotion(Animator animator) { _animator = animator; }

    private GameObject? GameObject => _animator.GameObject;
    private bool Enabled => _animator.Enabled;
    private bool IsActive => _animator.IsActive;
    private bool IsDestroyed => _animator.IsDestroyed;
    private bool HasAwoken => _animator.HasAwoken;

    /// <summary>
    /// Reads the frame's root motion out of the pose and decides what happens to it: scripts with
    /// <c>OnAnimatorMove</c> take it from here, and with none the delta moves the object — Unity's default. The
    /// root-motion bone keeps the pose the frame started from, so a walk cycle travels instead of sliding the
    /// skeleton along the ground (<c>docs/avatar.md</c> §7).
    /// </summary>
    internal void AdvanceRootMotion(_animator.Avatar avatar, string rootPath, SkeletonBone rootRow, AnimationPose.BonePose baseline, float step)
    {
        if (!_animator._pose.Contains(rootPath))
        {
            _animator.DeltaPosition = Vector3.Zero;
            _animator.DeltaRotation = Quaternion.Identity;
            _animator._hasRootHistory = false;

            return;
        }

        AnimationPose.BonePose current = _animator._pose.Get(rootPath);

        // Displacement from the T-pose — the frame's root value in the channel §7 names.
        Vector3 position = current.Position - rootRow.Position;
        Quaternion rotation = Quaternion.Multiply(current.Rotation, Quaternion.Conjugate(rootRow.Rotation));

        if (!_animator._hasRootHistory)
        {
            _animator._previousRootPosition = baseline.Position - rootRow.Position;
            _animator._previousRootRotation = Quaternion.Multiply(baseline.Rotation, Quaternion.Conjugate(rootRow.Rotation));
            _animator._hasRootHistory = true;
        }

        // HasTranslationDoF keeps the translation on the skeleton — the description calls it muscle space's own
        // DoF, not root motion — so the translation channel reports nothing for a mover to consume.
        _animator.DeltaPosition = avatar.Description.HasTranslationDoF ? Vector3.Zero : position - _animator._previousRootPosition;
        _animator.DeltaRotation = Quaternion.Multiply(rotation, Quaternion.Conjugate(_animator._previousRootRotation));

        _animator._previousRootPosition = position;
        _animator._previousRootRotation = rotation;

        _animator._pose.Set(
            rootPath,
            avatar.Description.HasTranslationDoF ? current.Position : baseline.Position,
            baseline.Rotation,
            current.Scale);

        if (_animator._warpRemaining > 0f)
        {
            // Motion warping: the delivered translation is the straight line to the target, prorated over the
            // window — the clip keeps its timing and the travel lands exactly (docs/avatar.md §8).
            float share = MathF.Min(1f, step / _animator._warpRemaining);
            Vector3 worldDelta = (_animator._warpTarget - _animator.Transform.WorldPosition) * share;
            _animator.DeltaPosition = Vector3.Transform(worldDelta, Quaternion.Inverse(_animator.Transform.WorldRotation));
            _animator._warpRemaining = MathF.Max(0f, _animator._warpRemaining - step);
        }

        if (_animator.ScriptHooksService.DispatchAnimatorMove())
        {
            return;
        }

        // No script implements OnAnimatorMove, so the delta moves the object. The translation arrived in the
        // object's own frame; the turn composes onto its facing.
        Quaternion facing = _animator.Transform.Rotation;
        _animator.Transform.Position += Vector3.Transform(_animator.DeltaPosition, facing);
        _animator.Transform.Rotation = Quaternion.Multiply(facing, _animator.DeltaRotation);
    }
}
