using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// What <see cref="Avatar.BuildHumanAvatar"/> returns: a valid <see cref="Avatar"/>, or the reasons there is not
/// one. A malformed description is a data error, not an exception — Unity logs and hands back an invalid avatar;
/// an Overcore avatar that exists is valid.
/// </summary>
public sealed class AvatarBuildResult
{
    internal AvatarBuildResult(Avatar? avatar, IReadOnlyList<string> errors)
    {
        Avatar = avatar;
        Errors = errors;
    }

    /// <summary>The built avatar, or null when the description failed validation.</summary>
    public Avatar? Avatar { get; }

    /// <summary>One message per failed rule; empty when <see cref="Avatar"/> is not null.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>Whether the description produced a human avatar.</summary>
    public bool IsHuman => Avatar is not null;
}

/// <summary>
/// A human description validated against a rig: what each human bone is on this skeleton. Unity's <c>Avatar</c>.
/// </summary>
/// <remarks>
/// <para>
/// The avatar is data and queries, never a live rig — which is what keeps it buildable and testable without a
/// scene. The join key to a live <see cref="Skeleton"/> is <see cref="GetSkeletonIndex"/>: the bone's row in the
/// description's T-pose list, resolved from the same hierarchy paths clip curves are addressed by.
/// </para>
/// <para>
/// <see cref="BuildHumanAvatar"/> validates the mapping (docs/avatar.md §4) and refuses to produce an avatar at
/// all when a rule fails; muscle space then turns poses through this mapping in both directions. The effective
/// muscle range — <see cref="GetMuscleRange"/> — resolves each muscle against its bone's
/// <see cref="HumanLimit"/> and the trait defaults.
/// </para>
/// </remarks>
public sealed class Avatar
{
    /// <summary>
    /// Mecanim's minimum: the hips, a spine, a head, and both complete limb chains (upper/lower/hand and
    /// upper/lower/foot). Neck, chest, shoulders, toes, eyes, jaw and fingers are optional, as in Unity.
    /// </summary>
    private static readonly HumanBodyBones[] RequiredBones =
    [
        HumanBodyBones.Hips,
        HumanBodyBones.Spine,
        HumanBodyBones.Head,
        HumanBodyBones.LeftUpperLeg,
        HumanBodyBones.LeftLowerLeg,
        HumanBodyBones.LeftFoot,
        HumanBodyBones.RightUpperLeg,
        HumanBodyBones.RightLowerLeg,
        HumanBodyBones.RightFoot,
        HumanBodyBones.LeftUpperArm,
        HumanBodyBones.LeftLowerArm,
        HumanBodyBones.LeftHand,
        HumanBodyBones.RightUpperArm,
        HumanBodyBones.RightLowerArm,
        HumanBodyBones.RightHand
    ];

    private readonly Dictionary<HumanBodyBones, Binding> _bindings;

    private readonly HumanDescription _description;

    private MuscleAxes? _axes;

    private readonly struct Binding
    {
        public Binding(string path, int skeletonIndex, HumanLimit limit)
        {
            Path = path;
            SkeletonIndex = skeletonIndex;
            Limit = limit;
        }

        public string Path { get; }
        public int SkeletonIndex { get; }
        public HumanLimit Limit { get; }
    }

    private Avatar(string name, HumanDescription description, Dictionary<HumanBodyBones, Binding> bindings)
    {
        Name = name;
        _description = description;
        _bindings = bindings;
    }

    /// <summary>The avatar's name, for the inspector and asset identity.</summary>
    public string Name { get; }

    /// <summary>
    /// The guid of the <c>.avatar</c> asset this avatar was loaded from (or saved to), or empty for one with no
    /// file. A scene links an Animator's avatar by this guid — see <c>docs/animation.md</c> §6.
    /// </summary>
    public string AssetGuid { get; set; } = string.Empty;

    /// <summary>Where the <c>.avatar</c> file lives, as the writer knew it; empty for an avatar with no file.</summary>
    public string AssetPath { get; set; } = string.Empty;

    /// <summary>The description this avatar was built from — the T-pose and the mapping it validates.</summary>
    public HumanDescription Description => _description;

    /// <summary>
    /// The DoF axes this rig's T-pose implies, built once and cached — <see cref="MuscleAxes"/>. Unity bakes these
    /// into the avatar at import; here they are a pure function of the description.
    /// </summary>
    public MuscleAxes Axes => _axes ??= MuscleAxes.Build(this);

    /// <summary>
    /// Validates <paramref name="description"/> as a humanoid rig (docs/avatar.md §4) and binds the mapping.
    /// </summary>
    /// <param name="description">The mapping and the rig's T-pose.</param>
    /// <param name="name">The avatar's name; defaults to <c>Avatar</c>.</param>
    /// <returns>The avatar, or the errors that refused it.</returns>
    public static AvatarBuildResult BuildHumanAvatar(HumanDescription description, string name = "Avatar")
    {
        ArgumentNullException.ThrowIfNull(description);

        List<string> errors = [];

        if (description.Skeleton.Count == 0)
        {
            errors.Add("the description has no skeleton bones.");
            return new AvatarBuildResult(null, errors);
        }

        // Path → row in the description's skeleton list, the join key every later step uses.
        Dictionary<string, int> skeletonIndex = new(StringComparer.Ordinal);

        for (int i = 0; i < description.Skeleton.Count; i++)
        {
            string path = description.Skeleton[i].Name;

            if (!skeletonIndex.TryAdd(path, i))
            {
                errors.Add($"the skeleton lists '{path}' twice.");
            }
        }

        Dictionary<HumanBodyBones, Binding> bindings = [];
        Dictionary<string, HumanBodyBones> boundPaths = new(StringComparer.Ordinal);

        foreach (HumanBone human in description.Human)
        {
            if (!Enum.IsDefined(human.HumanName) || human.HumanName == HumanBodyBones.LastBone)
            {
                errors.Add($"human bone '{(int)human.HumanName}' is not a humanoid bone.");
                continue;
            }

            if (bindings.ContainsKey(human.HumanName))
            {
                errors.Add($"'{HumanTrait.GetBoneName(human.HumanName)}' is mapped twice.");
                continue;
            }

            if (string.IsNullOrEmpty(human.BoneName))
            {
                errors.Add($"'{HumanTrait.GetBoneName(human.HumanName)}' names no skeleton bone.");
                continue;
            }

            if (!skeletonIndex.TryGetValue(human.BoneName, out int row))
            {
                errors.Add($"'{HumanTrait.GetBoneName(human.HumanName)}' maps to '{human.BoneName}', which the skeleton does not have.");
                continue;
            }

            if (boundPaths.TryGetValue(human.BoneName, out HumanBodyBones other))
            {
                errors.Add($"'{HumanTrait.GetBoneName(other)}' and '{HumanTrait.GetBoneName(human.HumanName)}' both map to '{human.BoneName}'.");
                continue;
            }

            bindings.Add(human.HumanName, new Binding(human.BoneName, row, human.Limit));
            boundPaths.Add(human.BoneName, human.HumanName);
        }

        // Rule: every mapped bone descends from the hips. The hips' own path is exempt.
        if (bindings.TryGetValue(HumanBodyBones.Hips, out Binding hips))
        {
            foreach ((HumanBodyBones bone, Binding binding) in bindings)
            {
                if (bone != HumanBodyBones.Hips && !IsUnder(binding.Path, hips.Path))
                {
                    errors.Add($"'{binding.Path}' does not descend from the hips '{hips.Path}'.");
                }
            }
        }

        // Rule: the required set.
        foreach (HumanBodyBones required in RequiredBones)
        {
            if (!bindings.ContainsKey(required))
            {
                errors.Add($"required bone '{HumanTrait.GetBoneName(required)}' is not mapped.");
            }
        }

        // Rule: human chains follow the skeleton's nesting — from each mapped bone up ParentOf to the nearest
        // mapped human ancestor, that ancestor's path must prefix the bone's. Unmapped links are skipped.
        foreach (HumanBodyBones bone in Enum.GetValues<HumanBodyBones>())
        {
            if (bone == HumanBodyBones.LastBone || !bindings.ContainsKey(bone))
            {
                continue;
            }

            HumanBodyBones? ancestor = HumanTrait.ParentOf(bone);

            while (ancestor is not null && !bindings.ContainsKey(ancestor.Value))
            {
                ancestor = HumanTrait.ParentOf(ancestor.Value);
            }

            if (ancestor is not null && !IsUnder(bindings[bone].Path, bindings[ancestor.Value].Path))
            {
                errors.Add(
                    $"'{HumanTrait.GetBoneName(bone)}' is not under its human parent " +
                    $"'{HumanTrait.GetBoneName(ancestor.Value)}' ('{bindings[ancestor.Value].Path}').");
            }
        }

        // Rule: the root motion bone, when named, is in the skeleton.
        if (!string.IsNullOrEmpty(description.RootMotionBoneName) && !skeletonIndex.ContainsKey(description.RootMotionBoneName))
        {
            errors.Add($"root motion bone '{description.RootMotionBoneName}' is not in the skeleton.");
        }

        return errors.Count > 0
            ? new AvatarBuildResult(null, errors)
            : new AvatarBuildResult(new Avatar(name, description, bindings), errors);
    }

    /// <summary>Whether a human bone is mapped on this rig.</summary>
    public bool ContainsBone(HumanBodyBones bone) => _bindings.ContainsKey(bone);

    /// <summary>The mapped human bones, in <see cref="HumanBodyBones"/> order.</summary>
    public IEnumerable<HumanBodyBones> MappedBones
    {
        get
        {
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                HumanBodyBones bone = (HumanBodyBones)i;

                if (_bindings.ContainsKey(bone))
                {
                    yield return bone;
                }
            }
        }
    }

    /// <summary>The skeleton path a human bone is mapped to.</summary>
    /// <exception cref="InvalidOperationException">The bone is not mapped on this rig.</exception>
    public string GetSkeletonPath(HumanBodyBones bone) =>
        _bindings.TryGetValue(bone, out Binding binding)
            ? binding.Path
            : throw new InvalidOperationException($"'{HumanTrait.GetBoneName(bone)}' is not mapped on '{Name}'.");

    /// <summary>The skeleton path a human bone is mapped to, or false when it is not mapped.</summary>
    public bool TryGetSkeletonPath(HumanBodyBones bone, out string path)
    {
        if (_bindings.TryGetValue(bone, out Binding binding))
        {
            path = binding.Path;
            return true;
        }

        path = string.Empty;
        return false;
    }

    /// <summary>
    /// The bone's row in the description's T-pose list — the join key to a live <see cref="Skeleton"/> — or
    /// <c>-1</c> when the bone is not mapped.
    /// </summary>
    public int GetSkeletonIndex(HumanBodyBones bone) =>
        _bindings.TryGetValue(bone, out Binding binding) ? binding.SkeletonIndex : -1;

    /// <summary>
    /// The skeleton bone root motion is read from — <see cref="HumanDescription.RootMotionBoneName"/> when it is
    /// set, the mapped hips otherwise. This is the bone whose translation and facing become the frame's root
    /// motion (§7 of <c>docs/avatar.md</c>), and its T-pose row is the reference that displacement is measured
    /// against.
    /// </summary>
    public bool TryGetRootMotionBone(out string path, out SkeletonBone bone)
    {
        if (!string.IsNullOrEmpty(Description.RootMotionBoneName))
        {
            string named = Description.RootMotionBoneName;
            path = named;
            bone = Description.Skeleton.Find(row => row.Name == named)!;

            return bone is not null;
        }

        if (TryGetSkeletonPath(HumanBodyBones.Hips, out path))
        {
            bone = Description.Skeleton[GetSkeletonIndex(HumanBodyBones.Hips)];
            return true;
        }

        path = string.Empty;
        bone = null!;
        return false;
    }

    /// <summary>
    /// The effective range of one muscle: the mapped bone's <see cref="HumanLimit"/> when
    /// <see cref="HumanLimit.UseDefaultValues"/> is false, <see cref="HumanTrait"/>'s defaults otherwise, and the
    /// defaults for a muscle whose bone is unmapped.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <c>0</c>..<c>HumanTrait.MuscleCount - 1</c>.</exception>
    public void GetMuscleRange(int muscle, out float min, out float max)
    {
        HumanBodyBones bone = HumanTrait.BoneFromMuscle(muscle);
        int dof = muscle - HumanTrait.MuscleFromBone(bone, 0);

        if (_bindings.TryGetValue(bone, out Binding binding) && !binding.Limit.UseDefaultValues)
        {
            min = AxisOf(binding.Limit.Min, dof);
            max = AxisOf(binding.Limit.Max, dof);
            return;
        }

        min = HumanTrait.GetMuscleDefaultMin(muscle);
        max = HumanTrait.GetMuscleDefaultMax(muscle);
    }

    private static float AxisOf(Vector3 value, int dof) => dof switch
    {
        0 => value.X,
        1 => value.Y,
        _ => value.Z
    };

    /// <summary>Whether <paramref name="path"/> is <paramref name="ancestor"/> itself or lives under it.</summary>
    private static bool IsUnder(string path, string ancestor) =>
        path.Equals(ancestor, StringComparison.Ordinal) ||
        path.StartsWith(ancestor + "/", StringComparison.Ordinal);
}
