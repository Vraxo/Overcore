using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The auto-mapper's guesses: Mixamo and Biped prefixes, Unreal ordinals, side markers at either end — and the
/// places it deliberately stays quiet (a side-less arm, fingers).
/// </summary>
public class HumanoidAutoMapperTests
{
    [Fact]
    public void Propose_ReadsMixamoNames()
    {
        HumanDescription description = HumanoidAutoMapper.Propose(MixamoRows());

        Mapped(description, HumanBodyBones.Hips).Should().Be("mixamorig:Hips");
        Mapped(description, HumanBodyBones.Spine).Should().Be("mixamorig:Hips/mixamorig:Spine");
        Mapped(description, HumanBodyBones.Chest).Should().Be("mixamorig:Hips/mixamorig:Spine/mixamorig:Spine1");
        Mapped(description, HumanBodyBones.UpperChest).Should().Be("mixamorig:Hips/mixamorig:Spine/mixamorig:Spine1/mixamorig:Spine2");
        Mapped(description, HumanBodyBones.Neck).Should().EndWith("mixamorig:Neck");
        Mapped(description, HumanBodyBones.Head).Should().EndWith("mixamorig:Head");
        Mapped(description, HumanBodyBones.LeftShoulder).Should().EndWith("mixamorig:LeftShoulder");
        Mapped(description, HumanBodyBones.LeftUpperArm).Should().EndWith("mixamorig:LeftArm");
        Mapped(description, HumanBodyBones.LeftLowerArm).Should().EndWith("mixamorig:LeftForeArm");
        Mapped(description, HumanBodyBones.LeftHand).Should().EndWith("mixamorig:LeftHand");
        Mapped(description, HumanBodyBones.RightUpperArm).Should().EndWith("mixamorig:RightArm");
        Mapped(description, HumanBodyBones.LeftUpperLeg).Should().EndWith("mixamorig:LeftUpLeg");
        Mapped(description, HumanBodyBones.LeftLowerLeg).Should().EndWith("mixamorig:LeftLeg");
        Mapped(description, HumanBodyBones.LeftFoot).Should().EndWith("mixamorig:LeftFoot");
        Mapped(description, HumanBodyBones.LeftToes).Should().EndWith("mixamorig:LeftToeBase");
        Mapped(description, HumanBodyBones.RightLowerLeg).Should().EndWith("mixamorig:RightLeg");
    }

    [Fact]
    public void Propose_FillsSpineChestUpperChestDownTheOrdinals()
    {
        // Unreal's spine_01/02/03 is the interesting case: one chain, three slots, ordinal order wins over
        // whatever order the rows arrive in.
        List<SkeletonBone> rows =
        [
            Row("pelvis"),
            Row("spine_03"),
            Row("spine_01"),
            Row("spine_02"),
            Row("neck_01", "spine_03"),
            Row("head", "neck_01"),
        ];

        HumanDescription description = HumanoidAutoMapper.Propose(rows);

        Mapped(description, HumanBodyBones.Hips).Should().Be("pelvis");
        Mapped(description, HumanBodyBones.Spine).Should().Be("spine_01");
        Mapped(description, HumanBodyBones.Chest).Should().Be("spine_02");
        Mapped(description, HumanBodyBones.UpperChest).Should().Be("spine_03");
        Mapped(description, HumanBodyBones.Neck).Should().EndWith("neck_01");
        Mapped(description, HumanBodyBones.Head).Should().EndWith("head");
    }

    [Fact]
    public void Propose_ReadsSideMarkersAtEitherEnd()
    {
        List<SkeletonBone> rows =
        [
            Row("pelvis"),
            Row("spine_01", "pelvis"),
            Row("head", "spine_01"),
            Row("clavicle_l", "spine_01"),
            Row("upperarm_l", "clavicle_l"),
            Row("lowerarm_r", "clavicle_r"),
            Row("hand_r", "lowerarm_r"),
            Row("thigh_l", "pelvis"),
            Row("calf_l", "thigh_l"),
            Row("foot_r", "thigh_r"),
            Row("ball_l", "foot_l"),
        ];

        HumanDescription description = HumanoidAutoMapper.Propose(rows);

        Mapped(description, HumanBodyBones.LeftShoulder).Should().EndWith("clavicle_l");
        Mapped(description, HumanBodyBones.LeftUpperArm).Should().EndWith("upperarm_l");
        Mapped(description, HumanBodyBones.RightLowerArm).Should().EndWith("lowerarm_r");
        Mapped(description, HumanBodyBones.RightHand).Should().EndWith("hand_r");
        Mapped(description, HumanBodyBones.LeftUpperLeg).Should().EndWith("thigh_l");
        Mapped(description, HumanBodyBones.LeftLowerLeg).Should().EndWith("calf_l");
        Mapped(description, HumanBodyBones.RightFoot).Should().EndWith("foot_r");
        Mapped(description, HumanBodyBones.LeftToes).Should().EndWith("ball_l");
    }

    [Fact]
    public void Propose_LeavesABareArmAlone()
    {
        // "Arm" could be either side: the mapper's confidence stops at ambiguity.
        List<SkeletonBone> rows =
        [
            Row("Hips"),
            Row("Spine", "Hips"),
            Row("Head", "Spine"),
            Row("Arm", "Spine"),
        ];

        HumanDescription description = HumanoidAutoMapper.Propose(rows);

        description.Human.Should().NotContain(bone =>
            bone.HumanName == HumanBodyBones.LeftUpperArm || bone.HumanName == HumanBodyBones.RightUpperArm);
    }

    [Fact]
    public void Propose_ProducesADescriptionThatBuilds()
    {
        // The guess is only a guess; the build is the check. A full Mixamo-named proposal must pass it.
        AvatarBuildResult result = Avatar.BuildHumanAvatar(HumanoidAutoMapper.Propose(MixamoRows()), "MixamoGuess");

        result.IsHuman.Should().BeTrue(result.Errors.Count == 0 ? string.Empty : string.Join("; ", result.Errors));
    }

    private static string Mapped(HumanDescription description, HumanBodyBones bone) =>
        description.Human.Find(row => row.HumanName == bone)?.BoneName ?? string.Empty;

    private static SkeletonBone Row(string name, string parent = "") => new()
    {
        Name = parent.Length == 0 ? name : parent + "/" + name,
        Position = new Vector3(0f, 0.2f, 0f),
    };

    /// <summary>A full Mixamo-named rig, rows as a nest of paths with plausible T-pose offsets.</summary>
    private static List<SkeletonBone> MixamoRows()
    {
        List<SkeletonBone> rows = [];
        Add(rows, "mixamorig:Hips", string.Empty, new Vector3(0f, 1f, 0f));
        Add(rows, "mixamorig:Spine", "mixamorig:Hips", new Vector3(0f, 0.2f, 0f));
        Add(rows, "mixamorig:Spine1", "mixamorig:Hips/mixamorig:Spine", new Vector3(0f, 0.2f, 0f));
        Add(rows, "mixamorig:Spine2", "mixamorig:Hips/mixamorig:Spine/mixamorig:Spine1", new Vector3(0f, 0.2f, 0f));
        Add(rows, "mixamorig:Neck", "mixamorig:Hips/mixamorig:Spine/mixamorig:Spine1/mixamorig:Spine2", new Vector3(0f, 0.15f, 0f));
        Add(rows, "mixamorig:Head", "mixamorig:Hips/mixamorig:Spine/mixamorig:Spine1/mixamorig:Spine2/mixamorig:Neck", new Vector3(0f, 0.25f, 0f));

        string chest = "mixamorig:Hips/mixamorig:Spine/mixamorig:Spine1/mixamorig:Spine2";

        foreach (string side in new[] { "Left", "Right" })
        {
            float sign = side == "Left" ? -1f : 1f;

            Add(rows, $"mixamorig:{side}Shoulder", chest, new Vector3(sign * 0.1f, 0.15f, 0f));
            Add(rows, $"mixamorig:{side}Arm", $"{chest}/mixamorig:{side}Shoulder", new Vector3(sign * 0.15f, 0f, 0f));
            Add(rows, $"mixamorig:{side}ForeArm", $"{chest}/mixamorig:{side}Shoulder/mixamorig:{side}Arm", new Vector3(sign * 0.25f, 0f, 0f));
            Add(rows, $"mixamorig:{side}Hand", $"{chest}/mixamorig:{side}Shoulder/mixamorig:{side}Arm/mixamorig:{side}ForeArm", new Vector3(sign * 0.25f, 0f, 0f));

            Add(rows, $"mixamorig:{side}UpLeg", "mixamorig:Hips", new Vector3(sign * 0.12f, 0f, 0f));
            Add(rows, $"mixamorig:{side}Leg", $"mixamorig:Hips/mixamorig:{side}UpLeg", new Vector3(0f, -0.45f, 0f));
            Add(rows, $"mixamorig:{side}Foot", $"mixamorig:Hips/mixamorig:{side}UpLeg/mixamorig:{side}Leg", new Vector3(0f, -0.45f, 0f));
            Add(rows, $"mixamorig:{side}ToeBase", $"mixamorig:Hips/mixamorig:{side}UpLeg/mixamorig:{side}Leg/mixamorig:{side}Foot", new Vector3(0f, 0f, 0.15f));
        }

        return rows;
    }

    private static void Add(List<SkeletonBone> rows, string name, string parent, Vector3 position) =>
        rows.Add(new SkeletonBone
        {
            Name = parent.Length == 0 ? name : parent + "/" + name,
            Position = position,
        });
}
