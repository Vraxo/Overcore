using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// Root motion (docs/avatar.md §7): the walk cycle's travel becomes the frame's delta and moves the object, the
/// skeleton stays whole, and the scripts decide what consumes the motion — exactly as in Unity.
/// </summary>
public class RootMotionTests : IDisposable
{
    private readonly PhysicsSystem _physics = new();
    private readonly AudioSystem _audio = new();

    public void Dispose()
    {
        _physics.Dispose();
        _audio.Dispose();
    }

    [Fact]
    public void RootMotion_MovesTheObjectAndKeepsTheSkeletonStill()
    {
        // The documented failure, inverted: a walk cycle's travel moves the character, not the hips bone.
        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Walk", PositionClip("Walk", 2f));

        (GameObject root, GameObject hips) = Hierarchy();
        Animator animator = AnimatorOn(root, controller, applyRootMotion: true);

        animator.Advance(0.25f);
        animator.Advance(0.25f);

        animator.DeltaPosition.Z.Should().BeApproximately(0.5f, 1e-4f);
        root.Transform.Position.Z.Should().BeApproximately(1f, 1e-4f);
        hips.Transform.Position.Z.Should().BeApproximately(0f, 1e-4f);
    }

    [Fact]
    public void WithoutRootMotion_TheWalkStillSlidesTheSkeleton()
    {
        // Root motion is opt-in: with it off, the clip keeps sliding the hips inside the rig, as before.
        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Walk", PositionClip("Walk", 2f));

        (GameObject root, GameObject hips) = Hierarchy();
        Animator animator = AnimatorOn(root, controller, applyRootMotion: false);

        animator.Advance(0.5f);

        animator.DeltaPosition.Should().Be(Vector3.Zero);
        root.Transform.Position.Z.Should().BeApproximately(0f, 1e-4f);
        hips.Transform.Position.Z.Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void TheBodyFacingTurn_MovesTheObjectsFacing()
    {
        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Turn", RotationClip("Turn", Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f)));

        (GameObject root, GameObject hips) = Hierarchy();
        Animator animator = AnimatorOn(root, controller, applyRootMotion: true);

        animator.Advance(0.5f);

        Quaternion expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);
        MathF.Abs(Quaternion.Dot(animator.DeltaRotation, expected)).Should().BeApproximately(1f, 1e-4f);
        MathF.Abs(Quaternion.Dot(root.Transform.Rotation, expected)).Should().BeApproximately(1f, 1e-4f);
        MathF.Abs(Quaternion.Dot(hips.Transform.Rotation, Quaternion.Identity)).Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void WithAnOnAnimatorMoveScript_TheScriptDecides()
    {
        // Unity's rule: a script that implements the hook owns the delta — the animator does not move the object.
        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Walk", PositionClip("Walk", 2f));

        (GameObject root, GameObject hips) = Hierarchy();
        Animator animator = AnimatorOn(root, controller, applyRootMotion: true);
        root.AddComponent(new Mover(animator));

        animator.Advance(0.5f);

        animator.DeltaPosition.Z.Should().BeApproximately(1f, 1e-4f);
        root.Transform.Position.Z.Should().BeApproximately(0.5f, 1e-4f);
        hips.Transform.Position.Z.Should().BeApproximately(0f, 1e-4f);
    }

    [Fact]
    public void HasTranslationDoF_KeepsTheTravelOnTheSkeleton()
    {
        // The description says the translation is muscle space's own DoF, not root motion: nothing to consume,
        // and the skeleton carries the travel.
        HumanDescription description = HumanoidFixtures.StraightRig();
        description.HasTranslationDoF = true;

        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Walk", PositionClip("Walk", 2f));

        (GameObject root, GameObject hips) = Hierarchy();
        Animator animator = AnimatorOn(root, controller, applyRootMotion: true, description);

        animator.Advance(0.5f);

        animator.DeltaPosition.Should().Be(Vector3.Zero);
        root.Transform.Position.Z.Should().BeApproximately(0f, 1e-4f);
        hips.Transform.Position.Z.Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void OnAnimatorIK_TheHookAndTheGoalApiLand()
    {
        // The API shape §8's solvers run behind: the hook fires per layer and the goals round-trip.
        AnimatorController controller = new();
        controller.AddLayer("Base").AddState("Idle", PositionClip("Idle", 0f));

        (GameObject root, GameObject hips) = Hierarchy();
        Animator animator = AnimatorOn(root, controller, applyRootMotion: false);
        IkScript script = root.AddComponent(new IkScript(animator));

        animator.GetIKPosition(AvatarIKGoal.LeftFoot).Should().Be(Vector3.Zero);
        animator.GetIKPositionWeight(AvatarIKGoal.LeftFoot).Should().Be(0f);

        animator.Advance(0.1f);

        script.Calls.Should().Be(1);
        animator.GetIKPosition(AvatarIKGoal.LeftFoot).Should().Be(new Vector3(0.3f, 0f, 0.7f));
        animator.GetIKRotationWeight(AvatarIKGoal.LeftFoot).Should().BeApproximately(0.5f, 1e-5f);
        animator.GetIKHintPosition(AvatarIKHint.LeftKnee).Should().Be(new Vector3(0f, 0f, 1f));
        animator.GetIKHintPositionWeight(AvatarIKHint.LeftKnee).Should().BeApproximately(1f, 1e-5f);

        // Weights clamp at one.
        animator.SetIKPositionWeight(AvatarIKGoal.RightHand, 2f);
        animator.GetIKPositionWeight(AvatarIKGoal.RightHand).Should().Be(1f);
    }

    private (GameObject Root, GameObject Hips) Hierarchy()
    {
        GameObject root = new("Root");

        GameObject hips = new("Hips");
        hips.Transform.Parent = root.Transform;

        Scene scene = new("Test.scene", [root]);
        scene.Start(_physics, _audio);

        return (root, hips);
    }

    private Animator AnimatorOn(
        GameObject root,
        AnimatorController controller,
        bool applyRootMotion,
        HumanDescription? description = null)
    {
        return root.AddComponent(new Animator
        {
            Controller = controller,
            Avatar = HumanoidFixtures.BuildAvatar(description ?? HumanoidFixtures.StraightRig()),
            ApplyRootMotion = applyRootMotion,
        });
    }

    /// <summary>A clip that travels the hips down +Z at <paramref name="unitsPerSecond"/>, on the Y-free axis only.</summary>
    private static AnimationClip PositionClip(string name, float unitsPerSecond)
    {
        AnimationClip clip = new(name) { Length = 1f, WrapMode = AnimationWrapMode.Loop };
        AnimationCurve curve = new("Hips", AnimationProperty.LocalPosition, AnimationAxis.Z);
        curve.AddKey(0f, 0f);
        curve.AddKey(1f, unitsPerSecond);
        clip.AddCurve(curve);

        return clip;
    }

    /// <summary>A clip that turns the hips from identity to <paramref name="to"/> over one second.</summary>
    private static AnimationClip RotationClip(string name, Quaternion to)
    {
        AnimationClip clip = new(name) { Length = 1f, WrapMode = AnimationWrapMode.Loop };
        AddRotation(clip, "Hips", to);

        return clip;
    }

    private static void AddRotation(AnimationClip clip, string path, Quaternion to)
    {
        foreach (AnimationAxis axis in new[] { AnimationAxis.X, AnimationAxis.Y, AnimationAxis.Z, AnimationAxis.W })
        {
            AnimationCurve curve = new(path, AnimationProperty.LocalRotation, axis);
            float from = axis == AnimationAxis.W ? 1f : 0f;
            float value = axis switch
            {
                AnimationAxis.X => to.X,
                AnimationAxis.Y => to.Y,
                AnimationAxis.Z => to.Z,
                _ => to.W,
            };

            curve.AddKey(0f, from);
            curve.AddKey(1f, value);
            clip.AddCurve(curve);
        }
    }

    /// <summary>Takes half the delta for itself, the shape of a CharacterController-driven script.</summary>
    private sealed class Mover(Animator animator) : Script
    {
        public override void OnAnimatorMove()
        {
            transform.Position += Vector3.Transform(animator.DeltaPosition * 0.5f, transform.Rotation);
        }
    }

    /// <summary>Records the IK hook and files goals through the animator's API.</summary>
    private sealed class IkScript(Animator animator) : Script
    {
        public int Calls { get; private set; }

        public override void OnAnimatorIK(int layerIndex)
        {
            Calls++;

            animator.SetIKPosition(AvatarIKGoal.LeftFoot, new Vector3(0.3f, 0f, 0.7f));
            animator.SetIKRotationWeight(AvatarIKGoal.LeftFoot, 0.5f);
            animator.SetIKHintPosition(AvatarIKHint.LeftKnee, new Vector3(0f, 0f, 1f));
            animator.SetIKHintPositionWeight(AvatarIKHint.LeftKnee, 1f);
        }
    }
}
