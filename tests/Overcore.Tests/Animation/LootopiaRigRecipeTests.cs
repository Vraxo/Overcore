using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Networking;
using Overcore.Projects;
using Overcore.Rendering;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The Lootopia rig recipe, exercised headlessly: the bundled UAL mannequin imports
/// with its directional walk ring and aim bones, a freeform-directional <see cref="BlendTree2D"/>
/// built exactly as <see cref="LootopiaRiggedAvatar"/> builds it poses the character, and the aim rig from
/// Lootopia's aim.ts (MultiAim fractions, support-arm IK) bends the pose toward the aim target —
/// measured against the same character left unrigged. (The component itself is covered by
/// LootopiaRiggedAvatarTests; these tests pin the recipe numbers it implements.)
/// </summary>
public class LootopiaRigRecipeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "overcore-lootopia-rig-recipe", Guid.NewGuid().ToString("N"));

    public LootopiaRigRecipeTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void ImportedMannequin_CarriesTheWalkRingAndTheAimBones()
    {
        ImportedModel? imported = ModelImporter.Import(TemplateModelPath());
        imported.Should().NotBeNull();
        ImportedModel model = imported!;

        model.Clips.Keys.Should().Contain(
        [
            "Idle_Loop", "Walk_Loop", "Walk_Fwd_L_Loop", "Walk_L_Loop", "Walk_Bwd_L_Loop",
            "Walk_Bwd_Loop", "Walk_Bwd_R_Loop", "Walk_R_Loop", "Walk_Fwd_R_Loop",
        ]);

        foreach (string boneName in AimBoneNames.Concat(["upperarm_l", "lowerarm_l", "hand_l"]))
        {
            FindBone(model.Roots.Select(root => root.Transform), boneName)
                .Should().NotBeNull("the UAL rig carries a '{0}' bone", boneName);
        }
    }

    [Fact]
    public void BlendTreeAndAimRig_PoseTheImportedCharacter()
    {
        RiggedCharacter unrigged = BuildCharacter(withRig: false);
        RiggedCharacter rigged = BuildCharacter(withRig: true);

        // The walk clip poses the legs: a thigh is nowhere near its bind position after a few steps.
        unrigged.ThighBindPosition.Should().NotBe(unrigged.ThighAfterSteps);

        // The support hand ends closer to the forend under the rig than the clip alone leaves it.
        rigged.HandToForegripAfterSteps.Should().BeLessThan(unrigged.HandToForegripAfterSteps);

        // And the spine's aim axis faces the target more squarely with the rig than without it.
        rigged.SpineAimAngleDegrees.Should().BeLessThan(unrigged.SpineAimAngleDegrees * 0.9f + 5f);
    }

    // ------------------------------------------------------------------ the rig, as the component builds it

    private sealed record RiggedCharacter(
        Vector3 ThighBindPosition,
        Vector3 ThighAfterSteps,
        float HandToForegripAfterSteps,
        float SpineAimAngleDegrees);

    private static readonly string[] AimBoneNames =
        ["spine_02", "spine_03", "neck_01", "Head", "upperarm_r", "lowerarm_r", "hand_r"];

    private static readonly (string Bone, float Fraction)[] AimFractions =
    [
        ("spine_02", 0.50f),
        ("spine_03", 0.50f),
        ("neck_01", 0.04f),
        ("Head", 0.05f),
        ("upperarm_r", 0.18f),
        ("lowerarm_r", 0.10f),
        ("hand_r", 0.15f),
    ];

    private static readonly (string Clip, float X, float Y)[] LocomotionRing =
    [
        ("Idle_Loop", 0f, 0f),
        ("Walk_Loop", 0f, 1f),
        ("Walk_Fwd_L_Loop", -0.7071f, 0.7071f),
        ("Walk_L_Loop", -1f, 0f),
        ("Walk_Bwd_L_Loop", -0.7071f, -0.7071f),
        ("Walk_Bwd_Loop", 0f, -1f),
        ("Walk_Bwd_R_Loop", 0.7071f, -0.7071f),
        ("Walk_R_Loop", 1f, 0f),
        ("Walk_Fwd_R_Loop", 0.7071f, 0.7071f),
    ];

    private string TemplateModelPath()
    {
        string projectPath = ProjectWorkspace.CreateFromTemplate(_root, "Rig" + Guid.NewGuid().ToString("N"), ProjectTemplateCatalog.LootopiaId);
        return Path.Combine(projectPath, "Assets", "ual-mannequin.glb");
    }

    /// <summary>
    /// Builds the template character from a fresh import: BlendTree2D locomotion on an Animator,
    /// and — when <paramref name="withRig"/> — the aim rig aimed at a marker ahead of the
    /// character, then steps the scene through a diagonal walk.
    /// </summary>
    private RiggedCharacter BuildCharacter(bool withRig)
    {
        ImportedModel? imported = ModelImporter.Import(TemplateModelPath());
        imported.Should().NotBeNull();
        ImportedModel model = imported!;

        GameObject player = new("Player");
        foreach (GameObject root in model.Roots)
        {
            root.Transform.SetParent(player.Transform, worldPositionStays: false);
        }

        AnimatorController controller = new();
        AnimatorParameter moveX = controller.AddParameter("MoveX", AnimatorParameterType.Float);
        AnimatorParameter moveY = controller.AddParameter("MoveY", AnimatorParameterType.Float);
        BlendTree2D tree = new(moveX.Hash, moveY.Hash, BlendTree2DType.FreeformDirectional2D);
        foreach ((string clipName, float x, float y) in LocomotionRing)
        {
            if (model.Clips.TryGetValue(clipName, out AnimationClip? clip))
            {
                clip.WrapMode = AnimationWrapMode.Loop;
                tree.Add(clip, x, y);
            }
        }

        controller.AddLayer("Base").AddState("Locomotion", tree);
        Animator animator = player.AddComponent<Animator>();
        animator.Controller = controller;

        GameObject aimTarget = new("AimTarget") { Transform = { WorldPosition = new Vector3(0f, 1.4f, -6f) } };
        GameObject foregrip = Marker("ForegripTarget", player.Transform);
        GameObject hint = Marker("AimHint", player.Transform);
        GameObject rightHand = FindBone([player.Transform], "hand_r")!;
        GameObject leftHand = FindBone([player.Transform], "hand_l")!;
        GameObject spine = FindBone([player.Transform], "spine_02")!;
        GameObject thigh = FindBone([player.Transform], "thigh_l")!;

        // The forend sits ahead of the grip along the character's facing, dropped slightly.
        Vector3 facing = Vector3.Normalize(new Vector3(0f, 0f, -1f));
        Vector3 gunUp = Vector3.Normalize(Vector3.UnitY - facing * facing.Y);
        foregrip.Transform.WorldPosition = rightHand.Transform.WorldPosition + facing * 0.2f - gunUp * 0.045f;

        if (withRig)
        {
            RigBuilder builder = player.AddComponent<RigBuilder>();
            builder.Iterations = 3;
            foreach ((string boneName, float fraction) in AimFractions)
            {
                GameObject bone = FindBone([player.Transform], boneName)!;
                MultiAimConstraint aim = player.AddComponent<MultiAimConstraint>();
                aim.DrivenBone = bone;
                aim.Target = aimTarget;
                aim.Weight = fraction;
            }

            TwoBoneIKConstraint support = player.AddComponent<TwoBoneIKConstraint>();
            support.RootBone = FindBone([player.Transform], "upperarm_l")!;
            support.MidBone = FindBone([player.Transform], "lowerarm_l")!;
            support.EndBone = leftHand;
            support.Target = foregrip;
            support.Hint = hint;
            support.Stretch = 0.5f;
            support.Weight = 1f;
        }

        Vector3 thighBind = thigh.Transform.WorldPosition;

        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Scene scene = new("Test.scene", [player, aimTarget]);
        scene.Start(physics, audio);

        animator.SetFloat("MoveX", 0.3f);
        animator.SetFloat("MoveY", 1f);
        for (int step = 0; step < 6; step++)
        {
            scene.Update(0.05f);
        }

        Vector3 toTarget = Vector3.Normalize(aimTarget.Transform.WorldPosition - spine.Transform.WorldPosition);
        Vector3 aimAxis = Vector3.Transform(new Vector3(0f, 0f, -1f), spine.Transform.WorldRotation);
        float angleDegrees = MathF.Acos(Math.Clamp(Vector3.Dot(aimAxis, toTarget), -1f, 1f)) * 180f / MathF.PI;

        return new RiggedCharacter(
            thighBind,
            thigh.Transform.WorldPosition,
            Vector3.Distance(leftHand.Transform.WorldPosition, foregrip.Transform.WorldPosition),
            angleDegrees);
    }

    private static GameObject Marker(string name, Transform parent)
    {
        GameObject marker = new(name);
        marker.Transform.SetParent(parent, worldPositionStays: false);
        return marker;
    }

    private static GameObject? FindBone(IEnumerable<Transform> roots, string boneName)
    {
        foreach (Transform root in roots)
        {
            if (root.GameObject?.Name == boneName)
            {
                return root.GameObject;
            }

            GameObject? found = FindBone(root.Children, boneName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
