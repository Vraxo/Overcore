using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The humanoid rig the muscle tests measure: a straight T-pose with identity local rotations, so every bone frame
/// is world-aligned and the expected axes read as plain unit vectors. Positions are what the limb axes are derived
/// from — the legs hang down, the arms reach sideways, the toes point forward.
/// </summary>
internal static class HumanoidFixtures
{
    public static HumanDescription StraightRig()
    {
        HumanDescription description = new();

        Map(description, HumanBodyBones.Hips, "Hips", new Vector3(0f, 1f, 0f));
        Map(description, HumanBodyBones.Spine, "Hips/Spine", new Vector3(0f, 0.2f, 0f));
        Map(description, HumanBodyBones.Head, "Hips/Spine/Head", new Vector3(0f, 0.3f, 0f));

        Map(description, HumanBodyBones.LeftUpperLeg, "Hips/LeftUpperLeg", new Vector3(-0.12f, 0f, 0f));
        Map(description, HumanBodyBones.LeftLowerLeg, "Hips/LeftUpperLeg/LeftLowerLeg", new Vector3(0f, -0.45f, 0f));
        Map(description, HumanBodyBones.LeftFoot, "Hips/LeftUpperLeg/LeftLowerLeg/LeftFoot", new Vector3(0f, -0.45f, 0f));
        Map(description, HumanBodyBones.LeftToes, "Hips/LeftUpperLeg/LeftLowerLeg/LeftFoot/LeftToes", new Vector3(0f, 0f, 0.15f));

        Map(description, HumanBodyBones.RightUpperLeg, "Hips/RightUpperLeg", new Vector3(0.12f, 0f, 0f));
        Map(description, HumanBodyBones.RightLowerLeg, "Hips/RightUpperLeg/RightLowerLeg", new Vector3(0f, -0.45f, 0f));
        Map(description, HumanBodyBones.RightFoot, "Hips/RightUpperLeg/RightLowerLeg/RightFoot", new Vector3(0f, -0.45f, 0f));
        Map(description, HumanBodyBones.RightToes, "Hips/RightUpperLeg/RightLowerLeg/RightFoot/RightToes", new Vector3(0f, 0f, 0.15f));

        Map(description, HumanBodyBones.LeftUpperArm, "Hips/Spine/LeftUpperArm", new Vector3(-0.2f, 0.25f, 0f));
        Map(description, HumanBodyBones.LeftLowerArm, "Hips/Spine/LeftUpperArm/LeftLowerArm", new Vector3(-0.28f, 0f, 0f));
        Map(description, HumanBodyBones.LeftHand, "Hips/Spine/LeftUpperArm/LeftLowerArm/LeftHand", new Vector3(-0.25f, 0f, 0f));

        Map(description, HumanBodyBones.RightUpperArm, "Hips/Spine/RightUpperArm", new Vector3(0.2f, 0.25f, 0f));
        Map(description, HumanBodyBones.RightLowerArm, "Hips/Spine/RightUpperArm/RightLowerArm", new Vector3(0.28f, 0f, 0f));
        Map(description, HumanBodyBones.RightHand, "Hips/Spine/RightUpperArm/RightLowerArm/RightHand", new Vector3(0.25f, 0f, 0f));

        return description;
    }

    /// <summary>The same rig with one bone's T-pose local rotation taken off the world axes.</summary>
    public static HumanDescription StraightRigWithRotatedThigh()
    {
        HumanDescription description = StraightRig();
        description.Skeleton.Find(bone => bone.Name == "Hips/LeftUpperLeg")!.Rotation =
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);

        return description;
    }

    /// <summary>Builds the avatar a test measures, refusing to proceed on an invalid description.</summary>
    public static Avatar BuildAvatar(HumanDescription description)
    {
        AvatarBuildResult result = Avatar.BuildHumanAvatar(description, "TestRig");

        if (!result.IsHuman)
        {
            throw new InvalidOperationException(
                "the test rig should build a valid avatar: " + string.Join("; ", result.Errors));
        }

        return result.Avatar!;
    }

    /// <summary>Asserts an axis equals the expected unit vector within float tolerance.</summary>
    public static void AssertAxis(Vector3 actual, float x, float y, float z)
    {
        actual.X.Should().BeApproximately(x, 1e-4f);
        actual.Y.Should().BeApproximately(y, 1e-4f);
        actual.Z.Should().BeApproximately(z, 1e-4f);
    }

    private static void Map(HumanDescription description, HumanBodyBones bone, string path, Vector3 position)
    {
        description.Human.Add(new HumanBone { HumanName = bone, BoneName = path });
        description.Skeleton.Add(new SkeletonBone { Name = path, Position = position });
    }
}
