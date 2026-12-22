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
        MoveToTask move = new(vectorKey: "MoveDestination", acceptRadius: 0.75f);
        move.WithDecorator(new BlackboardBoolDecorator("Ready", expected: true) { AbortRunning = true });
        BTSelector selector = new(move, BT.Wait(0.25f));
        selector.WithService(new MoveTargetService("Target", "MoveDestination"));

        BehaviorTree tree = new("Patrol", selector)
        {
            Description = "Walks between two points and idles.",
        };
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Vector("MoveDestination", new Vector3(1f, 0f, 2f)));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Float("PatrolSpeed", 1.5f));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Bool("Ready"));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Object("Target"));
        return tree;
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSchemaGraphAndSettings()
    {
        string path = PathFor("patrol.behavior");
        BehaviorTreeAsset.Save(path, SampleTree());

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
        loaded.BlackboardSchema[0].Type.Should().Be(BlackboardValueType.Vector3);
        loaded.BlackboardSchema[0].VectorDefault.Should().Be(new Vector3(1f, 0f, 2f));
        loaded.BlackboardSchema[1].FloatDefault.Should().Be(1.5f);

        loaded.Root.Should().BeOfType<BTSelector>();
        BTSelector selector = (BTSelector)loaded.Root;
        selector.Children.Should().HaveCount(2);
        selector.Children[0].Should().BeOfType<MoveToTask>();
        MoveToTask move = (MoveToTask)selector.Children[0];
        move.VectorKey.Should().Be("MoveDestination");
        move.AcceptRadius.Should().Be(0.75f);
        move.Decorators.Should().HaveCount(1);
        move.Decorators[0].Should().BeOfType<BlackboardBoolDecorator>();
        ((BlackboardBoolDecorator)move.Decorators[0]).Expected.Should().BeTrue();
        move.Decorators[0].AbortRunning.Should().BeTrue();
        selector.Children[1].Should().BeOfType<WaitTask>();
        selector.Services.Should().HaveCount(1);
        selector.Services[0].Should().BeOfType<MoveTargetService>();

        // The loaded tree runs: with Ready false, MoveTo is gated and the 0.25 s Wait fallback
        // holds the selector Running for 15 ticks of 0.016 s, then succeeds.
        BehaviorTreeInstance instance = loaded.CreateInstance();
        BTContext context = new(instance.Blackboard);
        for (int i = 0; i < 15; i++)
        {
            instance.Tick(context, 0.016f).Should().Be(BTStatus.Running);
        }

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Success);
    }

    [Fact]
    public void Save_CustomDelegateTree_ThrowsInsteadOfLosingTheDelegate()
    {
        BehaviorTree tree = new("CodeBound", BT.Custom("Mine", (_, _) => BTStatus.Success));
        string path = PathFor("code.behavior");

        Action save = () => BehaviorTreeAsset.Save(path, tree);
        save.Should().Throw<InvalidOperationException>()
            .WithMessage("*cannot be saved to a .behavior asset*");
    }

    [Fact]
    public void Load_UnknownNodeType_Throws()
    {
        string path = PathFor("unknown.behavior");
        File.WriteAllText(path,
            "Name: Bad\nRoot:\n  Type: Teleport\n");

        Action load = () => BehaviorTreeAsset.Load(path);
        load.Should().Throw<InvalidOperationException>()
            .WithMessage("*Unknown behavior node type*");
    }

    [Fact]
    public void Save_Overwrites_AndKeepsOneGuid()
    {
        string path = PathFor("patrol.behavior");
        BehaviorTreeAsset.Save(path, SampleTree());
        string firstMeta = File.ReadAllText(path + AssetMeta.Suffix);

        BehaviorTree tree = SampleTree();
        tree.Name = "Renamed";
        BehaviorTreeAsset.Save(path, tree);

        File.ReadAllText(path + AssetMeta.Suffix).Should().Be(firstMeta);
        BehaviorTreeAsset.Load(path).Name.Should().Be("Renamed");
        File.ReadAllText(path).Should().Contain("Name: Renamed");
    }

    [Fact]
    public void SerializeDeserialize_RoundTripsThroughTextAlone()
    {
        // The editor panels validate drafts in memory: text in, tree out, no file involved.
        string yaml = BehaviorTreeAsset.Serialize(SampleTree());
        BehaviorTree tree = BehaviorTreeAsset.Deserialize(yaml);

        tree.Name.Should().Be("Patrol");
        tree.Description.Should().Be("Walks between two points and idles.");
        tree.Root.Should().BeOfType<BTSelector>();

        Action parse = () => BehaviorTreeAsset.Deserialize("Name: Empty\n");
        parse.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Create_WritesALoadableTemplateWithMeta()
    {
        string path = PathFor("NewBehavior.behavior");
        BehaviorTree tree = BehaviorTreeAsset.Create(path);

        tree.Name.Should().Be("NewBehavior");
        File.Exists(path).Should().BeTrue();
        File.Exists(path + ".tmp").Should().BeFalse("the atomic save moves its tmp file into place");
        File.Exists(path + AssetMeta.Suffix).Should().BeTrue();

        BehaviorTree loaded = BehaviorTreeAsset.Load(path);
        loaded.Root.Should().BeOfType<BTSelector>();
        BTSelector selector = (BTSelector)loaded.Root;
        selector.Children.Should().HaveCount(2);
        selector.Children[0].Should().BeOfType<BTSequence>();
        selector.Children[1].Should().BeOfType<WaitTask>();
        loaded.BlackboardSchema.Select(entry => entry.Key)
            .Should().Equal("Target", "TargetKnown", "MoveDestination");
    }
}
