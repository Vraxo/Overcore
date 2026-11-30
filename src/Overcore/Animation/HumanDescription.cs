using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// One humanoid bone's degree-of-freedom range, in muscle units: the <c>X</c>/<c>Y</c>/<c>Z</c> axes are the bone's
/// DoF 0/1/2 — <c>X</c> is the bone's first muscle. Unity's <c>HumanLimit</c>.
/// </summary>
/// <remarks>
/// <see cref="UseDefaultValues"/> defers to <see cref="HumanTrait.GetMuscleDefaultMin"/>/
/// <see cref="HumanTrait.GetMuscleDefaultMax"/>; otherwise <see cref="Min"/>/<see cref="Max"/> are the range.
/// <see cref="Length"/> and <see cref="Axis"/> feed muscle-axis derivation in <c>docs/avatar.md</c> §8 and are
/// accepted, not yet consumed.
/// </remarks>
public class HumanLimit
{
    /// <summary>When true, the trait defaults win over <see cref="Min"/>/<see cref="Max"/>. Defaults to true.</summary>
    public bool UseDefaultValues { get; set; } = true;

    /// <summary>The low end per DoF axis, in muscle units. Only read when <see cref="UseDefaultValues"/> is false.</summary>
    public Vector3 Min { get; set; } = new(-1f, -1f, -1f);

    /// <summary>The high end per DoF axis, in muscle units. Only read when <see cref="UseDefaultValues"/> is false.</summary>
    public Vector3 Max { get; set; } = new(1f, 1f, 1f);

    /// <summary>The bone's length hint for muscle-axis derivation (§8). Reserved.</summary>
    public float Length { get; set; }

    /// <summary>The bone's axis hint for muscle-axis derivation (§8). Reserved.</summary>
    public Vector3 Axis { get; set; }
}

/// <summary>
/// One mapping row: the human bone, the skeleton bone it is, and its DoF range. Unity's <c>HumanBone</c>.
/// </summary>
/// <remarks>
/// <see cref="BoneName"/> is a <b>hierarchy path</b> — the same address clip curves use
/// (<c>"Hips/LeftUpLeg"</c>, <c>docs/animation.md</c> §2) — not a bare transform name. Unity resolves names
/// against a live <c>GameObject</c>; a description is pure data and stays testable without a scene.
/// </remarks>
public class HumanBone
{
    /// <summary>The human bone this row maps.</summary>
    public HumanBodyBones HumanName { get; set; }

    /// <summary>The skeleton path the human bone is. Empty until a rig fills it in.</summary>
    public string BoneName { get; set; } = string.Empty;

    /// <summary>The bone's DoF range in muscle units.</summary>
    public HumanLimit Limit { get; set; } = new();
}

/// <summary>
/// One bone of the rig's T-pose, as local TRS, addressed by the same hierarchy path the mapping uses. Unity's
/// <c>SkeletonBone</c>.
/// </summary>
public class SkeletonBone
{
    /// <summary>The bone's hierarchy path, e.g. <c>"Hips/Spine/Chest"</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The bone's local position at the T-pose.</summary>
    public Vector3 Position { get; set; }

    /// <summary>The bone's local rotation at the T-pose.</summary>
    public Quaternion Rotation { get; set; } = Quaternion.Identity;

    /// <summary>The bone's local scale at the T-pose.</summary>
    public Vector3 Scale { get; set; } = Vector3.One;
}

/// <summary>
/// The humanoid rig description: what a human bone is on this rig, and what the rig's T-pose looks like. Unity's
/// <c>HumanDescription</c> — the argument <c>AvatarBuilder.BuildHumanAvatar</c> takes.
/// </summary>
/// <remarks>
/// <para>
/// Field for field this is Unity's description, with bones named by hierarchy path instead of transform name
/// (<see cref="HumanBone"/>). The twist, stretch and spacing fields mirror Mecanim's meaning — how much of a
/// twist muscle is distributed up the limb, how much a bent limb stretches, foot separation — and are accepted
/// until <c>docs/avatar.md</c> §8's twist distribution consumes them. <see cref="HasTranslationDoF"/> is §7's.
/// </para>
/// <para>
/// The description is data only. <see cref="Avatar.BuildHumanAvatar"/> is the step that validates it and binds it
/// into something a pose can be extracted through.
/// </para>
/// </remarks>
public class HumanDescription
{
    /// <summary>The bone mapping, one row per mapped human bone.</summary>
    public List<HumanBone> Human { get; set; } = [];

    /// <summary>The rig's T-pose, one row per skeleton bone, in path addresses.</summary>
    public List<SkeletonBone> Skeleton { get; set; } = [];

    /// <summary>How much of the upper arm's twist is distributed down to the forearm. Mecanim default <c>0.5</c>. §8.</summary>
    public float UpperArmTwist { get; set; } = 0.5f;

    /// <summary>How much of the forearm's twist is distributed down to the hand. Mecanim default <c>0.5</c>. §8.</summary>
    public float LowerArmTwist { get; set; } = 0.5f;

    /// <summary>How much of the upper leg's twist is distributed down to the lower leg. Mecanim default <c>0.5</c>. §8.</summary>
    public float UpperLegTwist { get; set; } = 0.5f;

    /// <summary>How much of the lower leg's twist is distributed down to the foot. Mecanim default <c>0.5</c>. §8.</summary>
    public float LowerLegTwist { get; set; } = 0.5f;

    /// <summary>Bend compensation for a stretched arm. Mecanim default <c>0.05</c>. §8.</summary>
    public float ArmStretch { get; set; } = 0.05f;

    /// <summary>Bend compensation for a stretched leg. Mecanim default <c>0.05</c>. §8.</summary>
    public float LegStretch { get; set; } = 0.05f;

    /// <summary>Foot separation correction. Mecanim default <c>0</c>. §8.</summary>
    public float FeetSpacing { get; set; }

    /// <summary>Whether the root carries translation DoF. §7.</summary>
    public bool HasTranslationDoF { get; set; }

    /// <summary>
    /// The skeleton path root motion is extracted from — normally the hips. Empty means "let the root motion
    /// increment decide" (§7).
    /// </summary>
    public string RootMotionBoneName { get; set; } = string.Empty;
}
