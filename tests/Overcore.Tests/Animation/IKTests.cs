using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The IK pass (docs/avatar.md §8) on a live rig: goals pull their limbs to their world targets, planted feet
/// hold the ground while the pelvis drops to it, the twist fields hand the limb roll down the bones, and
/// motion warping lands the root exactly where its window aims.
/// </summary>
public class IKTests : IDisposable
{
    private readonly PhysicsSystem _physics = new();
    private readonly AudioSystem _audio = new();

    public void Dispose()
    {
        _physics.Dispose();
        _audio.Dispose();
    }

    [Fact]
    public void IKGoals_PullTheLimbToTheirWorldTarget()
    {
        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, IdleClip());

        Vector3 target = new(0.2f, 0.5f, 0.4f);
        animator.SetIKPosition(AvatarIKGoal.LeftFoot, target);
        animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, 1f);

        animator.Advance(0.1f);

        AssertNear(rig.LeftFoot.Transform.WorldPosition, target, 1e-3f);

        // The bones keep their lengths on the way.
        Vector3.Distance(rig.LeftUpperLeg.Transform.WorldPosition, rig.LeftLowerLeg.Transform.WorldPosition)
            .Should().BeApproximately(0.45f, 1e-3f);
        Vector3.Distance(rig.LeftLowerLeg.Transform.WorldPosition, rig.LeftFoot.Transform.WorldPosition)
            .Should().BeApproximately(0.45f, 1e-3f);
    }

    [Fact]
    public void PartialWeight_SplitsTheTargetBetweenTheClipAndTheGoal()
    {
        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, IdleClip());

        Vector3 target = new(0.2f, 0.5f, 0.4f);
        animator.SetIKPosition(AvatarIKGoal.LeftFoot, target);
        animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, 0.5f);

        animator.Advance(0.1f);

        // Half way from where the clip left the foot (−0.12, 0.1, 0) to the goal.
        AssertNear(rig.LeftFoot.Transform.WorldPosition, new Vector3(0.04f, 0.3f, 0.2f), 2e-3f);
    }

    [Fact]
    public void PlantedFeet_HoldTheGroundAndDropThePelvis()
    {
        // The floor's top sits half a unit below the clip's foot line — the planted foot must hold it while the
        // pelvis comes down to reach.
        GameObject floor = new("Floor");
        floor.Transform.WorldPosition = new Vector3(0f, -1f, 0f);
        floor.AddComponent(new BoxCollider { Size = new Vector3(20f, 1f, 20f) });

        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root, floor]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, IdleClip());

        animator.PlantFoot(AvatarIKGoal.LeftFoot);
        animator.IsFootPlanted(AvatarIKGoal.LeftFoot).Should().BeTrue();

        animator.Advance(0.1f);

        AssertNear(rig.LeftFoot.Transform.WorldPosition, new Vector3(-0.12f, -0.5f, 0f), 1e-3f);
        rig.Hips.Transform.WorldPosition.Y.Should().BeApproximately(0.4f, 1e-3f);

        // Unplanted, the clip drives the foot again and the pelvis stands back up.
        animator.UnplantFoot(AvatarIKGoal.LeftFoot);
        animator.Advance(0.1f);

        animator.IsFootPlanted(AvatarIKGoal.LeftFoot).Should().BeFalse();
        rig.LeftFoot.Transform.WorldPosition.Y.Should().BeApproximately(0.1f, 1e-3f);
        rig.Hips.Transform.WorldPosition.Y.Should().BeApproximately(1f, 1e-3f);
    }

    [Fact]
    public void TwistDistribution_HandsTheLimbRollToTheNextBone()
    {
        // The clip rolls the upper arm about its own line; with the field at one half each bone keeps exactly
        // half the roll. Both rolls turn about the same limb line, so the world pose of everything on that
        // line — the hand included — does not move.
        HumanDescription description = HumanoidFixtures.StraightRig();
        description.UpperArmTwist = 0.5f;
        description.LowerArmTwist = 0f;

        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, RollClip("Hips/Spine/LeftUpperArm", Vector3.UnitX, 0.6f), description);

        animator.Advance(0.1f);

        Vector3 axis = -Vector3.UnitX;
        TwistDistribution.TwistAngle(rig.LeftUpperArm.Transform.Rotation, axis).Should().BeApproximately(-0.3f, 1e-3f);
        TwistDistribution.TwistAngle(rig.LeftLowerArm.Transform.Rotation, axis).Should().BeApproximately(-0.3f, 1e-3f);
    }

    [Fact]
    public void FeetSpacing_SeparatesTheFeetAlongThePelvis()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        description.FeetSpacing = 0.1f;

        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, IdleClip(), description);

        animator.Advance(0.1f);

        rig.LeftFoot.Transform.WorldPosition.X.Should().BeApproximately(-0.07f, 1e-3f);
        rig.RightFoot.Transform.WorldPosition.X.Should().BeApproximately(0.07f, 1e-3f);
    }

    [Fact]
    public void MotionWarp_LandsExactlyOnTheTarget()
    {
        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, WalkClip(), applyRootMotion: true);

        animator.WarpRootMotion(new Vector3(0f, 0f, 0.3f), 0.5f);
        animator.IsWarpingRootMotion.Should().BeTrue();

        animator.Advance(0.25f);
        rig.Root.Transform.Position.Z.Should().BeApproximately(0.15f, 1e-3f);

        animator.Advance(0.25f);
        rig.Root.Transform.Position.Z.Should().BeApproximately(0.3f, 1e-3f);
        animator.IsWarpingRootMotion.Should().BeFalse();
    }

    [Fact]
    public void ClearMotionWarp_RestoresTheClipsOwnTravel()
    {
        RigParts rig = Rig();
        Scene scene = new("Test.scene", [rig.Root]);
        scene.Start(_physics, _audio);

        Animator animator = AnimatorOn(rig.Root, WalkClip(), applyRootMotion: true);

        animator.WarpRootMotion(new Vector3(0f, 0f, 0.3f), 0.5f);
        animator.ClearMotionWarp();

        animator.Advance(0.25f);

        // The walk cycle's own travel: half a unit per quarter second.
        rig.Root.Transform.Position.Z.Should().BeApproximately(0.5f, 1e-3f);
        animator.IsWarpingRootMotion.Should().BeFalse();
    }

    private static void AssertNear(Vector3 actual, Vector3 expected, float precision)
    {
        actual.X.Should().BeApproximately(expected.X, precision);
        actual.Y.Should().BeApproximately(expected.Y, precision);
        actual.Z.Should().BeApproximately(expected.Z, precision);
    }

    private sealed record RigParts(
        GameObject Root,
        GameObject Hips,
        GameObject LeftUpperLeg,
        GameObject LeftLowerLeg,
        GameObject LeftFoot,
        GameObject RightFoot,
        GameObject LeftUpperArm,
        GameObject LeftLowerArm);

    /// <summary>The StraightRig hierarchy as live transforms: leaf names are the avatar paths' segments.</summary>
    private static RigParts Rig()
    {
        GameObject root = new("Root");

        GameObject hips = Bone("Hips", root.Transform, new Vector3(0f, 1f, 0f));
        GameObject spine = Bone("Spine", hips.Transform, new Vector3(0f, 0.2f, 0f));
        Bone("Head", spine.Transform, new Vector3(0f, 0.3f, 0f));

        GameObject leftUpperLeg = Bone("LeftUpperLeg", hips.Transform, new Vector3(-0.12f, 0f, 0f));
        GameObject leftLowerLeg = Bone("LeftLowerLeg", leftUpperLeg.Transform, new Vector3(0f, -0.45f, 0f));
        GameObject leftFoot = Bone("LeftFoot", leftLowerLeg.Transform, new Vector3(0f, -0.45f, 0f));
        Bone("LeftToes", leftFoot.Transform, new Vector3(0f, 0f, 0.15f));

        GameObject rightUpperLeg = Bone("RightUpperLeg", hips.Transform, new Vector3(0.12f, 0f, 0f));
        GameObject rightLowerLeg = Bone("RightLowerLeg", rightUpperLeg.Transform, new Vector3(0f, -0.45f, 0f));
        GameObject rightFoot = Bone("RightFoot", rightLowerLeg.Transform, new Vector3(0f, -0.45f, 0f));
        Bone("RightToes", rightFoot.Transform, new Vector3(0f, 0f, 0.15f));

        GameObject leftUpperArm = Bone("LeftUpperArm", spine.Transform, new Vector3(-0.2f, 0.25f, 0f));
        GameObject leftLowerArm = Bone("LeftLowerArm", leftUpperArm.Transform, new Vector3(-0.28f, 0f, 0f));
        Bone("LeftHand", leftLowerArm.Transform, new Vector3(-0.25f, 0f, 0f));

        GameObject rightUpperArm = Bone("RightUpperArm", spine.Transform, new Vector3(0.2f, 0.25f, 0f));
        GameObject rightLowerArm = Bone("RightLowerArm", rightUpperArm.Transform, new Vector3(0.28f, 0f, 0f));
        Bone("RightHand", rightLowerArm.Transform, new Vector3(0.25f, 0f, 0f));

        return new RigParts(root, hips, leftUpperLeg, leftLowerLeg, leftFoot, rightFoot, leftUpperArm, leftLowerArm);
    }

    private static GameObject Bone(string name, Overcore.Components.Transform parent, Vector3 position)
    {
        GameObject bone = new(name);
        bone.Transform.Parent = parent;
        bone.Transform.Position = position;

        return bone;
    }

    private Animator AnimatorOn(
        GameObject root,
        AnimationClip clip,
        HumanDescription? description = null,
        bool applyRootMotion = false)
    {
        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Idle", clip);

        return root.AddComponent(new Animator
        {
            Controller = controller,
            Avatar = HumanoidFixtures.BuildAvatar(description ?? HumanoidFixtures.StraightRig()),
            ApplyRootMotion = applyRootMotion,
        });
    }

    private static AnimationClip IdleClip() => WalkClip(0f);

    /// <summary>A clip that travels the hips down +Z at <paramref name="unitsPerSecond"/> on the Y-free axis only.</summary>
    private static AnimationClip WalkClip(float unitsPerSecond = 2f)
    {
        AnimationClip clip = new("Walk") { Length = 1f, WrapMode = AnimationWrapMode.Loop };
        AnimationCurve curve = new("Hips", AnimationProperty.LocalPosition, AnimationAxis.Z);
        curve.AddKey(0f, 0f);
        curve.AddKey(1f, unitsPerSecond);
        clip.AddCurve(curve);

        return clip;
    }

    /// <summary>A clip holding one bone at a constant roll, so every frame measures the same rotation.</summary>
    private static AnimationClip RollClip(string path, Vector3 axis, float angle)
    {
        AnimationClip clip = new("Roll") { Length = 1f, WrapMode = AnimationWrapMode.Loop };
        Quaternion roll = Quaternion.CreateFromAxisAngle(axis, angle);

        foreach (AnimationAxis component in new[] { AnimationAxis.X, AnimationAxis.Y, AnimationAxis.Z, AnimationAxis.W })
        {
            AnimationCurve curve = new(path, AnimationProperty.LocalRotation, component);
            float value = component switch
            {
                AnimationAxis.X => roll.X,
                AnimationAxis.Y => roll.Y,
                AnimationAxis.Z => roll.Z,
                _ => roll.W,
            };

            curve.AddKey(0f, value);
            curve.AddKey(1f, value);
            clip.AddCurve(curve);
        }

        return clip;
    }
}
