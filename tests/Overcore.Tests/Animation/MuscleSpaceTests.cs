using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The round trip is the layer: extract through one avatar, apply through the same one, and the pose must come
/// back. Everything here is exact arithmetic over arrays — no scene, no renderer — so the assertions are values,
/// not eyeballs.
/// </summary>
public class MuscleSpaceTests
{
    [Fact]
    public void Compose_AppliesTheFirstRotationFirst()
    {
        // The one convention the layer rests on. If this fails, MuscleSpace.Compose flips its single line.
        Quaternion first = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);
        Quaternion second = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.7f);
        Vector3 probe = new(0.2f, 0.9f, -0.4f);

        Vector3 throughCompose = Vector3.Transform(probe, MuscleSpace.Compose(first, second));
        Vector3 stepByStep = Vector3.Transform(Vector3.Transform(probe, first), second);

        throughCompose.X.Should().BeApproximately(stepByStep.X, 1e-5f);
        throughCompose.Y.Should().BeApproximately(stepByStep.Y, 1e-5f);
        throughCompose.Z.Should().BeApproximately(stepByStep.Z, 1e-5f);
    }

    [Fact]
    public void ZeroMuscles_Apply_ProducesTheTPose()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        AnimationPose pose = new();
        MuscleSpace.Apply(new HumanPose(), avatar, pose);

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            if (HumanTrait.MuscleCountFor(bone) == 0)
            {
                continue;
            }

            Quaternion rotation = pose.GetRotation(avatar.GetSkeletonPath(bone));

            // The fixture's T-pose rotations are the identity.
            rotation.X.Should().BeApproximately(0f, 1e-5f);
            rotation.Y.Should().BeApproximately(0f, 1e-5f);
            rotation.Z.Should().BeApproximately(0f, 1e-5f);
            rotation.W.Should().BeApproximately(1f, 1e-5f);
        }
    }

    [Fact]
    public void TPose_ExtractsZeroMuscles()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        AnimationPose pose = new();

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            pose.Set(avatar.GetSkeletonPath(bone), Vector3.Zero, Quaternion.Identity, Vector3.One);
        }

        HumanPose muscles = new();
        MuscleSpace.Extract(pose, avatar, muscles);

        for (int muscle = 0; muscle < muscles.MuscleCount; muscle++)
        {
            muscles[muscle].Should().BeApproximately(0f, 1e-5f, $"muscle {muscle} ({HumanTrait.GetMuscleName(muscle)}) is the T-pose at zero");
        }
    }

    [Fact]
    public void RoundTrip_PreservesValuesAndPose_InsideTheRanges()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        HumanPose muscles = new();
        muscles[0] = 0.3f;    // Spine Front-Back
        muscles[2] = -0.6f;   // Spine Twist
        muscles[21] = -0.5f;  // Left Upper Leg Front-Back
        muscles[22] = 0.25f;  // Left Upper Leg In-Out
        muscles[23] = 0.8f;   // Left Upper Leg Twist
        muscles[24] = 0.5f;   // Left Lower Leg Stretch — one-way [0, 1]
        muscles[39] = 0.4f;   // Left Arm Down-Up
        muscles[42] = 0.7f;   // Left Forearm Stretch — one-way [0, 1]

        AnimationPose pose = new();
        MuscleSpace.Apply(muscles, avatar, pose);

        HumanPose recovered = new();
        MuscleSpace.Extract(pose, avatar, recovered);

        for (int muscle = 0; muscle < recovered.MuscleCount; muscle++)
        {
            recovered[muscle].Should().BeApproximately(muscles[muscle], 1e-4f, $"muscle {muscle} ({HumanTrait.GetMuscleName(muscle)}) round-trips");
        }

        // And the pose itself survives a second trip through extract.
        AnimationPose again = new();
        MuscleSpace.Apply(recovered, avatar, again);

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            if (HumanTrait.MuscleCountFor(bone) == 0)
            {
                continue;
            }

            string path = avatar.GetSkeletonPath(bone);
            Quaternion was = pose.GetRotation(path);
            Quaternion now = again.GetRotation(path);

            MathF.Abs(Quaternion.Dot(was, now)).Should().BeApproximately(1f, 1e-4f, $"{path} keeps its rotation");
        }
    }

    [Fact]
    public void RoundTrip_PreservesHandMadeRotations()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);
        MuscleAxes axes = avatar.Axes;

        // Modest rotations well inside the quarter-turn, each about the bone's own DoF axes.
        AnimationPose pose = new();
        Quaternion thigh = MuscleSpace.Compose(
            Quaternion.CreateFromAxisAngle(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 0), 0.4f),
            MuscleSpace.Compose(
                Quaternion.CreateFromAxisAngle(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 1), -0.2f),
                Quaternion.CreateFromAxisAngle(axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 2), 0.3f)));
        pose.Set(avatar.GetSkeletonPath(HumanBodyBones.LeftUpperLeg), Vector3.Zero, thigh, Vector3.One);

        Quaternion arm = Quaternion.CreateFromAxisAngle(axes.GetDoFAxis(HumanBodyBones.RightUpperArm, 0), -0.5f);
        pose.Set(avatar.GetSkeletonPath(HumanBodyBones.RightUpperArm), Vector3.Zero, arm, Vector3.One);

        HumanPose muscles = new();
        MuscleSpace.Extract(pose, avatar, muscles);
        muscles[21].Should().BeApproximately(0.4f / MuscleSpace.QuarterTurn, 1e-4f);
        muscles[22].Should().BeApproximately(-0.2f / MuscleSpace.QuarterTurn, 1e-4f);
        muscles[23].Should().BeApproximately(0.3f / MuscleSpace.QuarterTurn, 1e-4f);

        AnimationPose again = new();
        MuscleSpace.Apply(muscles, avatar, again);

        QuaternionDotClose(again.GetRotation(avatar.GetSkeletonPath(HumanBodyBones.LeftUpperLeg)), thigh);
        QuaternionDotClose(again.GetRotation(avatar.GetSkeletonPath(HumanBodyBones.RightUpperArm)), arm);
    }

    [Fact]
    public void RoundTrip_SurvivesATPoseThatIsNotWorldAligned()
    {
        // The rotated thigh re-derives its axes in its own frame; the round trip must not care.
        HumanDescription description = HumanoidFixtures.StraightRigWithRotatedThigh();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        HumanPose muscles = new();
        muscles[21] = -0.4f;
        muscles[23] = 0.6f;

        AnimationPose pose = new();
        MuscleSpace.Apply(muscles, avatar, pose);

        HumanPose recovered = new();
        MuscleSpace.Extract(pose, avatar, recovered);

        recovered[21].Should().BeApproximately(-0.4f, 1e-4f);
        recovered[23].Should().BeApproximately(0.6f, 1e-4f);
    }

    [Fact]
    public void Extract_ClampsARotationPastTheRangeEnd()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);
        MuscleAxes axes = avatar.Axes;

        // 135° is three half-quarters: past the muscle's ±90°, so it clamps at 1.
        AnimationPose pose = new();
        Quaternion past = Quaternion.CreateFromAxisAngle(
            axes.GetDoFAxis(HumanBodyBones.LeftUpperLeg, 0), 1.5f * MuscleSpace.QuarterTurn);
        pose.Set(avatar.GetSkeletonPath(HumanBodyBones.LeftUpperLeg), Vector3.Zero, past, Vector3.One);

        HumanPose muscles = new();
        MuscleSpace.Extract(pose, avatar, muscles);

        muscles[21].Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void Gimbal_KeepsThePose_EvenWhenTheMuscleValuesAreNotUnique()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        // The middle DoF at exactly ±90°: muscle 22 (Left Upper Leg In-Out) at its extreme, the others anywhere.
        HumanPose muscles = new();
        muscles[21] = 0.8f;
        muscles[22] = 1f;
        muscles[23] = 0.5f;

        AnimationPose pose = new();
        MuscleSpace.Apply(muscles, avatar, pose);

        HumanPose recovered = new();
        MuscleSpace.Extract(pose, avatar, recovered);

        AnimationPose again = new();
        MuscleSpace.Apply(recovered, avatar, again);

        // The values are allowed to move (the outer two DoFs trade); the pose is not.
        QuaternionDotClose(
            again.GetRotation(avatar.GetSkeletonPath(HumanBodyBones.LeftUpperLeg)),
            pose.GetRotation(avatar.GetSkeletonPath(HumanBodyBones.LeftUpperLeg)));
    }

    [Fact]
    public void Extract_TreatsABoneThePoseDoesNotHold_AsSittingAtItsTPose()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);
        MuscleAxes axes = avatar.Axes;

        AnimationPose pose = new();
        Quaternion arm = Quaternion.CreateFromAxisAngle(axes.GetDoFAxis(HumanBodyBones.LeftUpperArm, 0), 0.3f);
        pose.Set(avatar.GetSkeletonPath(HumanBodyBones.LeftUpperArm), Vector3.Zero, arm, Vector3.One);

        HumanPose muscles = new();
        MuscleSpace.Extract(pose, avatar, muscles);

        muscles[21].Should().BeApproximately(0f, 1e-5f, "the leg is not in the pose, so it is read at its T-pose");
        muscles[39].Should().BeApproximately(0.3f / MuscleSpace.QuarterTurn, 1e-4f);
    }

    [Fact]
    public void Apply_WritesRotationsOnly_AndLeavesUnmappedBonesAlone()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        AnimationPose pose = new();
        pose.Set("Hips/Spine", new Vector3(0f, 0.2f, 0f), Quaternion.Identity, new Vector3(1f, 2f, 3f));
        Quaternion finger = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f);
        pose.Set("Hips/Spine/LeftUpperArm/LeftLowerArm/LeftHand/Index", Vector3.Zero, finger, Vector3.One);

        HumanPose muscles = new();
        muscles[0] = 0.3f;
        MuscleSpace.Apply(muscles, avatar, pose);

        // The spine's layout survives, its rotation moves, and the unmapped finger is untouched.
        pose.GetPosition("Hips/Spine").Should().Be(new Vector3(0f, 0.2f, 0f));
        pose.GetScale("Hips/Spine").Should().Be(new Vector3(1f, 2f, 3f));
        Quaternion.Dot(pose.GetRotation("Hips/Spine/LeftUpperArm/LeftLowerArm/LeftHand/Index"), finger)
            .Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void HumanPose_ClearsToTheTPose_AndClampsToTheRange()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        HumanPose muscles = new();
        muscles[24] = 5f;
        muscles[21] = -3f;
        muscles.DeltaPosition = new Vector3(1f, 2f, 3f);
        muscles.ClampTo(avatar);

        // One-way muscle, one-way clamp; symmetric muscle, symmetric clamp.
        muscles[24].Should().BeApproximately(1f, 1e-5f);
        muscles[21].Should().BeApproximately(-1f, 1e-5f);

        muscles.Clear();

        muscles[24].Should().Be(0f);
        muscles.DeltaPosition.Should().Be(Vector3.Zero);
        muscles.DeltaRotation.Should().Be(Quaternion.Identity);

        Action outOfRange = () => muscles[55] = 0f;
        outOfRange.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Extract_FillsTheRootMotionDeltas()
    {
        // §7: the root-motion bone's travel rides the delta fields — measured from its T-pose, in the T-pose's
        // frame, so a turn means the same thing on any rig.
        HumanDescription description = HumanoidFixtures.StraightRig();
        Quaternion hipsT = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        description.Skeleton.Find(bone => bone.Name == "Hips")!.Rotation = hipsT;
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        Quaternion facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);
        AnimationPose pose = new();
        pose.Set("Hips", new Vector3(0.25f, 1.4f, -0.1f), MuscleSpace.Compose(hipsT, facing), Vector3.One);

        HumanPose human = new();
        MuscleSpace.Extract(pose, avatar, human);

        human.DeltaPosition.X.Should().BeApproximately(0.25f, 1e-5f);
        human.DeltaPosition.Y.Should().BeApproximately(0.4f, 1e-5f);
        human.DeltaPosition.Z.Should().BeApproximately(-0.1f, 1e-5f);
        QuaternionDotClose(human.DeltaRotation, facing);
    }

    [Fact]
    public void Extract_LeavesTheDeltasAtTheirIdentity_WhenThePoseDrivesNoRoot()
    {
        Avatar avatar = HumanoidFixtures.BuildAvatar(HumanoidFixtures.StraightRig());

        HumanPose human = new();
        MuscleSpace.Extract(new AnimationPose(), avatar, human);

        human.DeltaPosition.Should().Be(Vector3.Zero);
        human.DeltaRotation.Should().Be(Quaternion.Identity);
    }

    [Fact]
    public void Apply_WritesTheRootTranslation_OnlyWhenTheDescriptionCallsItADof()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        Avatar avatar = HumanoidFixtures.BuildAvatar(description);

        HumanPose human = new();
        human.DeltaPosition = new Vector3(0f, 0f, 0.5f);

        // Default: the translation is root motion's business, and apply leaves positions alone.
        AnimationPose pose = new();
        MuscleSpace.Apply(human, avatar, pose);
        pose.GetPosition("Hips").Should().Be(Vector3.Zero);

        // HasTranslationDoF: muscle space carries the hips translation, and it lands T-pose-relative.
        description.HasTranslationDoF = true;
        MuscleSpace.Apply(human, avatar, pose);
        pose.GetPosition("Hips").Should().Be(new Vector3(0f, 1f, 0.5f));
    }

    private static void QuaternionDotClose(Quaternion actual, Quaternion expected)
    {
        MathF.Abs(Quaternion.Dot(actual, expected)).Should().BeApproximately(1f, 1e-4f);
    }
}
