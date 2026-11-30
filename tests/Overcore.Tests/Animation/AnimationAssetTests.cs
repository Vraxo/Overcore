using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The `.anim` and `.controller` files (docs/animation.md §6): a clip and a state machine written to YAML with
/// their `.meta` guids and read back whole — the documented field names, condition and blend-tree parameters by
/// name next to their hashes, and the graph knitted back together from the names the file quotes.
/// </summary>
public class AnimationAssetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public AnimationAssetTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PathFor(string name) => Path.Combine(_directory, name);

    [Fact]
    public void Clip_SaveAndLoadRoundTripsEverything()
    {
        AnimationClip clip = new("Run")
        {
            SourcePath = "Hero@Run",
            Length = 0.8333f,
            FrameRate = 24f,
            WrapMode = AnimationWrapMode.PingPong,
            Interpolation = AnimationInterpolation.Constant,
        };

        AnimationCurve position = new("Hips/Spine", AnimationProperty.LocalPosition, AnimationAxis.Y)
        {
            Interpolation = AnimationInterpolation.Cubic,
        };

        position.AddKey(new AnimationKey(0f, 0f, 0.5f, -0.25f));
        position.AddKey(new AnimationKey(0.4166f, 0.06f, 0.1f, 0.1f));
        clip.AddCurve(position);

        AnimationCurve rotation = new("Hips", AnimationProperty.LocalRotation, AnimationAxis.W);
        rotation.AddKey(0f, 1f);
        rotation.AddKey(1f, 0.9f);
        clip.AddCurve(rotation);

        clip.AddEvent(new AnimationEvent("Footstep", 0.25f) { StringParameter = "grass", IntParameter = 3, FloatParameter = 1.5f });
        clip.AddEvent(new AnimationEvent("Land", 0.5f));

        string path = PathFor("Run.anim");
        AnimationClipAsset.Save(path, clip);
        File.Exists(path + AssetMeta.Suffix).Should().BeTrue("every asset carries its .meta guid sidecar");

        AnimationClip loaded = AnimationClipAsset.Load(path);

        loaded.Name.Should().Be("Run");
        loaded.SourcePath.Should().Be("Hero@Run");
        loaded.Length.Should().BeApproximately(0.8333f, 1e-5f);
        loaded.FrameRate.Should().Be(24f);
        loaded.WrapMode.Should().Be(AnimationWrapMode.PingPong);
        loaded.Interpolation.Should().Be(AnimationInterpolation.Constant);

        loaded.Curves.Should().HaveCount(2);

        AnimationCurve loadedPosition = loaded.Curves[0];
        loadedPosition.BonePath.Should().Be("Hips/Spine");
        loadedPosition.Property.Should().Be(AnimationProperty.LocalPosition);
        loadedPosition.Axis.Should().Be(AnimationAxis.Y);
        loadedPosition.Interpolation.Should().Be(AnimationInterpolation.Cubic);
        loadedPosition.Keys.Should().HaveCount(2);
        loadedPosition.Keys[0].Time.Should().Be(0f);
        loadedPosition.Keys[0].InTangent.Should().Be(0.5f);
        loadedPosition.Keys[0].OutTangent.Should().Be(-0.25f);
        loadedPosition.Keys[1].Time.Should().BeApproximately(0.4166f, 1e-5f);
        loadedPosition.Keys[1].Value.Should().BeApproximately(0.06f, 1e-6f);

        AnimationCurve loadedRotation = loaded.Curves[1];
        loadedRotation.BonePath.Should().Be("Hips");
        loadedRotation.Interpolation.Should().Be(AnimationInterpolation.Linear);
        loadedRotation.Keys[1].Value.Should().BeApproximately(0.9f, 1e-6f);

        loaded.Events.Should().HaveCount(2);
        loaded.Events[0].Function.Should().Be("Footstep");
        loaded.Events[0].Time.Should().BeApproximately(0.25f, 1e-6f);
        loaded.Events[0].StringParameter.Should().Be("grass");
        loaded.Events[0].IntParameter.Should().Be(3);
        loaded.Events[0].FloatParameter.Should().BeApproximately(1.5f, 1e-6f);
        loaded.Events[1].Function.Should().Be("Land");
        loaded.Events[1].StringParameter.Should().BeEmpty();
        loaded.Events[1].IntParameter.Should().Be(0);
    }

    [Fact]
    public void Clip_WritesTheDocumentedShape()
    {
        // The §6 sample, verbatim: the field names are the contract.
        AnimationClip clip = new("Run") { Length = 0.8333f };
        AnimationCurve curve = new(string.Empty, AnimationProperty.LocalPosition, AnimationAxis.Y);
        curve.AddKey(0f, 0f);
        curve.AddKey(0.4166f, 0.06f);
        clip.AddCurve(curve);
        clip.AddEvent(new AnimationEvent("Footstep", 0.25f) { StringParameter = "grass" });

        string path = PathFor("Run.anim");
        AnimationClipAsset.Save(path, clip);
        string text = File.ReadAllText(path);

        text.Should().Contain("Name: Run");
        text.Should().Contain("WrapMode: Loop");
        text.Should().Contain("Property: localPosition");
        text.Should().Contain("Axis: y");
        text.Should().Contain("Function: Footstep");
        text.Should().Contain("StringParameter: grass");

        // Keys carry just a time and a value until tangents matter.
        text.Should().NotContain("InTangent");
    }

    [Fact]
    public void Controller_SaveAndLoadRoundTripsTheMachine()
    {
        AnimatorController controller = new("Locomotion");
        AnimatorParameter speed = controller.AddParameter("Speed", AnimatorParameterType.Float);
        speed.FloatValue = 2.5f;
        controller.AddParameter("Jump", AnimatorParameterType.Trigger);

        AnimatorLayer layer = controller.AddLayer("Base");
        layer.Weight = 0.75f;
        layer.BlendMode = AnimatorLayerBlendMode.Additive;

        AvatarMask mask = new() { Name = "UpperBody" };
        mask.Include(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
        layer.Mask = mask;

        AnimationClip idle = new("Idle") { Length = 1f };
        AnimationClip walk = new("Walk") { Length = 0.8f };
        AnimationClip run = new("Run") { Length = 0.6f };

        AnimatorState idleState = layer.AddState("Idle", idle);
        AnimatorState move = layer.AddState("Move");
        move.Speed = 1.5f;
        move.CycleOffset = 0.25f;

        BlendTree1D tree = new(AnimatorController.StringToHash("Speed"));
        tree.Add(walk, 0.5f);
        tree.Add(run, 1.5f);
        move.Motion = tree;

        AnimatorTransition toMove = idleState.TransitionTo(move);
        toMove.Duration = 0.2f;
        toMove.HasExitTime = true;
        toMove.ExitTime = 0.9f;
        toMove.TransitionOffset = 0.1f;
        toMove.When(AnimatorController.StringToHash("Speed"), AnimatorConditionMode.Greater, 0.1f);

        AnimatorTransition toIdle = move.TransitionTo(idleState);
        toIdle.When(AnimatorController.StringToHash("Jump"), AnimatorConditionMode.If);

        AnimatorTransition hit = layer.AnyState(idleState);
        hit.Duration = 0.05f;

        AnimationPose reference = new();
        reference.Set("Hips", new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);
        layer.AdditiveReferencePose = reference;

        string path = PathFor("Locomotion.controller");
        AnimatorControllerAsset.Save(path, controller);
        File.Exists(path + AssetMeta.Suffix).Should().BeTrue("every asset carries its .meta guid sidecar");

        AnimatorController loaded = AnimatorControllerAsset.Load(path);

        loaded.Name.Should().Be("Locomotion");
        loaded.Parameters.Should().HaveCount(2);
        loaded.FindParameter("Speed")!.Type.Should().Be(AnimatorParameterType.Float);
        loaded.FindParameter("Speed")!.FloatValue.Should().BeApproximately(2.5f, 1e-5f);
        loaded.FindParameter("Jump")!.Type.Should().Be(AnimatorParameterType.Trigger);

        loaded.Layers.Should().HaveCount(1);
        AnimatorLayer loadedLayer = loaded.Layers[0];
        loadedLayer.Name.Should().Be("Base");
        loadedLayer.Weight.Should().BeApproximately(0.75f, 1e-5f);
        loadedLayer.BlendMode.Should().Be(AnimatorLayerBlendMode.Additive);

        loadedLayer.Mask.Should().NotBeNull();
        loadedLayer.Mask!.Name.Should().Be("UpperBody");
        loadedLayer.Mask.Bones.Should().Equal(
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);

        loadedLayer.States.Should().HaveCount(2);
        AnimatorState loadedIdle = loaded.FindState("Idle")!;
        AnimatorState loadedMove = loaded.FindState("Move")!;
        loadedLayer.DefaultState.Should().BeSameAs(loadedIdle);
        loadedMove.Speed.Should().BeApproximately(1.5f, 1e-5f);
        loadedMove.CycleOffset.Should().BeApproximately(0.25f, 1e-5f);

        // The motions come back whole: the idle's clip and the move's blend tree with both entries.
        ClipMotion idleMotion = loadedIdle.Motion.Should().BeOfType<ClipMotion>().Subject;
        idleMotion.Clip.Name.Should().Be("Idle");

        BlendTree1D treeMotion = loadedMove.Motion.Should().BeOfType<BlendTree1D>().Subject;
        treeMotion.ParameterHash.Should().Be(AnimatorController.StringToHash("Speed"));
        treeMotion.Entries.Should().HaveCount(2);
        treeMotion.Entries[0].Clip.Name.Should().Be("Walk");
        treeMotion.Entries[0].Threshold.Should().BeApproximately(0.5f, 1e-5f);
        treeMotion.Entries[1].Clip.Name.Should().Be("Run");
        treeMotion.Entries[1].Threshold.Should().BeApproximately(1.5f, 1e-5f);

        // The transitions quote names, and the names knit the same graph back together.
        loadedIdle.Transitions.Should().HaveCount(1);
        AnimatorTransition loadedToMove = loadedIdle.Transitions[0];
        loadedToMove.Destination.Should().BeSameAs(loadedMove);
        loadedToMove.Duration.Should().BeApproximately(0.2f, 1e-5f);
        loadedToMove.HasExitTime.Should().BeTrue();
        loadedToMove.ExitTime.Should().BeApproximately(0.9f, 1e-5f);
        loadedToMove.TransitionOffset.Should().BeApproximately(0.1f, 1e-5f);
        loadedToMove.Conditions.Should().HaveCount(1);
        loadedToMove.Conditions[0].ParameterHash.Should().Be(AnimatorController.StringToHash("Speed"));
        loadedToMove.Conditions[0].Mode.Should().Be(AnimatorConditionMode.Greater);
        loadedToMove.Conditions[0].Threshold.Should().BeApproximately(0.1f, 1e-5f);

        loadedMove.Transitions.Should().HaveCount(1);
        loadedMove.Transitions[0].Destination.Should().BeSameAs(loadedIdle);
        loadedMove.Transitions[0].Conditions[0].Mode.Should().Be(AnimatorConditionMode.If);

        loadedLayer.AnyStateTransitions.Should().HaveCount(1);
        loadedLayer.AnyStateTransitions[0].Destination.Should().BeSameAs(loadedIdle);
        loadedLayer.AnyStateTransitions[0].Duration.Should().BeApproximately(0.05f, 1e-5f);

        loadedLayer.AdditiveReferencePose.Should().NotBeNull();
        loadedLayer.AdditiveReferencePose!.GetPosition("Hips").Y.Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void Controller_WritesTheDocumentedShape_AndParameterNamesNotHashes()
    {
        // The §6 table, verbatim: Parameters, Layers → States / Transitions — and the file format's own rule:
        // anything that persists a hash persists the name next to it.
        AnimatorController controller = new("Locomotion");
        controller.AddParameter("Speed", AnimatorParameterType.Float);

        AnimatorLayer layer = controller.AddLayer("Base");
        AnimatorState idle = layer.AddState("Idle", new AnimationClip("Idle") { Length = 1f });
        AnimatorState run = layer.AddState("Run", new AnimationClip("Run") { Length = 1f });

        AnimatorTransition transition = idle.TransitionTo(run);
        transition.When(AnimatorController.StringToHash("Speed"), AnimatorConditionMode.Greater, 0.1f);

        string path = PathFor("Locomotion.controller");
        AnimatorControllerAsset.Save(path, controller);
        string text = File.ReadAllText(path);

        text.Should().Contain("Parameters:");
        text.Should().Contain("Layers:");
        text.Should().Contain("States:");
        text.Should().Contain("Transitions:");
        text.Should().Contain("Parameter: Speed");
        text.Should().NotContain("ParameterHash");
    }

    [Fact]
    public void Controller_UnresolvedHashesSurviveTheRoundTrip()
    {
        // A condition and a blend tree on a parameter the controller never declared: the name cannot be
        // recovered, so the file keeps the hash itself — and the round trip is exact anyway.
        AnimatorController controller = new("Orphan");
        AnimatorLayer layer = controller.AddLayer("Base");
        AnimatorState idle = layer.AddState("Idle", new AnimationClip("Idle") { Length = 1f });
        AnimatorState run = layer.AddState("Run", new AnimationClip("Run") { Length = 1f });

        int orphan = AnimatorController.StringToHash("Ghost");

        AnimatorTransition transition = idle.TransitionTo(run);
        transition.When(orphan, AnimatorConditionMode.IfNot, 0.5f);

        BlendTree1D tree = new(orphan);
        tree.Add(new AnimationClip("A") { Length = 1f }, 0f);
        run.Motion = tree;

        string path = PathFor("Orphan.controller");
        AnimatorControllerAsset.Save(path, controller);
        File.ReadAllText(path).Should().Contain("ParameterHash:");

        AnimatorController loaded = AnimatorControllerAsset.Load(path);

        AnimatorTransition loadedTransition = loaded.FindState("Idle")!.Transitions[0];
        loadedTransition.Conditions.Should().HaveCount(1);
        loadedTransition.Conditions[0].ParameterHash.Should().Be(orphan);
        loadedTransition.Conditions[0].Mode.Should().Be(AnimatorConditionMode.IfNot);
        loadedTransition.Conditions[0].Threshold.Should().BeApproximately(0.5f, 1e-5f);

        BlendTree1D loadedTree = loaded.FindState("Run")!.Motion.Should().BeOfType<BlendTree1D>().Subject;
        loadedTree.ParameterHash.Should().Be(orphan);
    }
}
