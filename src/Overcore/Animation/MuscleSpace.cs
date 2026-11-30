using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// The conversion between a hierarchy pose and muscle space: <see cref="Extract"/> turns local bone rotations into
/// the 55 muscle values, <see cref="Apply"/> turns them back. The pivot retargeting runs through — a clip extracted
/// through one avatar and applied through another plays on the other rig.
/// </summary>
/// <remarks>
/// <para>
/// A muscle value is quarter-turns: <c>0</c> is the T-pose and <c>1</c> is a right-handed 90° rotation about the
/// DoF axis <see cref="MuscleAxes"/> derived, clamped to <see cref="Avatar.GetMuscleRange"/>. The DoFs of a bone
/// compose in order — the first muscle's rotation outermost, the twist's innermost — over the bone's T-pose
/// rotation, so a zero pose is exactly the T-pose by construction.
/// </para>
/// <para>
/// The contract the tests measure: <c>Apply(Extract(pose))</c> reproduces the pose on every mapped
/// bone within float epsilon — for poses whose rotations sit inside the muscle ranges. A rotation past a range end
/// is clamped, which is the only lossy direction. At the gimbal (the middle DoF exactly ±90°) the muscle values of
/// the outer two DoFs are not unique; extract picks an in-range decomposition and the <i>pose</i> still
/// round-trips.
/// </para>
/// <para>
/// Positions and scales are not muscle space's: extract reads rotations only and apply writes rotations only, so a
/// pose's layout survives the round trip untouched. A mapped bone the pose does not hold is read as sitting at its
/// T-pose, which contributes zero muscles.
/// </para>
/// </remarks>
public static class MuscleSpace
{
    /// <summary>The rotation a muscle value of one stands for: a quarter turn.</summary>
    public const float QuarterTurn = MathF.PI / 2f;

    /// <summary>
    /// The rotation applying <paramref name="first"/> and then <paramref name="second"/>. Every pose composition
    /// in this layer goes through here; the test suite pins the order. System.Numerics' quaternion product is
    /// written the other way round — its vectors are rows — so the wrapper, not the operator, is the convention.
    /// </summary>
    public static Quaternion Compose(Quaternion first, Quaternion second) => Quaternion.Multiply(second, first);

    /// <summary>
    /// Reads a hierarchy pose's local rotations into muscle values, clamped to the avatar's ranges. Clears
    /// <paramref name="target"/> first, then fills the root-motion deltas: the root-motion bone's translation and
    /// facing, measured from its T-pose (<c>docs/avatar.md</c> §7).
    /// </summary>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static void Extract(AnimationPose source, Avatar avatar, HumanPose target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(avatar);
        ArgumentNullException.ThrowIfNull(target);

        target.Clear();
        MuscleAxes axes = avatar.Axes;

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            int dofCount = HumanTrait.MuscleCountFor(bone);

            if (dofCount == 0)
            {
                continue;
            }

            string path = avatar.GetSkeletonPath(bone);
            Quaternion tPose = GetTPoseRotation(avatar, bone);
            Quaternion local = source.Contains(path) ? source.GetRotation(path) : tPose;

            // The pose's deviation from the T-pose, in the bone's own frame.
            Quaternion delta = Compose(local, Quaternion.Inverse(tPose));
            axes.GetFrameAxes(bone, out Vector3 frame0, out Vector3 frame1, out Vector3 frame2);
            ExtractFrameAngles(delta, frame0, frame1, frame2, out float angle0, out float angle1, out float angle2);
            float[] frameAngles = [angle0, angle1, angle2];

            for (int dof = 0; dof < dofCount; dof++)
            {
                MapDoF(axes, bone, dof, out int slot, out float sign);
                float angle = sign * frameAngles[slot];
                target[HumanTrait.MuscleFromBone(bone, dof)] = angle / QuarterTurn;
            }
        }

        target.ClampTo(avatar);

        // The root motion travels with the frame (§7): the root-motion bone's offset from its T-pose rides the
        // delta fields, so the travel crosses rigs without ever sliding a skeleton.
        if (avatar.TryGetRootMotionBone(out string rootPath, out SkeletonBone rootRow) && source.Contains(rootPath))
        {
            AnimationPose.BonePose root = source.Get(rootPath);
            target.DeltaPosition = root.Position - rootRow.Position;
            target.DeltaRotation = Quaternion.Multiply(root.Rotation, Quaternion.Conjugate(rootRow.Rotation));
        }
    }

    /// <summary>
    /// Writes muscle values into a hierarchy pose as local rotations, clamped to the avatar's ranges. Writes
    /// rotations only — positions and scales stay where the pose had them — except when
    /// <see cref="HumanDescription.HasTranslationDoF"/> says the hips translation is muscle space's own DoF: then
    /// the frame's <see cref="HumanPose.DeltaPosition"/> lands on the root-motion bone's position too (§7).
    /// </summary>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static void Apply(HumanPose source, Avatar avatar, AnimationPose target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(avatar);
        ArgumentNullException.ThrowIfNull(target);

        MuscleAxes axes = avatar.Axes;

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            int dofCount = HumanTrait.MuscleCountFor(bone);

            if (dofCount == 0)
            {
                continue;
            }

            float[] frameAngles = new float[3];

            for (int dof = 0; dof < dofCount; dof++)
            {
                int muscle = HumanTrait.MuscleFromBone(bone, dof);
                avatar.GetMuscleRange(muscle, out float min, out float max);
                float value = Math.Clamp(source[muscle], min, max);

                MapDoF(axes, bone, dof, out int slot, out float sign);
                frameAngles[slot] = sign * value * QuarterTurn;
            }

            axes.GetFrameAxes(bone, out Vector3 frame0, out Vector3 frame1, out Vector3 frame2);

            Quaternion delta = Compose(
                Quaternion.CreateFromAxisAngle(frame0, frameAngles[0]),
                Compose(
                    Quaternion.CreateFromAxisAngle(frame1, frameAngles[1]),
                    Quaternion.CreateFromAxisAngle(frame2, frameAngles[2])));

            Quaternion tPose = GetTPoseRotation(avatar, bone);
            Quaternion local = Compose(delta, tPose);

            string path = avatar.GetSkeletonPath(bone);
            AnimationPose.BonePose current = target.Get(path);
            target.Set(path, current.Position, local, current.Scale);
        }

        // HasTranslationDoF routes the frame's root translation into the skeleton instead of the root-motion
        // channel: muscle space carries the hips translation as a DoF of its own (docs/avatar.md §7).
        if (avatar.Description.HasTranslationDoF && avatar.TryGetRootMotionBone(out string rootPath, out SkeletonBone rootRow))
        {
            AnimationPose.BonePose root = target.Get(rootPath);
            target.Set(rootPath, rootRow.Position + source.DeltaPosition, root.Rotation, root.Scale);
        }
    }

    /// <summary>The bone's T-pose local rotation, straight out of the description.</summary>
    private static Quaternion GetTPoseRotation(Avatar avatar, HumanBodyBones bone)
    {
        int row = avatar.GetSkeletonIndex(bone);

        return row >= 0 ? avatar.Description.Skeleton[row].Rotation : Quaternion.Identity;
    }

    /// <summary>
    /// Which frame axis a DoF turns about, and which way: the axes are fixed per DoF slot and only the sign of the
    /// muscle's positive extreme varies, so the frame stays right-handed and the round trip stays exact.
    /// </summary>
    private static void MapDoF(MuscleAxes axes, HumanBodyBones bone, int dof, out int slot, out float sign)
    {
        Vector3 axis = axes.GetDoFAxis(bone, dof);
        axes.GetFrameAxes(bone, out Vector3 frame0, out Vector3 frame1, out Vector3 frame2);

        slot = 0;
        float best = MathF.Abs(Vector3.Dot(axis, frame0));

        float withFrame1 = MathF.Abs(Vector3.Dot(axis, frame1));

        if (withFrame1 > best)
        {
            slot = 1;
            best = withFrame1;
        }

        if (MathF.Abs(Vector3.Dot(axis, frame2)) > best)
        {
            slot = 2;
        }

        Vector3 chosen = slot switch
        {
            0 => frame0,
            1 => frame1,
            _ => frame2
        };

        sign = Vector3.Dot(axis, chosen) < 0f ? -1f : 1f;
    }

    /// <summary>
    /// The frame-basis angles of a bone's deviation rotation: the three angles whose composition over
    /// (<paramref name="frame0"/>, <paramref name="frame1"/>, <paramref name="frame2"/>) reproduces it. Standard
    /// XYZ Euler extraction over a right-handed frame; the gimbal at angle1 = ±90° degenerates angle0/angle2 into
    /// their sum or difference and the split keeps both inside a quarter turn.
    /// </summary>
    private static void ExtractFrameAngles(
        Quaternion delta,
        Vector3 frame0,
        Vector3 frame1,
        Vector3 frame2,
        out float angle0,
        out float angle1,
        out float angle2)
    {
        // K[i][j] = dot(frame_i, delta(frame_j)): the deviation matrix in the frame's basis. The extraction
        // formulas are the standard ones for "rotate about frame0, then frame1, then frame2".
        float k00 = Vector3.Dot(frame0, Vector3.Transform(frame0, delta));
        float k10 = Vector3.Dot(frame1, Vector3.Transform(frame0, delta));
        float k11 = Vector3.Dot(frame1, Vector3.Transform(frame1, delta));
        float k12 = Vector3.Dot(frame1, Vector3.Transform(frame2, delta));
        float k20 = Vector3.Dot(frame2, Vector3.Transform(frame0, delta));
        float k21 = Vector3.Dot(frame2, Vector3.Transform(frame1, delta));
        float k22 = Vector3.Dot(frame2, Vector3.Transform(frame2, delta));

        angle1 = MathF.Asin(Math.Clamp(-k20, -1f, 1f));

        if (MathF.Abs(k20) < 0.9999995f)
        {
            angle0 = MathF.Atan2(k21, k22);
            angle2 = MathF.Atan2(k10, k00);
            return;
        }

        // Gimbal: angle0 and angle2 collapse into one free rotation. Recover it whole, then split it back across
        // both DoFs so each stays inside a quarter turn and the pose is reproduced exactly.
        float free = k20 < 0f
            ? MathF.Atan2(k12, k11)   // angle1 = +90°: the free rotation is angle2 - angle0.
            : MathF.Atan2(-k12, k11); // angle1 = -90°: the free rotation is angle2 + angle0.

        angle0 = 0f;
        angle2 = Math.Clamp(free, -QuarterTurn, QuarterTurn);

        if (k20 < 0f)
        {
            angle0 = angle2 - free;
        }
        else
        {
            angle0 = free - angle2;
        }
    }
}
