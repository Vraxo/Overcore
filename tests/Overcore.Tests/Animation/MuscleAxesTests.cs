using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The axes a T-pose implies. The straight-rig fixture has identity bone rotations, so the expected axes are the
/// body-space unit vectors the muscle names name: what a positive muscle value does to a joint is readable here as
/// one line of arithmetic.
/// </summary>
public class MuscleAxesTests
{
    [Fact]
    public void Frames_AreRightHandedAndOrthonormal_ForEveryMappedBone()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);
        MuscleAxes axes = avatar.Axes;

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            if (HumanTrait.MuscleCountFor(bone) == 0)
            {
                continue;
            }

            axes.GetFrameAxes(bone, out Vector3 frame0, out Vector3 frame1, out Vector3 frame2);

            frame0.Length().Should().BeApproximately(1f, 1e-4f);
            frame1.Length().Should().BeApproximately(1f, 1e-4f);
            frame2.Length().Should().BeApproximately(1f, 1e-4f);

            Vector3.Dot(frame0, frame1).Should().BeApproximately(0f, 1e-4f);
            Vector3.Dot(frame1, frame2).Should().BeApproximately(0f, 1e-4f);
            Vector3.Dot(frame0, frame2).Should().BeApproximately(0f, 1e-4f);

            // Right-handed: the triple product is +1, which is what makes the Euler extraction exact.
            Vector3.Dot(frame0, Vector3.Cross(frame1, frame2)).Should().BeApproximately(1f, 1e-4f);
        }
    }

    [Fact]
    public void LeftUpperLegAxes_AreTheThighTheMuscleNamesDescribe()
    {
        MuscleAxes axes = RigAxes();

        // Front-Back swings front (+1 = leg forward), In-Out swings toward the midline (+1 = in), Twist is the limb.
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 0), -1f, 0f, 0f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 1), 0f, 0f, 1f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 2), 0f, -1f, 0f);
    }

    [Fact]
    public void SpineAxes_BendFrontAndLeft_AboutTheSideAndForwardAxes()
    {
        MuscleAxes axes = RigAxes();

        // +1 bends the spine forward; +1 bends it left; the twist is up the spine.
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.Spine, 0), 1f, 0f, 0f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.Spine, 1), 0f, 0f, 1f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.Spine, 2), 0f, 1f, 0f);
    }

    [Fact]
    public void RightUpperArmAxes_LowerAndSwingFront()
    {
        MuscleAxes axes = RigAxes();

        // Down-Up (+1 lowers the T-pose arm), Front-Back (+1 swings it forward), Twist along the arm.
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.RightUpperArm, 0), 0f, 0f, -1f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.RightUpperArm, 1), 0f, -1f, 0f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.RightUpperArm, 2), 1f, 0f, 0f);
    }

    [Fact]
    public void LeftFootAxes_PointAlongTheToes()
    {
        MuscleAxes axes = RigAxes();

        // Up-Down (+1 lifts the toes), Twist about the foot's own forward axis.
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftFoot, 0), -1f, 0f, 0f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftFoot, 1), 0f, 0f, 1f);
    }

    [Fact]
    public void LowerLegStretch_FlexesBackward()
    {
        MuscleAxes axes = RigAxes();

        // The knee folds back: the lower leg's positive Stretch swings toward -Z, about +X.
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftLowerLeg, 0), 1f, 0f, 0f);
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftLowerLeg, 1), 0f, -1f, 0f);
    }

    [Fact]
    public void HumanLimitAxis_OverridesTheGeometricLimbDirection()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        description.Human.Find(human => human.HumanName == HumanBodyBones.LeftUpperLeg)!.Limit.Axis = new Vector3(1f, 0f, 0f);

        MuscleAxes axes = HumanoidFixtures.BuildAvatar(description).Axes;

        // The rig says the thigh's twist runs along +X; the twist muscle turns about it.
        HumanoidFixtures.AssertAxis(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 2), 1f, 0f, 0f);
    }

    [Fact]
    public void AnUnmappedBone_HasNoAxes()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);
        MuscleAxes axes = avatar.Axes;

        axes.ContainsBone(HumanBodyBones.Jaw).Should().BeFalse();

        Action unmapped = () => axes.GetFrameAxes(HumanBodyBones.Jaw, out _, out _, out _);
        unmapped.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void GetDoFAxis_RefusesADoFOutsideTheBonesBlock()
    {
        MuscleAxes axes = RigAxes();

        Action tooMany = () => axes.GetDoFAxis(HumanBodyBones.LeftFoot, 2);
        tooMany.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static MuscleAxes RigAxes()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();

        return HumanoidFixtures.BuildAvatar(description).Axes;
    }
}
