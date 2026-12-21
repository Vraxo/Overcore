using Overcore.Core;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Collects and evaluates every <see cref="RigConstraint"/> in its subtree, once per animation step,
/// after the <see cref="Animator"/> (and any <see cref="AnimationPlayer"/>) has written the frame's
/// pose and before scripts see it in <c>LateUpdate</c> — Unity Animation Rigging's
/// <c>RigBuilder</c>, including its job-per-frame placement, with one deliberate addition: an
/// iteration count. Unity runs each rig once, so a chain of fractional aims lands wherever one pass
/// leaves it; a builder here can re-run the whole rig against its own output, which is what brings a
/// spine chain onto its aim direction the way a hand-tuned aim layer converges. See
/// <c>docs/rigging.md</c>.
/// </summary>
/// <remarks>
/// <para>
/// The builder owns the rig's frame hygiene. Before it applies anything it snapshots the local pose
/// of every bone any active constraint drives (the constraint's <see cref="RigConstraint.DrivenTransforms"/>),
/// and the scene's animation step restores those locals before the next frame's animation is sampled —
/// the same capture/restore the Animator's legacy IK pass performs, extended to arbitrary bones. A rig
/// therefore never leaks into a clip's baseline, never accumulates across frames, and a constraint
/// switched off mid-game hands the bone back to the clip on the next frame.
/// </para>
/// <para>
/// Constraints are collected from the builder's subtree in hierarchy order, then stably sorted by
/// <see cref="RigConstraint.Order"/>. The collection is cached: call <see cref="RefreshConstraints"/>
/// after adding or removing a constraint at runtime. An empty collection is retried on the next
/// evaluation, which is what lets a rig assembled after the builder awoke still find its constraints;
/// destroying a collected constraint likewise triggers a recollection.
/// </para>
/// </remarks>
public sealed class RigBuilder : Component
{
    private readonly List<RigConstraint> _constraints = [];
    private readonly List<FrameBone> _frameBones = [];
    private readonly HashSet<Transform> _snapshotSeen = [];
    private bool _collected;
    private float _weight = 1f;
    private int _iterations = 1;

    private readonly record struct FrameBone(Transform Bone, Vector3 Position, Quaternion Rotation, Vector3 Scale);

    /// <summary>The builder's own multiplier over every constraint it evaluates. Zero mutes the rig.</summary>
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
    /// How many times the whole rig re-runs against its own output each frame. One is Unity's count;
    /// a fractional chain aim (spine bones each taking a share of the remaining error) converges over
    /// two or three — the pass count a hand-written aim layer runs to land a weapon on its crosshair.
    /// </summary>
    public int Iterations
    {
        get => _iterations;
        set => _iterations = Math.Clamp(value, 1, 64);
    }

    /// <summary>The constraints this builder collected, in evaluation order.</summary>
    public IReadOnlyList<RigConstraint> Constraints => _constraints;

    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _constraints.Clear();
        _frameBones.Clear();
        _snapshotSeen.Clear();
        _collected = false;
    }

    /// <summary>
    /// Hands every driven bone back to the pose the animation last wrote, and forgets the snapshot.
    /// The scene's animation step calls this before sampling the next frame; calling it by hand is how
    /// a custom pipeline (an editor scrubber, an offline baker) re-evaluates a rig from a clean pose.
    /// </summary>
    public void RestoreFrame()
    {
        foreach (FrameBone bone in _frameBones)
        {
            bone.Bone.Position = bone.Position;
            bone.Bone.Rotation = bone.Rotation;
            bone.Bone.Scale = bone.Scale;
        }

        _frameBones.Clear();
        _snapshotSeen.Clear();
    }

    /// <summary>
    /// Evaluates the rig once on the current pose: restores last frame's snapshot if one is held,
    /// snapshots the driven bones as the animation left them now, then runs every active constraint
    /// <see cref="Iterations"/> times. The scene's animation step drives this between the animation
    /// sampling and <c>LateUpdate</c>; evaluating by hand gives the same result as long as each call
    /// follows a pose the animation wrote, because the restore at the top of the call is what keeps
    /// two evaluations of the same pose identical.
    /// </summary>
    public void Evaluate()
    {
        if (GameObject is null || IsDestroyed || !Enabled)
        {
            return;
        }

        EnsureConstraints();
        if (_constraints.Count == 0)
        {
            return;
        }

        RestoreFrame();

        _snapshotSeen.Clear();
        foreach (RigConstraint constraint in _constraints)
        {
            if (!IsUsable(constraint))
            {
                continue;
            }

            foreach (Transform bone in constraint.DrivenTransforms())
            {
                if (bone is not null && _snapshotSeen.Add(bone))
                {
                    _frameBones.Add(new FrameBone(bone, bone.Position, bone.Rotation, bone.Scale));
                }
            }
        }

        if (_frameBones.Count == 0)
        {
            return;
        }

        for (int iteration = 0; iteration < _iterations; iteration++)
        {
            foreach (RigConstraint constraint in _constraints)
            {
                if (!IsUsable(constraint))
                {
                    continue;
                }

                float effective = EffectiveWeight(constraint);
                if (effective <= 0f)
                {
                    continue;
                }

                constraint.ApplyConstraint(this, effective);
            }
        }
    }

    /// <summary>
    /// Recollects the constraints under this builder, in hierarchy order stably sorted by
    /// <see cref="RigConstraint.Order"/>. Call after adding or removing a constraint at runtime; the
    /// scene step otherwise recollects only from an empty or destroyed collection.
    /// </summary>
    public void RefreshConstraints()
    {
        _constraints.Clear();
        _collected = true;

        if (GameObject is not null)
        {
            Collect(Transform);
        }

        // OrderBy is stable, so constraints that share an Order keep their hierarchy order: a spine
        // constraint collected before the arm hanging from it still runs first.
        List<RigConstraint> ordered = _constraints.OrderBy(constraint => constraint.Order).ToList();
        _constraints.Clear();
        _constraints.AddRange(ordered);
    }

    /// <summary>
    /// Restores the driven bones when the rig switches off, so a disabled builder leaves the pose the
    /// animation wrote for this frame rather than the rig's last bend.
    /// </summary>
    public override void OnDisable() => RestoreFrame();

    /// <summary>The scale the animation left on a driven bone this frame, before the rig touched it.</summary>
    internal bool TryGetSnapshotScale(Transform bone, out Vector3 scale)
    {
        foreach (FrameBone frameBone in _frameBones)
        {
            if (ReferenceEquals(frameBone.Bone, bone))
            {
                scale = frameBone.Scale;
                return true;
            }
        }

        scale = Vector3.One;
        return false;
    }

    /// <summary>Depth-first walk of the subtree, appending every constraint in hierarchy order.</summary>
    private void Collect(Transform root)
    {
        void Visit(Transform transform)
        {
            foreach (RigConstraint constraint in transform.GameObject.GetComponents<RigConstraint>())
            {
                _constraints.Add(constraint);
            }

            foreach (Transform child in transform.Children)
            {
                Visit(child);
            }
        }

        Visit(root);
    }

    private void EnsureConstraints()
    {
        if (!_collected || _constraints.Count == 0 || _constraints.Exists(constraint => constraint.IsDestroyed))
        {
            RefreshConstraints();
        }
    }

    private static bool IsUsable(RigConstraint constraint) =>
        constraint.Enabled && !constraint.IsDestroyed && constraint.Weight > 0f && constraint.GameObject is not null;

    /// <summary>
    /// This constraint's weight, its nearest <see cref="Rig"/> layer's weight, and the builder's,
    /// folded together and clamped — the one number a solver ever sees.
    /// </summary>
    private float EffectiveWeight(RigConstraint constraint)
    {
        float layer = constraint.GameObject?.GetComponentInParent<Rig>() is { } rig
            ? Math.Clamp(rig.Weight, 0f, 1f)
            : 1f;
        return Math.Clamp(constraint.Weight * layer * _weight, 0f, 1f);
    }
}
