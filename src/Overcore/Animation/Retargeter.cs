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
/// Two honest limits. The hips carry zero muscles, so their motion is transferred T-pose-relative instead: the
/// rotation offset from the source's T-pose rotation, plus the position offset from the source's T-pose position —
/// the walk bob keeps its source amplitude, since true root motion (§7 of <c>docs/avatar.md</c>) has not landed.
/// Zero-muscle bones the retargeter cannot transfer — fingers, toes on avatars without the toe muscle — stay at
/// the target's T-pose unless the target's own clip drives them. Re-sampling also flattens interpolation: the
/// output keys are linear.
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

        // Which target bones get curves: mapped on both sides, and either muscle-driven or the hips.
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

            if (HumanTrait.MuscleCountFor(bone) > 0 || bone == HumanBodyBones.Hips)
            {
                targetPaths[bone] = targetPath;
            }
        }

        Dictionary<HumanBodyBones, List<(float Time, Quaternion Rotation)>> rotations = [];
        List<(float Time, Vector3 Position)>? hipsPositions = null;

        foreach (HumanBodyBones bone in targetPaths.Keys)
        {
            rotations[bone] = [];
        }

        if (targetPaths.ContainsKey(HumanBodyBones.Hips))
        {
            hipsPositions = [];
        }

        AnimationPose sourcePose = new();
        AnimationPose targetPose = new();
        HumanPose humanPose = new();

        foreach (float time in times)
        {
            sourcePose.Clear();
            targetPose.Clear();
            source.SampleAt(time, sourcePose, 1f);

            // Muscles: extract through the source avatar, apply through the target.
            MuscleSpace.Extract(sourcePose, sourceAvatar, humanPose);
            MuscleSpace.Apply(humanPose, targetAvatar, targetPose);

            foreach ((HumanBodyBones bone, string targetPath) in targetPaths)
            {
                if (HumanTrait.MuscleCountFor(bone) > 0)
                {
                    rotations[bone].Add((time, targetPose.GetRotation(targetPath)));
                }
                else if (bone == HumanBodyBones.Hips)
                {
                    // The hips carry no muscles: transfer T-pose-relative (docs/avatar.md §6, until §7).
                    sourceAvatar.TryGetSkeletonPath(bone, out string sourcePath);
                    Quaternion sourceT = sourceAvatar.Description.Skeleton[sourceAvatar.GetSkeletonIndex(bone)].Rotation;
                    Quaternion targetT = targetAvatar.Description.Skeleton[targetAvatar.GetSkeletonIndex(bone)].Rotation;
                    Quaternion delta = Quaternion.Multiply(sourcePose.GetRotation(sourcePath), Quaternion.Conjugate(sourceT));
                    Vector3 positionDelta = sourcePose.Get(sourcePath).Position - sourceAvatar.Description.Skeleton[sourceAvatar.GetSkeletonIndex(bone)].Position;

                    rotations[bone].Add((time, Quaternion.Multiply(delta, targetT)));
                    hipsPositions!.Add((time, targetAvatar.Description.Skeleton[targetAvatar.GetSkeletonIndex(bone)].Position + positionDelta));
                }
            }
        }

        foreach ((HumanBodyBones bone, string targetPath) in targetPaths)
        {
            AddRotationCurves(result, targetPath, rotations[bone]);

            if (bone == HumanBodyBones.Hips && hipsPositions is not null)
            {
                AddPositionCurves(result, targetPath, hipsPositions);
            }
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
