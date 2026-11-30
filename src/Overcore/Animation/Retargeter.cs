using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// Moves an <see cref="AnimationClip"/> from one rig to another through muscle space. Unity's
/// <c>HumanoidRetargeting</c> job, at the same cut line: the source clip is sampled into a human pose, and that
/// human pose is re-authored onto the target avatar, bone by bone.
/// </summary>
/// <remarks>
/// <para>
/// The output is an ordinary clip keyed to the target avatar's paths — retargeting happens at build time, so a
/// runtime controller only ever sees clips that already speak its rig. Muscles transfer as rotations; proportions
/// do not. A clip authored on a short thick rig plays with the target's arm length and spine height intact,
/// because what moves across is the muscle value, not the local rotation.
/// </para>
/// <para>
/// The root motion rides §7's channel: the source frame's <see cref="HumanPose.DeltaPosition"/>/
/// <see cref="HumanPose.DeltaRotation"/> re-key T-pose-relative onto the target's root-motion bone, so the travel
/// arrives as ordinary curves and the target's animator decides at play time whether it moves the root or the
/// skeleton. Two honest limits: zero-muscle bones the retargeter cannot transfer — fingers, toes on avatars
/// without the toe muscle — stay at the target's T-pose unless the target's own clip drives them, and re-sampling
/// flattens interpolation: the output keys are linear.
/// </para>
/// </remarks>
public static class Retargeter
{
    /// <summary>
    /// Re-authors <paramref name="source"/> onto <paramref name="targetAvatar"/>, extracting through
    /// <paramref name="sourceAvatar"/>. The result is keyed to the target's paths at the source's frame rate and
    /// keeps the source's events, length and wrap mode.
    /// </summary>
    public static AnimationClip Retarget(AnimationClip source, Avatar sourceAvatar, Avatar targetAvatar, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sourceAvatar);
        ArgumentNullException.ThrowIfNull(targetAvatar);

        AnimationClip result = new(name ?? source.Name)
        {
            FrameRate = source.FrameRate,
            WrapMode = source.WrapMode,
            Length = source.Length,
        };

        if (source.IsEmpty)
        {
            return result;
        }

        List<float> times = BuildSampleTimes(source.Length, source.FrameRate);

        // Which target bones get muscle curves: mapped on both sides and muscle-driven. The root motion rides a
        // separate channel (§7).
        Dictionary<HumanBodyBones, string> targetPaths = [];

        foreach (HumanBodyBones bone in Enum.GetValues<HumanBodyBones>())
        {
            if (bone == HumanBodyBones.LastBone)
            {
                continue;
            }

            if (!sourceAvatar.TryGetSkeletonPath(bone, out _))
            {
                continue;
            }

            if (!targetAvatar.TryGetSkeletonPath(bone, out string targetPath))
            {
                continue;
            }

            if (HumanTrait.MuscleCountFor(bone) > 0)
            {
                targetPaths[bone] = targetPath;
            }
        }

        Dictionary<HumanBodyBones, List<(float Time, Quaternion Rotation)>> rotations = [];

        foreach (HumanBodyBones bone in targetPaths.Keys)
        {
            rotations[bone] = [];
        }

        bool hasSourceRoot = sourceAvatar.TryGetRootMotionBone(out _, out _);
        bool hasTargetRoot = targetAvatar.TryGetRootMotionBone(out string targetRootPath, out SkeletonBone targetRoot);
        bool transfersRootMotion = hasSourceRoot && hasTargetRoot;

        List<(float Time, Quaternion Rotation)> rootRotations = [];
        List<(float Time, Vector3 Position)> rootPositions = [];

        AnimationPose sourcePose = new();
        AnimationPose targetPose = new();
        HumanPose humanPose = new();

        foreach (float time in times)
        {
            sourcePose.Clear();
            targetPose.Clear();
            source.SampleAt(time, sourcePose, 1f);

            // Muscles: extract through the source avatar, apply through the target. The same extraction fills the
            // root-motion deltas, which is the channel the hips' travel rides.
            MuscleSpace.Extract(sourcePose, sourceAvatar, humanPose);
            MuscleSpace.Apply(humanPose, targetAvatar, targetPose);

            foreach ((HumanBodyBones bone, string targetPath) in targetPaths)
            {
                rotations[bone].Add((time, targetPose.GetRotation(targetPath)));
            }

            if (transfersRootMotion)
            {
                // The frame's deltas re-key T-pose-relative on the target's own root-motion bone (§7).
                rootRotations.Add((time, MuscleSpace.Compose(targetRoot.Rotation, humanPose.DeltaRotation)));
                rootPositions.Add((time, targetRoot.Position + humanPose.DeltaPosition));
            }
        }

        foreach ((HumanBodyBones bone, string targetPath) in targetPaths)
        {
            AddRotationCurves(result, targetPath, rotations[bone]);
        }

        if (transfersRootMotion)
        {
            AddRotationCurves(result, targetRootPath, rootRotations);
            AddPositionCurves(result, targetRootPath, rootPositions);
        }

        // Events ride across unchanged: they are times on the clip, not bone data.
        foreach (AnimationEvent sourceEvent in source.Events)
        {
            result.AddEvent(new AnimationEvent(sourceEvent.Function, sourceEvent.Time)
            {
                StringParameter = sourceEvent.StringParameter,
                IntParameter = sourceEvent.IntParameter,
                FloatParameter = sourceEvent.FloatParameter,
            });
        }

        return result;
    }

    private static List<float> BuildSampleTimes(float length, float frameRate)
    {
        List<float> times = [];

        if (!(length > 0f) || !float.IsFinite(length))
        {
            times.Add(0f);
            return times;
        }

        float rate = frameRate > 0f && float.IsFinite(frameRate) ? frameRate : 30f;
        int frames = Math.Max(1, (int)MathF.Ceiling(length * rate));

        for (int i = 0; i <= frames; i++)
        {
            times.Add(MathF.Min(i / rate, length));
        }

        return times;
    }

    private static void AddRotationCurves(AnimationClip clip, string path, List<(float Time, Quaternion Rotation)> samples)
    {
        AnimationCurve x = new(path, AnimationProperty.LocalRotation, AnimationAxis.X);
        AnimationCurve y = new(path, AnimationProperty.LocalRotation, AnimationAxis.Y);
        AnimationCurve z = new(path, AnimationProperty.LocalRotation, AnimationAxis.Z);
        AnimationCurve w = new(path, AnimationProperty.LocalRotation, AnimationAxis.W);

        Quaternion previous = Quaternion.Identity;

        foreach ((float time, Quaternion rotation) in samples)
        {
            // Keep each sample in the same hemisphere as the last, so evaluation never slerps the long way round.
            Quaternion value = Quaternion.Dot(previous, rotation) < 0f ? Negate(rotation) : rotation;
            previous = value;

            x.AddKey(time, value.X);
            y.AddKey(time, value.Y);
            z.AddKey(time, value.Z);
            w.AddKey(time, value.W);
        }

        clip.AddCurve(x);
        clip.AddCurve(y);
        clip.AddCurve(z);
        clip.AddCurve(w);
    }

    private static void AddPositionCurves(AnimationClip clip, string path, List<(float Time, Vector3 Position)> samples)
    {
        AnimationCurve x = new(path, AnimationProperty.LocalPosition, AnimationAxis.X);
        AnimationCurve y = new(path, AnimationProperty.LocalPosition, AnimationAxis.Y);
        AnimationCurve z = new(path, AnimationProperty.LocalPosition, AnimationAxis.Z);

        foreach ((float time, Vector3 position) in samples)
        {
            x.AddKey(time, position.X);
            y.AddKey(time, position.Y);
            z.AddKey(time, position.Z);
        }

        clip.AddCurve(x);
        clip.AddCurve(y);
        clip.AddCurve(z);
    }

    private static Quaternion Negate(Quaternion q) => new(-q.X, -q.Y, -q.Z, -q.W);
}
