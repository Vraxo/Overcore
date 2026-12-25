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
using System.Linq;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// <see cref="LootopiaRiggedAvatar"/> as a component: it imports the template's armed character, builds one animator
/// state per pose the clip set carries, hides the island builder's capsule Body and re-parents its Gun onto the model's
/// weapon socket (keeping both as the fallback when the model cannot be imported), and publishes the player
/// controller's readouts to the Animator each tick. The selection rules themselves are covered by
/// LootopiaAvatarPosesTests; the aim rig's posing maths by LootopiaRigRecipeTests.
/// </summary>
public class LootopiaRiggedAvatarTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "overcore-lootopia-avatar", Guid.NewGuid().ToString("N"));

    public LootopiaRiggedAvatarTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Start_ImportsTheTemplateCharacterAndBuildsThePoseMachine()
    {
        GameObject player = new("Player");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar { ModelPath = TemplateModelPath() });

        avatar.Start();

        avatar.IsRigged.Should().BeTrue();
        Animator animator = player.GetComponent<Animator>()!;
        animator.Should().NotBeNull();
        animator.Controller.Should().NotBeNull();

        // One state per pose the armed clip set carries — every one of them a clip, not a plan.
        animator.Controller!.Layers.Should().ContainSingle();
        animator.Controller.Layers[0].States.Keys.Should().BeEquivalentTo(new[]
        {
            "Idle", "Locomotion", "Run", "Sprint", "CrouchIdle", "CrouchWalk", "Slide", "Jump", "Fall",
        });

        // The clips bake the rifle hold, so the runtime aim rig is not built unless it is asked for.
        player.GetComponent<RigBuilder>().Should().BeNull("the armed clips already hold the weapon");
        player.GetComponents<MultiAimConstraint>().Should().BeEmpty();
    }

    [Fact]
    public void Start_WithTheAimRigAskedFor_BuildsItForUnarmedClips()
    {
        GameObject player = new("Player");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar
        {
            ModelPath = TemplateModelPath("ual-mannequin.glb"),
            AimRig = true,
        });

        avatar.Start();

        avatar.IsRigged.Should().BeTrue();
        player.GetComponent<RigBuilder>().Should().NotBeNull();
        // Seven aim bones at aim.ts's fractions, plus the two-bone support arm.
        player.GetComponents<MultiAimConstraint>().Should().HaveCount(7);
        player.GetComponent<TwoBoneIKConstraint>().Should().NotBeNull();
    }

    [Fact]
    public void Start_HidesTheCapsuleBodyAndPutsTheGunOnTheWeaponSocket()
    {
        GameObject player = new("Player");
        GameObject body = CapsuleChild(player, "Body");
        GameObject gun = CapsuleChild(player, "Gun");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar { ModelPath = TemplateModelPath() });

        avatar.Start();
        // The gun is dressed after the builder's capsule is found, which headlessly is the same tick.
        avatar.Update(0.016f);

        body.ActiveSelf.Should().BeFalse();
        gun.ActiveSelf.Should().BeTrue("an armed character whose weapon was hidden has empty hands");
        gun.Transform.Parent.Should().NotBeNull();
        gun.Transform.Parent.GameObject!.Name.Should().Be(
            "weapon_socket", "the model says where a weapon goes; the rig must not position it per frame");
    }

    [Fact]
    public void Start_WithAMissingModel_StaysUnriggedAndKeepsTheCapsule()
    {
        GameObject player = new("Player");
        GameObject body = CapsuleChild(player, "Body");
        LootopiaRiggedAvatar avatar = player.AddComponent(new LootopiaRiggedAvatar
        {
            ModelPath = Path.Combine(_root, "no-such-character.glb"),
        });

        avatar.Start();

        avatar.IsRigged.Should().BeFalse();
        body.ActiveSelf.Should().BeTrue("the capsule is the fallback body when the import fails");
        player.GetComponent<Animator>().Should().BeNull();
    }

    [Fact]
    public void SceneTicks_WithAPlayerController_StandsAtIdle()
    {
        GameObject player = new("Player");
        player.AddComponent(new LootopiaMatch());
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

        // No input headlessly: the controller reports a still body, and the pose that means is the idle.
        avatar.Pose.Should().Be(LootopiaAvatarPose.Idle);
        Animator animator = player.GetComponent<Animator>()!;
        animator.GetFloat("MoveX").Should().BeApproximately(0f, 0.05f);
        animator.GetFloat("MoveY").Should().BeApproximately(0f, 0.05f);
        animator.GetInt(LootopiaRiggedAvatar.PoseParameter).Should().Be((int)LootopiaAvatarPose.Idle);
        animator.GetBool("Aiming").Should().BeFalse();
        controller.CurrentVelocity.Length().Should().BeLessThan(0.35f);
        controller.IsAimingNow.Should().BeFalse();
        controller.IsAirborneNow.Should().BeFalse();
    }

    [Fact]
    public void ArmedCharacter_CarriesEveryClipThePoseTableNamesAndTheSocket()
    {
        ImportedModel? imported = ModelImporter.Import(TemplateModelPath());
        imported.Should().NotBeNull();
        ImportedModel model = imported!;

        // The pose table is a list of names; a name that the shipped model does not carry is a pose that silently
        // never plays, which looks exactly like a character that liked standing still.
        foreach (LootopiaAvatarPose pose in Enum.GetValues<LootopiaAvatarPose>())
        {
            LootopiaAvatarClips.ClipNames(pose)
                .Should().Contain(name => model.Clips.ContainsKey(name), "{0} needs a clip the model has", pose);
        }

        FindBone(model.Roots.Select(root => root.Transform), "weapon_socket")
            .Should().NotBeNull("the character's rifle is parented to the model's own socket");
    }

    private static GameObject? FindBone(IEnumerable<Transform> roots, string boneName)
    {
        foreach (Transform root in roots)
        {
            GameObject? found = Walk(root, boneName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static GameObject? Walk(Transform node, string boneName)
    {
        if (node.GameObject?.Name == boneName)
        {
            return node.GameObject;
        }

        foreach (Transform child in node.Children)
        {
            GameObject? found = Walk(child, boneName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private string TemplateModelPath(string fileName = "ual-armed.glb")
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(_root, "Avatar" + Guid.NewGuid().ToString("N"), ProjectTemplateCatalog.LootopiaId);

        return Path.Combine(projectPath, "Assets", fileName);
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
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
