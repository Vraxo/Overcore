using AwesomeAssertions;
using Overcore.AI;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AI;

/// <summary>
/// The `.behavior` YAML asset (docs/ai.md §6): schema and graph round-trip whole with the
/// `.meta` guid sidecar, node Type names are the shipped names in the file, and custom
/// (code-bound) delegates are refused at save rather than silently serializing to nothing.
/// </summary>
public sealed class BehaviorTreeAssetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public BehaviorTreeAssetTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PathFor(string name) => Path.Combine(_directory, name);

    private static BehaviorTree SampleTree()
    {
        BehaviorTree tree = new("Patrol")
        {
            Description = "Walks between two points and idles.",
        };
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Vector("MoveDestination", new Vector3(1f, 0f, 2f)));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Float("PatrolSpeed", 1.5f));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Bool("Ready"));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Object("Target"));

        MoveToTask move = new("MoveDestination") { AcceptRadius = 0.75f, SpeedKey = "PatrolSpeed" };
        move.WithDecorator(new BlackboardBoolDecorator("Ready", expected: true) { AbortRunning = true });
        BTSelector selector = new(move, BT.Wait(0.25f));
        selector.WithService(new MoveTargetService("Target", "MoveDestination"));
        tree.Root = selector;
        return tree;
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSchemaGraphAndSettings()
    {
        string path = PathFor("patrol.behavior");
        BehaviorTreeAsset.Save(SampleTree(), path);

        File.Exists(path + AssetMeta.Suffix).Should().BeTrue("every asset carries its .meta guid sidecar");

        string text = File.ReadAllText(path);
        text.Should().Contain("Type: Selector");
        text.Should().Contain("Type: MoveTo");
        text.Should().Contain("Type: Wait");
        text.Should().Contain("MoveDestination");
        text.Should().Contain("AbortRunning: true");

        BehaviorTree loaded = BehaviorTreeAsset.Load(path);
        loaded.Name.Should().Be("Patrol");
        loaded.Description.Should().Be("Walks between two points and idles.");
        loaded.BlackboardSchema.Should().HaveCount(4);
        loaded.BlackboardSchema[0].Kind.Should().Be(BlackboardValueType.Vector);
        loaded.BlackboardSchema[0].VectorValue.Should().Be(new Vector3(1f, 0f, 2f));
        loaded.BlackboardSchema[1].FloatValue.Should().Be(1.5f);

        loaded.Root.Should().BeOfType<BTSelector>();
        BTSelector selector = (BTSelector)loaded.Root;
        selector.Children.Should().HaveCount(2);
        selector.Children[0].Should().BeOfType<MoveToTask>();
        MoveToTask move = (MoveToTask)selector.Children[0];
        move.VectorKey.Should().Be("MoveDestination");
        move.AcceptRadius.Should().Be(0.75f);
        move.SpeedKey.Should().Be("PatrolSpeed");
        move.Decorators.Should().HaveCount(1);
        move.Decorators[0].Should().BeOfType<BlackboardBoolDecorator>();
        ((BlackboardBoolDecorator)move.Decorators[0]).Expected.Should().BeTrue();
        move.Decorators[0].AbortRunning.Should().BeTrue();
        selector.Children[1].Should().BeOfType<WaitTask>();
        selector.Services.Should().HaveCount(1);
        selector.Services[0].Should().BeOfType<MoveTargetService>();

        // The loaded tree runs: with Ready false, MoveTo is gated and the Wait fallback succeeds.
        BehaviorTreeInstance instance = loaded.CreateInstance();
        instance.Tick(new BTContext(instance.Blackboard), 0.016f).Should().Be(BTStatus.Running);
        instance.Tick(new BTContext(instance.Blackboard), 0.016f).Should().Be(BTStatus.Running);
        instance.Tick(new BTContext(instance.Blackboard), 0.016f).Should().Be(BTStatus.Running);
        instance.Tick(new BTContext(instance.Blackboard), 0.016f).Should().Be(BTStatus.Running);
        instance.Tick(new BTContext(instance.Blackboard), 0.016f).Should().Be(BTStatus.Success);
    }

    [Fact]
    public void Save_CustomDelegateTree_ThrowsInsteadOfLosingTheDelegate()
    {
        BehaviorTree tree = new("CodeBound", BT.Custom("Mine", (_, _) => BTStatus.Success));
        string path = PathFor("code.behavior");

        Action save = () => BehaviorTreeAsset.Save(tree, path);
        save.Should().Throw<InvalidOperationException>()
            .WithMessage("*cannot be saved into a .behavior asset*");
    }

    [Fact]
    public void Load_UnknownNodeType_Throws()
    {
        string path = PathFor("unknown.behavior");
        File.WriteAllText(path,
            "Name: Bad\nRoot:\n  Type: Teleport\n");

        Action load = () => BehaviorTreeAsset.Load(path);
        load.Should().Throw<InvalidOperationException>()
            .WithMessage("*unknown node type*");
    }

    [Fact]
    public void Save_OverwritesAtomically_AndKeepsOneGuid()
    {
        string path = PathFor("patrol.behavior");
        BehaviorTreeAsset.Save(SampleTree(), path);
        string firstMeta = File.ReadAllText(path + AssetMeta.Suffix);

        BehaviorTree tree = SampleTree();
        tree.Name = "Renamed";
        BehaviorTreeAsset.Save(tree, path);

        File.ReadAllText(path + AssetMeta.Suffix).Should().Be(firstMeta);
        BehaviorTreeAsset.Load(path).Name.Should().Be("Renamed");
        Directory.GetFiles(_directory, "*.tmp").Should().BeEmpty();
    }
}
