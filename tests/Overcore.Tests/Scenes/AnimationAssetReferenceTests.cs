using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Tests.AnimationTests;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Scenes;

/// <summary>
/// Scene-side asset links (<c>docs/animation.md</c> §6): an AnimationPlayer's clip, an Animator's controller and
/// avatar serialize as asset guid references to their <c>.anim</c>/<c>.controller</c>/<c>.avatar</c> files, and a
/// SkinnedMesh's skeleton serializes its bone list by the scene's own object ids — both knitting back up on load.
/// </summary>
public class AnimationAssetReferenceTests : IDisposable
{
    private readonly string? _previousRoot;
    private readonly TempAssets _assets = new();

    public AnimationAssetReferenceTests()
    {
        _previousRoot = ProjectFiles.ProjectRoot;
        ProjectFiles.ProjectRoot = _assets.Root;
    }

    public void Dispose()
    {
        ProjectFiles.ProjectRoot = _previousRoot;
        _assets.Dispose();
    }

    private static SceneLoader NewLoader()
    {
        SceneLoader loader = new(null!);
        ComponentDeserializer.RegisterFactories(loader, null!);
        return loader;
    }

    [Fact]
    public void SceneYaml_RoundTripsClipControllerAndAvatarByAssetGuid()
    {
        // The files the scene will point at.
        AnimationClip clip = new("Run") { Length = 0.8f };
        AnimationCurve curve = new("Armature/Hips", AnimationProperty.LocalPosition, AnimationAxis.X);
        curve.AddKey(0f, 0f);
        curve.AddKey(0.8f, 1f);
        clip.AddCurve(curve);
        string clipPath = _assets.Path("Hero@Run.anim");
        AnimationClipAsset.Save(clipPath, clip);
        string clipGuid = AssetMeta.GetOrCreate(clipPath);

        AnimatorController controller = new("Locomotion");
        controller.AddParameter("Speed", AnimatorParameterType.Float);
        controller.AddLayer("Base").AddState("Run", AnimationClipAsset.Load(clipPath));
        string controllerPath = _assets.Path("Locomotion.controller");
        AnimatorControllerAsset.Save(controllerPath, controller);
        string controllerGuid = AssetMeta.GetOrCreate(controllerPath);

        string avatarPath = _assets.Path("Hero.avatar");
        AvatarAsset.Save(avatarPath, HumanoidFixtures.StraightRig());
        string avatarGuid = AssetMeta.GetOrCreate(avatarPath);

        // The scene: each component holds the asset value its loader stamped with identity.
        GameObject player = new("Player");
        AnimationPlayer animationPlayer = player.AddComponent<AnimationPlayer>();
        animationPlayer.Clip = AnimationClipAsset.Load(clipPath);

        GameObject rig = new("Rig");
        Animator animator = rig.AddComponent<Animator>();
        animator.Controller = AnimatorControllerAsset.Load(controllerPath);
        Avatar avatar = Avatar.BuildHumanAvatar(HumanoidFixtures.StraightRig(), "Hero").Avatar!;
        avatar.AssetPath = avatarPath;
        animator.Avatar = avatar;

        SceneSerializer serializer = new();
        string yaml = serializer.SerializeSceneToString([player, rig]);

        yaml.Should().Contain(clipGuid, "the clip is linked by its .meta guid");
        yaml.Should().Contain(controllerGuid, "the controller is linked by its .meta guid");
        yaml.Should().Contain(avatarGuid, "the avatar's file is linked the same way");
        yaml.Should().Contain("Type: AnimationClip");
        yaml.Should().Contain("Type: AnimatorController");
        yaml.Should().Contain("Type: Avatar");

        List<GameObject> loaded = NewLoader().LoadSceneFromYaml(yaml);
        GameObject loadedPlayer = loaded.Single(go => go.Name == "Player");
        GameObject loadedRig = loaded.Single(go => go.Name == "Rig");

        AnimationPlayer loadedPlayerComponent = loadedPlayer.GetComponent<AnimationPlayer>()!;
        loadedPlayerComponent.Clip.Should().NotBeNull("the guid resolves back to the file");
        loadedPlayerComponent.Clip!.Name.Should().Be("Run");
        loadedPlayerComponent.Clip.AssetGuid.Should().Be(clipGuid);
        loadedPlayerComponent.Clip.Curves.Should().HaveCount(1);

        Animator loadedAnimator = loadedRig.GetComponent<Animator>()!;
        loadedAnimator.Controller.Should().NotBeNull();
        loadedAnimator.Controller!.Name.Should().Be("Locomotion");
        loadedAnimator.Controller.AssetGuid.Should().Be(controllerGuid);
        loadedAnimator.Controller.Parameters.Should().ContainSingle(p => p.Name == "Speed");

        loadedAnimator.Avatar.Should().NotBeNull("the .avatar file rebuilds a working Avatar");
        loadedAnimator.Avatar!.AssetGuid.Should().Be(avatarGuid);
        loadedAnimator.Avatar.Description.Human.Count.Should().Be(HumanoidFixtures.StraightRig().Human.Count);

        // A scene re-saved from what it loaded still quotes the same guids.
        string resaved = serializer.SerializeSceneToString(loaded);
        resaved.Should().Contain(clipGuid);
        resaved.Should().Contain(controllerGuid);
        resaved.Should().Contain(avatarGuid);
    }

    [Fact]
    public void SceneYaml_RoundTripsSkeletonBonesByObjectId()
    {
        GameObject armature = new("Armature");
        GameObject hips = new("Hips");
        hips.Transform.Parent = armature.Transform;
        GameObject spine = new("Spine");
        spine.Transform.Parent = hips.Transform;

        Skeleton skeleton = new() { Name = "Armature", RootBone = armature };
        skeleton.AddBone(hips, Matrix4x4.Identity);
        skeleton.AddBone(spine, Matrix4x4.CreateTranslation(0.25f, 0f, 0f));

        GameObject mesh = new("Mesh");
        SkinnedMesh skinned = mesh.AddComponent<SkinnedMesh>();
        skinned.Skeleton = skeleton;

        SceneSerializer serializer = new();
        string yaml = serializer.SerializeSceneToString([armature, hips, spine, mesh]);

        yaml.Should().Contain("BindPoseInverses:");
        yaml.Should().Contain("Bones:");
        yaml.Should().Contain("Object:", "bones are links to the scene's objects, not structural copies");

        List<GameObject> loaded = NewLoader().LoadSceneFromYaml(yaml);
        GameObject loadedMesh = loaded.Single(go => go.Name == "Mesh");
        Skeleton? loadedSkeleton = loadedMesh.GetComponent<SkinnedMesh>()!.Skeleton;

        loadedSkeleton.Should().NotBeNull();
        loadedSkeleton!.Name.Should().Be("Armature");
        loadedSkeleton.BoneCount.Should().Be(2);
        loadedSkeleton.Bones[0].Should().BeSameAs(
            loaded.Single(go => go.Name == "Hips"),
            "the bone list rebinds to the loaded hierarchy, by object id");
        loadedSkeleton.Bones[1].Should().BeSameAs(loaded.Single(go => go.Name == "Spine"));
        loadedSkeleton.RootBone.Should().BeSameAs(loaded.Single(go => go.Name == "Armature"));
        loadedSkeleton.BindPoseInverses[1].M41.Should().BeApproximately(0.25f, 1e-6f);
    }

    [Fact]
    public void SceneYaml_MissingAssetFileResolvesToNull()
    {
        GameObject player = new("Player");
        AnimationPlayer animationPlayer = player.AddComponent<AnimationPlayer>();
        animationPlayer.Clip = new AnimationClip("Gone") { AssetPath = "Assets/Gone.anim" };

        SceneSerializer serializer = new();
        string yaml = serializer.SerializeSceneToString([player]);
        yaml.Should().Contain("Assets/Gone.anim", "the link is written even when the file is not there yet");

        List<GameObject> loaded = NewLoader().LoadSceneFromYaml(yaml);
        loaded.Single(go => go.Name == "Player").GetComponent<AnimationPlayer>()!.Clip
            .Should().BeNull("a link whose file cannot be found resolves to None, not to a broken value");
    }

    [Fact]
    public void ClipWithNoFileIsNotWrittenToTheScene()
    {
        GameObject player = new("Player");
        AnimationPlayer animationPlayer = player.AddComponent<AnimationPlayer>();
        animationPlayer.Clip = new AnimationClip("InMemory");

        SceneSerializer serializer = new();
        string yaml = serializer.SerializeSceneToString([player]);
        yaml.Should().NotContain("Clip:", "a clip with no asset has no link to write — save the .anim first");

        List<GameObject> loaded = NewLoader().LoadSceneFromYaml(yaml);
        loaded.Single(go => go.Name == "Player").GetComponent<AnimationPlayer>()!.Clip.Should().BeNull();
    }
}
