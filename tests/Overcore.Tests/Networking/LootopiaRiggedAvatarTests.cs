using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Networking;
using Overcore.Projects;
using Overcore.Rendering;
using System;
using System.IO;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// <see cref="LootopiaRiggedAvatar"/> as a component: it imports the unified template's
/// mannequin and builds the locomotion controller + aim rig on its object, hides the island
/// builder's capsule Body/Gun once the mannequin is in place (and keeps them as the fallback
/// when the model cannot be imported), and publishes the player controller's readouts to the
/// Animator each tick. The rig recipe's posing maths is covered by LootopiaRigRecipeTests.
/// </summary>
public class LootopiaRiggedAvatarTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "overcore-lootopia-avatar", Guid.NewGuid().ToString("N"));

    public LootopiaRiggedAvatarTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Start_ImportsTheTemplateMannequinAndBuildsTheRig()
    {
        GameObject player = new("Player");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar { ModelPath = TemplateModelPath() });

        avatar.Start();

        avatar.IsRigged.Should().BeTrue();
        Animator animator = player.GetComponent<Animator>()!;
        animator.Should().NotBeNull();
        animator.Controller.Should().NotBeNull();
        player.GetComponent<RigBuilder>().Should().NotBeNull();
        // Seven aim bones at aim.ts's fractions, plus the two-bone support arm.
        player.GetComponents<MultiAimConstraint>().Should().HaveCount(7);
        player.GetComponent<TwoBoneIKConstraint>().Should().NotBeNull();
    }

    [Fact]
    public void Start_HidesTheBuildersCapsuleBodyAndGun()
    {
        GameObject player = new("Player");
        GameObject body = CapsuleChild(player, "Body");
        GameObject gun = CapsuleChild(player, "Gun");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar { ModelPath = TemplateModelPath() });

        avatar.Start();

        body.ActiveSelf.Should().BeFalse();
        gun.ActiveSelf.Should().BeFalse();
    }

    [Fact]
    public void Start_WithAMissingModel_StaysUnriggedAndKeepsTheCapsule()
    {
        GameObject player = new("Player");
        GameObject body = CapsuleChild(player, "Body");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar
        {
            ModelPath = Path.Combine(_root, "no-such-mannequin.glb"),
        });

        avatar.Start();

        avatar.IsRigged.Should().BeFalse();
        body.ActiveSelf.Should().BeTrue("the capsule is the fallback body when the import fails");
        player.GetComponent<Animator>().Should().BeNull();
    }

    [Fact]
    public void SceneTicks_WithAPlayerController_PublishesIdleLocomotion()
    {
        GameObject player = new("Player");
        LootopiaSession session = player.AddComponent(new LootopiaSession());
        LootopiaMatch match = player.AddComponent(new LootopiaMatch());
        match.Session = session;
        LootopiaPlayerController controller = player.AddComponent(new LootopiaPlayerController());
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar { ModelPath = TemplateModelPath() });

        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Scene scene = new("Test.scene", [player]);
        scene.Start(physics, audio);
        for (int step = 0; step < 5; step++)
        {
            scene.Update(0.016f);
        }

        avatar.IsSuspended.Should().BeFalse("a throwing Update suspends the script");
        avatar.IsRigged.Should().BeTrue();

        // No input headlessly: the controller reports a still body and the rig stays at idle.
        Animator animator = player.GetComponent<Animator>()!;
        animator.GetFloat("MoveX").Should().BeApproximately(0f, 0.05f);
        animator.GetFloat("MoveY").Should().BeApproximately(0f, 0.05f);
        animator.GetBool("Aiming").Should().BeFalse();
        controller.CurrentVelocity.Length().Should().BeLessThan(0.35f);
        controller.IsAimingNow.Should().BeFalse();
        controller.IsAirborneNow.Should().BeFalse();
    }

    private string TemplateModelPath()
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(_root, "Avatar" + Guid.NewGuid().ToString("N"), ProjectTemplateCatalog.LootopiaId);
        return Path.Combine(projectPath, "Assets", "ual-mannequin.glb");
    }

    private static GameObject CapsuleChild(GameObject player, string name)
    {
        GameObject child = new(name);
        child.Transform.SetParent(player.Transform, worldPositionStays: false);
        child.AddComponent(new MeshRenderer { Mesh = Mesh.CreateCapsule(0.4f, 0.9f), MeshName = string.Empty });
        return child;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
