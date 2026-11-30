using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// Building an avatar is string and table arithmetic over the description: every validation rule refuses the
/// mapping with its own message, and a valid avatar answers join-key and muscle-range questions exactly. The happy
/// path is a minimal 15-bone humanoid — Mecanim's required set and nothing else.
/// </summary>
public class AvatarTests
{
    [Fact]
    public void Build_ProducesAnAvatar_ForAMinimalHumanoid()
    {
        HumanDescription description = MinimalHumanoid();

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.IsHuman.Should().BeTrue();
        result.Errors.Should().BeEmpty();
        result.Avatar.Should().NotBeNull();

        Avatar avatar = result.Avatar!;
        avatar.Name.Should().Be("Avatar");

        foreach (HumanBodyBones bone in RequiredSet())
        {
            avatar.ContainsBone(bone).Should().BeTrue($"{HumanTrait.GetBoneName(bone)} is in the minimal rig");
        }

        avatar.ContainsBone(HumanBodyBones.LeftToes).Should().BeFalse();
        avatar.GetSkeletonIndex(HumanBodyBones.Hips).Should().Be(0);
        avatar.GetSkeletonPath(HumanBodyBones.LeftLowerArm).Should().Be("Hips/Spine/LeftUpperArm/LeftLowerArm");
    }

    [Fact]
    public void Build_UsesTheGivenName()
    {
        AvatarBuildResult result = Avatar.BuildHumanAvatar(MinimalHumanoid(), "Hero");

        result.Avatar!.Name.Should().Be("Hero");
    }

    [Fact]
    public void Build_Refuses_AnEmptySkeleton()
    {
        HumanDescription description = MinimalHumanoid();
        description.Skeleton.Clear();

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().ContainSingle().Which.Should().Be("the description has no skeleton bones.");
    }

    [Fact]
    public void Build_Refuses_ADuplicateSkeletonRow()
    {
        HumanDescription description = MinimalHumanoid();
        description.Skeleton.Add(new SkeletonBone { Name = "Hips" });

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "the skeleton lists 'Hips' twice.");
    }

    [Fact]
    public void Build_Refuses_AHumanBoneMappedTwice()
    {
        HumanDescription description = MinimalHumanoid();
        description.Human.Add(new HumanBone { HumanName = HumanBodyBones.LeftUpperLeg, BoneName = "Hips/LeftUpperLeg" });

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "'LeftUpperLeg' is mapped twice.");
    }

    [Fact]
    public void Build_Refuses_AnEmptyBoneName()
    {
        HumanDescription description = MinimalHumanoid();
        description.Human.Find(human => human.HumanName == HumanBodyBones.Spine)!.BoneName = string.Empty;

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "'Spine' names no skeleton bone.");
    }

    [Fact]
    public void Build_Refuses_APathTheSkeletonDoesNotHave()
    {
        HumanDescription description = MinimalHumanoid();
        description.Human.Find(human => human.HumanName == HumanBodyBones.Head)!.BoneName = "Hips/Neck";

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "'Head' maps to 'Hips/Neck', which the skeleton does not have.");
    }

    [Fact]
    public void Build_Refuses_TwoBonesSharingOneSkeletonBone()
    {
        HumanDescription description = MinimalHumanoid();
        Map(description, HumanBodyBones.LeftToes, "Hips/LeftUpperLeg/LeftLowerLeg/LeftFoot");

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "'LeftFoot' and 'LeftToes' both map to 'Hips/LeftUpperLeg/LeftLowerLeg/LeftFoot'.");
    }

    [Fact]
    public void Build_Refuses_AnUndefinedHumanBone()
    {
        HumanDescription description = MinimalHumanoid();
        description.Human.Add(new HumanBone { HumanName = (HumanBodyBones)57, BoneName = "Hips" });

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "human bone '57' is not a humanoid bone.");
    }

    [Fact]
    public void Build_Refuses_ABoneThatDoesNotDescendFromTheHips()
    {
        HumanDescription description = MinimalHumanoid();
        description.Human.RemoveAll(human => human.HumanName == HumanBodyBones.LeftUpperLeg);
        Map(description, HumanBodyBones.LeftUpperLeg, "Root/LeftUpperLeg");

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "'Root/LeftUpperLeg' does not descend from the hips 'Hips'.");
    }

    [Fact]
    public void Build_Refuses_AMissingRequiredBone()
    {
        HumanDescription description = MinimalHumanoid();
        description.Human.RemoveAll(human => human.HumanName == HumanBodyBones.LeftHand);

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "required bone 'LeftHand' is not mapped.");
    }

    [Fact]
    public void Build_Refuses_AHumanChainThatDoesNotFollowTheSkeleton()
    {
        // The foot moves under the hips directly: still a child of the hips, but no longer under the lower leg.
        HumanDescription description = MinimalHumanoid();
        description.Human.RemoveAll(human => human.HumanName == HumanBodyBones.LeftFoot);
        Map(description, HumanBodyBones.LeftFoot, "Hips/LeftFoot");

        AvatarBuildResult result = Avatar.BuildHumanAvatar(description);

        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error == "'LeftFoot' is not under its human parent 'LeftLowerLeg' ('Hips/LeftUpperLeg/LeftLowerLeg').");
    }

    [Fact]
    public void Build_ChecksTheRootMotionBone_AgainstTheSkeleton()
    {
        HumanDescription description = MinimalHumanoid();
        description.RootMotionBoneName = "Root";

        AvatarBuildResult missing = Avatar.BuildHumanAvatar(description);

        missing.Avatar.Should().BeNull();
        missing.Errors.Should().Contain(error => error == "root motion bone 'Root' is not in the skeleton.");

        description.RootMotionBoneName = "Hips";

        AvatarBuildResult present = Avatar.BuildHumanAvatar(description);

        present.IsHuman.Should().BeTrue();
    }

    [Fact]
    public void MappedBones_ComeBackInEnumOrder()
    {
        Avatar avatar = Avatar.BuildHumanAvatar(MinimalHumanoid()).Avatar!;

        avatar.MappedBones.Should().Equal(
            HumanBodyBones.Hips,
            HumanBodyBones.LeftUpperLeg,
            HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg,
            HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot,
            HumanBodyBones.RightFoot,
            HumanBodyBones.Spine,
            HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm,
            HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftLowerArm,
            HumanBodyBones.RightLowerArm,
            HumanBodyBones.LeftHand,
            HumanBodyBones.RightHand);
    }

    [Fact]
    public void GetSkeletonPath_Throws_ForAnUnmappedBone()
    {
        Avatar avatar = Avatar.BuildHumanAvatar(MinimalHumanoid()).Avatar!;

        Action unmapped = () => avatar.GetSkeletonPath(HumanBodyBones.LeftToes);
        unmapped.Should().Throw<InvalidOperationException>();

        avatar.TryGetSkeletonPath(HumanBodyBones.LeftToes, out _).Should().BeFalse();
        avatar.GetSkeletonIndex(HumanBodyBones.LeftToes).Should().Be(-1);
    }

    [Fact]
    public void GetMuscleRange_UsesTheTraitDefaults_WhenTheLimitDefers()
    {
        Avatar avatar = Avatar.BuildHumanAvatar(MinimalHumanoid()).Avatar!;

        // LeftUpperLeg is mapped, but its limit defers: the trait default, [-1, 1].
        avatar.GetMuscleRange(21, out float min, out float max);

        min.Should().Be(-1f);
        max.Should().Be(1f);
    }

    [Fact]
    public void GetMuscleRange_ReadsAuthoredLimits_PerDoFAxis()
    {
        HumanDescription description = MinimalHumanoid();
        HumanBone thigh = description.Human.Find(human => human.HumanName == HumanBodyBones.LeftUpperLeg)!;
        thigh.Limit.UseDefaultValues = false;
        thigh.Limit.Min = new Vector3(-0.5f, -0.25f, -1f);
        thigh.Limit.Max = new Vector3(1f, 1f, 0.5f);

        Avatar avatar = Avatar.BuildHumanAvatar(description).Avatar!;

        // The limit's X/Y/Z axes are DoF 0/1/2 — muscle 21/22/23 on the left upper leg.
        avatar.GetMuscleRange(21, out float frontBackMin, out float frontBackMax);
        avatar.GetMuscleRange(22, out float inOutMin, out float inOutMax);
        avatar.GetMuscleRange(23, out float twistMin, out float twistMax);

        frontBackMin.Should().Be(-0.5f);
        frontBackMax.Should().Be(1f);
        inOutMin.Should().Be(-0.25f);
        inOutMax.Should().Be(1f);
        twistMin.Should().Be(-1f);
        twistMax.Should().Be(0.5f);
    }

    [Fact]
    public void GetMuscleRange_KeepsTheDefaults_ForAnUnmappedBone()
    {
        // No jaw in the minimal rig, and jaw close is a one-way muscle: [0, 1] even unmapped.
        Avatar avatar = Avatar.BuildHumanAvatar(MinimalHumanoid()).Avatar!;

        avatar.GetMuscleRange(19, out float min, out float max);

        min.Should().Be(0f);
        max.Should().Be(1f);
    }

    /// <summary>Mecanim's required set and nothing else, chained the way a rig chains.</summary>
    private static HumanDescription MinimalHumanoid()
    {
        HumanDescription description = new();

        Map(description, HumanBodyBones.Hips, "Hips");
        Map(description, HumanBodyBones.Spine, "Hips/Spine");
        Map(description, HumanBodyBones.Head, "Hips/Spine/Head");

        Map(description, HumanBodyBones.LeftUpperLeg, "Hips/LeftUpperLeg");
        Map(description, HumanBodyBones.LeftLowerLeg, "Hips/LeftUpperLeg/LeftLowerLeg");
        Map(description, HumanBodyBones.LeftFoot, "Hips/LeftUpperLeg/LeftLowerLeg/LeftFoot");

        Map(description, HumanBodyBones.RightUpperLeg, "Hips/RightUpperLeg");
        Map(description, HumanBodyBones.RightLowerLeg, "Hips/RightUpperLeg/RightLowerLeg");
        Map(description, HumanBodyBones.RightFoot, "Hips/RightUpperLeg/RightLowerLeg/RightFoot");

        Map(description, HumanBodyBones.LeftUpperArm, "Hips/Spine/LeftUpperArm");
        Map(description, HumanBodyBones.LeftLowerArm, "Hips/Spine/LeftUpperArm/LeftLowerArm");
        Map(description, HumanBodyBones.LeftHand, "Hips/Spine/LeftUpperArm/LeftLowerArm/LeftHand");

        Map(description, HumanBodyBones.RightUpperArm, "Hips/Spine/RightUpperArm");
        Map(description, HumanBodyBones.RightLowerArm, "Hips/Spine/RightUpperArm/RightLowerArm");
        Map(description, HumanBodyBones.RightHand, "Hips/Spine/RightUpperArm/RightLowerArm/RightHand");

        return description;
    }

    /// <summary>Maps a human bone and makes sure the skeleton carries a row for the path.</summary>
    private static void Map(HumanDescription description, HumanBodyBones bone, string path)
    {
        description.Human.Add(new HumanBone { HumanName = bone, BoneName = path });

        if (!description.Skeleton.Any(skeletonBone => skeletonBone.Name == path))
        {
            description.Skeleton.Add(new SkeletonBone { Name = path });
        }
    }

    private static HumanBodyBones[] RequiredSet() =>
    [
        HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Head,
        HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
        HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
        HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
        HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand
    ];
}
