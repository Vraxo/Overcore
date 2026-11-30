using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The mask at play time: a masked layer moves its bones and only its bones — through plain states and through a
/// cross-fade — and a mask with no avatar to resolve against drives nothing rather than everything.
/// </summary>
public class AnimatorMaskTests : IDisposable
{
    private readonly PhysicsSystem _physics = new();
    private readonly AudioSystem _audio = new();

    public void Dispose()
    {
        _physics.Dispose();
        _audio.Dispose();
    }

    [Fact]
    public void AMaskedLayer_DrivesOnlyTheMaskedBones()
    {
        AnimatorController controller = new();
        AnimatorLayer layer = controller.AddLayer("Upper");
        layer.AddState("Pose", TwoBoneClip("Pose", 5f));
        layer.Mask = new AvatarMask().Include(HumanBodyBones.Spine);

        Animator animator = Setup(controller, out GameObject hips, out GameObject spine);

        animator.Advance(0.1f);

        spine.Transform.Position.Y.Should().BeApproximately(5f, 1e-5f);
        hips.Transform.Position.Y.Should().BeApproximately(0f, 1e-5f);
    }

    [Fact]
    public void TheSameLayerWithoutAMask_DrivesEverything()
    {
        AnimatorController controller = new();
        AnimatorLayer layer = controller.AddLayer("All");
        layer.AddState("Pose", TwoBoneClip("Pose", 5f));

        Animator animator = Setup(controller, out GameObject hips, out GameObject spine);

        animator.Advance(0.1f);

        spine.Transform.Position.Y.Should().BeApproximately(5f, 1e-5f);
        hips.Transform.Position.Y.Should().BeApproximately(5f, 1e-5f);
    }

    [Fact]
    public void ALayerMaskedWithoutAnAvatar_DrivesNothingRatherThanEverything()
    {
        AnimatorController controller = new();
        AnimatorLayer layer = controller.AddLayer("Upper");
        layer.AddState("Pose", TwoBoneClip("Pose", 5f));
        layer.Mask = new AvatarMask().Include(HumanBodyBones.Spine);

        GameObject root = Hierarchy(out GameObject hips, out GameObject spine);
        Animator animator = root.AddComponent(new Animator { Controller = controller });

        animator.Invoking(a => a.Advance(0.1f)).Should().NotThrow();
        spine.Transform.Position.Y.Should().BeApproximately(0f, 1e-5f);
        hips.Transform.Position.Y.Should().BeApproximately(0f, 1e-5f);
    }

    [Fact]
    public void AMaskGatesACrossFadeToo()
    {
        AnimatorController controller = new();
        AnimatorLayer layer = controller.AddLayer("Upper");

        AnimatorState from = layer.AddState("From", TwoBoneClip("From", 0f));
        AnimatorState to = layer.AddState("To", TwoBoneClip("To", 5f));

        from.TransitionTo(to).HasExitTime = true;
        from.Transitions[0].ExitTime = 0f;
        from.Transitions[0].Duration = 1f;

        layer.Mask = new AvatarMask().Include(HumanBodyBones.Spine);

        Animator animator = Setup(controller, out GameObject hips, out GameObject spine);

        // Mid-fade: the destination is halfway in — on the masked bone only.
        animator.Advance(0.5f);

        animator.IsInState("To").Should().BeFalse();
        spine.Transform.Position.Y.Should().BeApproximately(2.5f, 1e-4f);
        hips.Transform.Position.Y.Should().BeApproximately(0f, 1e-5f);
    }

    /// <summary>An animator over Root/Hips/Spine, wired to the straight rig's avatar.</summary>
    private Animator Setup(AnimatorController controller, out GameObject hips, out GameObject spine)
    {
        GameObject root = Hierarchy(out hips, out spine);

        return root.AddComponent(new Animator
        {
            Controller = controller,
            Avatar = HumanoidFixtures.BuildAvatar(HumanoidFixtures.StraightRig()),
        });
    }

    private GameObject Hierarchy(out GameObject hips, out GameObject spine)
    {
        GameObject root = new("Root");

        hips = new GameObject("Hips");
        hips.Transform.Parent = root.Transform;

        spine = new GameObject("Spine");
        spine.Transform.Parent = hips.Transform;

        Scene scene = new("Test.scene", [root]);
        scene.Start(_physics, _audio);

        return root;
    }

    /// <summary>One clip driving both the hips and the spine to a height, so the mask is one number to read.</summary>
    private static AnimationClip TwoBoneClip(string name, float height)
    {
        AnimationClip clip = new(name) { Length = 1f, WrapMode = AnimationWrapMode.Loop };

        foreach (string path in new[] { "Hips", "Hips/Spine" })
        {
            AnimationCurve curve = new(path, AnimationProperty.LocalPosition, AnimationAxis.Y);
            curve.AddKey(0f, height);
            curve.AddKey(1f, height);
            clip.AddCurve(curve);
        }

        return clip;
    }
}
