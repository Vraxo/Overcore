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

    /// <summary>
    /// The retarget target: the straight rig renamed Tall- and scaled up, with the left thigh's T-pose rotation
    /// off the world axes — different proportions and a different bone frame, the same human layout.
    /// </summary>
    public static HumanDescription TallRig()
    {
        HumanDescription description = new();

        Map(description, HumanBodyBones.Hips, "TallHips", new Vector3(0f, 2f, 0f));
        Map(description, HumanBodyBones.Spine, "TallHips/TallSpine", new Vector3(0f, 0.4f, 0f));
        Map(description, HumanBodyBones.Head, "TallHips/TallSpine/TallHead", new Vector3(0f, 0.6f, 0f));

        Map(description, HumanBodyBones.LeftUpperLeg, "TallHips/TallLeftUpperLeg", new Vector3(-0.2f, 0f, 0f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f));
        Map(description, HumanBodyBones.LeftLowerLeg, "TallHips/TallLeftUpperLeg/TallLeftLowerLeg", new Vector3(0f, -0.9f, 0f));
        Map(description, HumanBodyBones.LeftFoot, "TallHips/TallLeftUpperLeg/TallLeftLowerLeg/TallLeftFoot", new Vector3(0f, -0.9f, 0f));
        Map(description, HumanBodyBones.LeftToes, "TallHips/TallLeftUpperLeg/TallLeftLowerLeg/TallLeftFoot/TallLeftToes", new Vector3(0f, 0f, 0.3f));

        Map(description, HumanBodyBones.RightUpperLeg, "TallHips/TallRightUpperLeg", new Vector3(0.2f, 0f, 0f));
        Map(description, HumanBodyBones.RightLowerLeg, "TallHips/TallRightUpperLeg/TallRightLowerLeg", new Vector3(0f, -0.9f, 0f));
        Map(description, HumanBodyBones.RightFoot, "TallHips/TallRightUpperLeg/TallRightLowerLeg/TallRightFoot", new Vector3(0f, -0.9f, 0f));
        Map(description, HumanBodyBones.RightToes, "TallHips/TallRightUpperLeg/TallRightLowerLeg/TallRightFoot/TallRightToes", new Vector3(0f, 0f, 0.3f));

        Map(description, HumanBodyBones.LeftUpperArm, "TallHips/TallSpine/TallLeftUpperArm", new Vector3(-0.4f, 0.5f, 0f));
        Map(description, HumanBodyBones.LeftLowerArm, "TallHips/TallSpine/TallLeftUpperArm/TallLeftLowerArm", new Vector3(-0.55f, 0f, 0f));
        Map(description, HumanBodyBones.LeftHand, "TallHips/TallSpine/TallLeftUpperArm/TallLeftLowerArm/TallLeftHand", new Vector3(-0.5f, 0f, 0f));

        Map(description, HumanBodyBones.RightUpperArm, "TallHips/TallSpine/TallRightUpperArm", new Vector3(0.4f, 0.5f, 0f));
        Map(description, HumanBodyBones.RightLowerArm, "TallHips/TallSpine/TallRightUpperArm/TallRightLowerArm", new Vector3(0.55f, 0f, 0f));
        Map(description, HumanBodyBones.RightHand, "TallHips/TallSpine/TallRightUpperArm/TallRightLowerArm/TallRightHand", new Vector3(0.5f, 0f, 0f));

        return description;
    }

    /// <summary>The straight rig with a mapped index finger — a bone zero muscles carry.</summary>
    public static HumanDescription RigWithFinger()
    {
        HumanDescription description = StraightRig();
        Map(description, HumanBodyBones.LeftIndexProximal,
            "Hips/Spine/LeftUpperArm/LeftLowerArm/LeftHand/LeftIndexProximal", new Vector3(-0.1f, 0f, 0f));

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

    private static void Map(
        HumanDescription description,
        HumanBodyBones bone,
        string path,
        Vector3 position,
        Quaternion? rotation = null)
    {
        description.Human.Add(new HumanBone { HumanName = bone, BoneName = path });
        description.Skeleton.Add(new SkeletonBone
        {
            Name = path,
            Position = position,
            Rotation = rotation ?? Quaternion.Identity,
        });
    }
}
