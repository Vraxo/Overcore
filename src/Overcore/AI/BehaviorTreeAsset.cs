using Overcore.Serialization;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Text;
using YamlDotNet.Serialization;

namespace Overcore.AI;

/// <summary>
/// The <c>.behavior</c> file: a behavior tree as YAML with a <c>.meta</c> guid beside it — the same
/// shape <c>AnimatorControllerAsset</c> gives <c>.controller</c> files, so trees stay diffable text
/// instead of Unreal's binary assets. The graph round-trips exactly: each node names its type, its
/// parameters (invariant-culture text), its decorators and services, and its children in order; the
/// blackboard schema rides at the top with its defaults.
/// </summary>
/// <remarks>
/// Serializable node types are the built-ins — <c>Sequence</c>, <c>Selector</c>, <c>Wait</c>,
/// <c>MoveTo</c>, <c>SetBool</c>, <c>SetFloat</c>, <c>SetInt</c>; decorators <c>BlackboardBool</c>,
/// <c>CompareFloat</c>, <c>InRange</c>, <c>Cooldown</c>; the <c>MoveTarget</c> service. Delegate
/// nodes (<see cref="CustomTask"/>/<see cref="CustomService"/>) and custom subclasses are
/// code-built only: saving a tree that contains one throws, and loading a file that names an
/// unknown type throws — an asset that silently loses a node would run a different tree than the
/// one its author saved.
/// </remarks>
public static class BehaviorTreeAsset
{
    public const string Extension = ".behavior";

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .Build();

    /// <summary>Writes a tree to <paramref name="filePath"/> (tmp file + move, so a crash mid-save cannot tear the asset), plus its <c>.meta</c> sidecar.</summary>
    public static void Save(string filePath, BehaviorTree tree)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(tree);

        string tmpPath = filePath + ".tmp";
        File.WriteAllText(tmpPath, Serialize(tree), new UTF8Encoding(false));
        File.Move(tmpPath, filePath, overwrite: true);
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>The YAML text for a tree — what <see cref="Save"/> writes, without touching disk. Editor panels validate drafts with it round-tripped.</summary>
    public static string Serialize(BehaviorTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return Serializer.Serialize(BehaviorTreeDocument.From(tree));
    }

    /// <summary>Parses a tree from YAML text (<see cref="Serialize"/>'s counterpart; <see cref="Load"/> is the file form).</summary>
    public static BehaviorTree Deserialize(string yaml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(yaml);
        BehaviorTreeDocument? document = Deserializer.Deserialize<BehaviorTreeDocument>(yaml);
        if (document is null || document.Root is null)
        {
            throw new InvalidOperationException("Not a behavior tree asset (no root node).");
        }

        return document.Build();
    }

    /// <summary>Reads a tree from a <c>.behavior</c> file, stamping the file's identity onto it.</summary>
    public static BehaviorTree Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        BehaviorTreeDocument? document = Deserializer.Deserialize<BehaviorTreeDocument>(File.ReadAllText(filePath));
        if (document is null || document.Root is null)
        {
            throw new InvalidOperationException($"'{filePath}' is not a behavior tree asset (no root node).");
        }

        BehaviorTree tree = document.Build();
        tree.AssetPath = filePath;
        if (AssetMeta.TryGet(filePath, out string guid))
        {
            tree.AssetGuid = guid;
        }

        return tree;
    }

    /// <summary>
    /// The starter tree editors create: chase the perception <c>Target</c> while it is known
    /// (abort-running decorator, service-tracked destination, MoveTo), otherwise idle on a Wait —
    /// the patrol shape from <c>docs/ai.md</c> §6.
    /// </summary>
    public static BehaviorTree CreateTemplate(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        MoveToTask moveTo = new(vectorKey: "MoveDestination", acceptRadius: 0.5f);
        BTSequence chase = new(moveTo);
        chase.WithService(new MoveTargetService("Target", "MoveDestination"));
        chase.WithDecorator(new BlackboardBoolDecorator("TargetKnown", expected: true) { AbortRunning = true });

        BehaviorTree tree = new(name, new BTSelector(chase, BT.Wait(0.5f)))
        {
            Description = "Chases the perceived Target; idles when nothing is known.",
        };
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Object("Target"));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Bool("TargetKnown"));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Vector("MoveDestination"));
        return tree;
    }

    /// <summary>Writes a fresh template tree to <paramref name="filePath"/> (name defaults to the file name) and returns it.</summary>
    public static BehaviorTree Create(string filePath, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        BehaviorTree tree = CreateTemplate(name ?? Path.GetFileNameWithoutExtension(filePath));
        Save(filePath, tree);
        return tree;
    }
}

/// <summary>Invariant-culture text for node parameters, so a file written on one machine reads on any.</summary>
internal static class BTParamText
{
    public static Dictionary<string, string> Params(params (string Key, string Value)[] entries)
    {
        Dictionary<string, string> parameters = new(StringComparer.Ordinal);
        foreach ((string key, string value) in entries)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parameters[key] = value;
            }
        }

        return parameters;
    }

    public static string Float(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "true" : "false";

    public static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static float ReadFloat(IReadOnlyDictionary<string, string> parameters, string key, float fallback = 0f) =>
        parameters.TryGetValue(key, out string? text) && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value
            : fallback;

    public static int ReadInt(IReadOnlyDictionary<string, string> parameters, string key, int fallback = 0) =>
        parameters.TryGetValue(key, out string? text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;

    public static bool ReadBool(IReadOnlyDictionary<string, string> parameters, string key, bool fallback = false) =>
        parameters.TryGetValue(key, out string? text) && bool.TryParse(text, out bool value)
            ? value
            : fallback;

    public static string ReadString(IReadOnlyDictionary<string, string> parameters, string key, string fallback = "") =>
        parameters.TryGetValue(key, out string? text) ? text : fallback;
}

internal sealed class BehaviorTreeDocument
{
    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public List<BlackboardEntryDocument> Blackboard { get; set; } = [];

    public NodeDocument? Root { get; set; }

    public static BehaviorTreeDocument From(BehaviorTree tree)
    {
        BehaviorTreeDocument document = new() { Name = tree.Name, Description = tree.Description, Root = NodeDocument.From(tree.Root) };
        foreach (BlackboardEntryDefinition entry in tree.BlackboardSchema)
        {
            document.Blackboard.Add(BlackboardEntryDocument.From(entry));
        }

        return document;
    }

    public BehaviorTree Build()
    {
        BehaviorTree tree = new(Name, Root!.Build()) { Description = Description };
        foreach (BlackboardEntryDocument entry in Blackboard)
        {
            tree.BlackboardSchema.Add(entry.Build());
        }

        return tree;
    }
}

internal sealed class BlackboardEntryDocument
{
    public string Key { get; set; } = string.Empty;

    public string Type { get; set; } = nameof(BlackboardValueType.Float);

    public float FloatValue { get; set; }

    public int IntValue { get; set; }

    public bool BoolValue { get; set; }

    public string StringValue { get; set; } = string.Empty;

    public Vector3 VectorValue { get; set; } = Vector3.Zero;

    public static BlackboardEntryDocument From(BlackboardEntryDefinition entry) => new()
    {
        Key = entry.Key,
        Type = entry.Type.ToString(),
        FloatValue = entry.FloatDefault,
        IntValue = entry.IntDefault,
        BoolValue = entry.BoolDefault,
        StringValue = entry.StringDefault,
        VectorValue = entry.VectorDefault,
    };

    public BlackboardEntryDefinition Build()
    {
        BlackboardValueType type = Enum.Parse<BlackboardValueType>(Type, ignoreCase: true);
        return new BlackboardEntryDefinition(Key, type)
        {
            FloatDefault = FloatValue,
            IntDefault = IntValue,
            BoolDefault = BoolValue,
            StringDefault = StringValue,
            VectorDefault = VectorValue,
        };
    }
}

internal sealed class NodeDocument
{
    public string Type { get; set; } = string.Empty;

    public string? Name { get; set; }

    public Dictionary<string, string> Params { get; set; } = new(StringComparer.Ordinal);

    public List<DecoratorDocument> Decorators { get; set; } = [];

    public List<ServiceDocument> Services { get; set; } = [];

    public List<NodeDocument> Children { get; set; } = [];

    public static NodeDocument From(BTNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        NodeDocument document = new() { Name = node.Name };

        switch (node)
        {
            case BTSequence sequence:
                document.Type = "Sequence";
                AddChildren(document, sequence);
                break;
            case BTSelector selector:
                document.Type = "Selector";
                AddChildren(document, selector);
                break;
            case WaitTask wait:
                document.Type = "Wait";
                document.Params = BTParamText.Params(("Duration", BTParamText.Float(wait.Duration)));
                break;
            case MoveToTask moveTo:
                document.Type = "MoveTo";
                document.Params = BTParamText.Params(
                    ("VectorKey", moveTo.VectorKey ?? string.Empty),
                    ("ObjectKey", moveTo.ObjectKey ?? string.Empty),
                    ("AcceptRadius", BTParamText.Float(moveTo.AcceptRadius)));
                break;
            case SetBoolTask setBool:
                document.Type = "SetBool";
                document.Params = BTParamText.Params(
                    ("Key", setBool.Key),
                    ("Value", BTParamText.Bool(setBool.Value)));
                break;
            case SetFloatTask setFloat:
                document.Type = "SetFloat";
                document.Params = BTParamText.Params(
                    ("Key", setFloat.Key),
                    ("Value", BTParamText.Float(setFloat.Value)));
                break;
            case SetIntTask setInt:
                document.Type = "SetInt";
                document.Params = BTParamText.Params(
                    ("Key", setInt.Key),
                    ("Value", BTParamText.Int(setInt.Value)));
                break;
            case CustomTask:
                throw new InvalidOperationException(
                    "CustomTask nodes are code-built only and cannot be saved to a .behavior asset. " +
                    "Use a built-in task, or build the tree in C# and skip the file.");
            default:
                throw new InvalidOperationException(
                    $"Node type '{node.GetType().Name}' has no .behavior representation. " +
                    "Only the built-in node types serialize.");
        }

        foreach (BTDecorator decorator in node.Decorators)
        {
            document.Decorators.Add(DecoratorDocument.From(decorator));
        }

        if (node is BTComposite composite)
        {
            foreach (BTService service in composite.Services)
            {
                document.Services.Add(ServiceDocument.From(service));
            }
        }

        return document;
    }

    private static void AddChildren(NodeDocument document, BTComposite composite)
    {
        foreach (BTNode child in composite.Children)
        {
            document.Children.Add(From(child));
        }
    }

    public BTNode Build()
    {
        BTNode node = Type switch
        {
            "Sequence" => new BTSequence(),
            "Selector" => new BTSelector(),
            "Wait" => new WaitTask(BTParamText.ReadFloat(Params, "Duration")),
            "MoveTo" => new MoveToTask(
                vectorKey: NullIfEmpty(BTParamText.ReadString(Params, "VectorKey")),
                objectKey: NullIfEmpty(BTParamText.ReadString(Params, "ObjectKey")),
                acceptRadius: BTParamText.ReadFloat(Params, "AcceptRadius", 0.5f)),
            "SetBool" => new SetBoolTask(
                BTParamText.ReadString(Params, "Key"),
                BTParamText.ReadBool(Params, "Value")),
            "SetFloat" => new SetFloatTask(
                BTParamText.ReadString(Params, "Key"),
                BTParamText.ReadFloat(Params, "Value")),
            "SetInt" => new SetIntTask(
                BTParamText.ReadString(Params, "Key"),
                BTParamText.ReadInt(Params, "Value")),
            _ => throw new InvalidOperationException(
                $"Unknown behavior node type '{Type}'. Supported: Sequence, Selector, Wait, MoveTo, SetBool, SetFloat, SetInt."),
        };
        node.Name = Name;

        foreach (DecoratorDocument decorator in Decorators)
        {
            node.Decorators.Add(decorator.Build());
        }

        if (node is BTComposite composite)
        {
            foreach (NodeDocument child in Children)
            {
                composite.Children.Add(child.Build());
            }

            foreach (ServiceDocument service in Services)
            {
                composite.Services.Add(service.Build());
            }
        }

        return node;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

internal sealed class DecoratorDocument
{
    public string Type { get; set; } = string.Empty;

    public bool Invert { get; set; }

    public bool AbortRunning { get; set; }

    public Dictionary<string, string> Params { get; set; } = new(StringComparer.Ordinal);

    public static DecoratorDocument From(BTDecorator decorator)
    {
        DecoratorDocument document = new()
        {
            Invert = decorator.Invert,
            AbortRunning = decorator.AbortRunning,
        };

        switch (decorator)
        {
            case BlackboardBoolDecorator blackboardBool:
                document.Type = "BlackboardBool";
                document.Params = BTParamText.Params(
                    ("Key", blackboardBool.Key),
                    ("Expected", BTParamText.Bool(blackboardBool.Expected)));
                break;
            case BlackboardCompareDecorator compare:
                document.Type = "CompareFloat";
                document.Params = BTParamText.Params(
                    ("Key", compare.Key),
                    ("Op", compare.Op.ToString()),
                    ("Value", BTParamText.Float(compare.Value)));
                break;
            case InRangeDecorator inRange:
                document.Type = "InRange";
                document.Params = BTParamText.Params(
                    ("ObjectKey", inRange.ObjectKey),
                    ("MaxDistance", BTParamText.Float(inRange.MaxDistance)),
                    ("MinDistance", BTParamText.Float(inRange.MinDistance)));
                break;
            case CooldownDecorator cooldown:
                document.Type = "Cooldown";
                document.Params = BTParamText.Params(("Duration", BTParamText.Float(cooldown.Duration)));
                break;
            default:
                throw new InvalidOperationException(
                    $"Decorator type '{decorator.GetType().Name}' has no .behavior representation.");
        }

        return document;
    }

    public BTDecorator Build()
    {
        BTDecorator decorator = Type switch
        {
            "BlackboardBool" => new BlackboardBoolDecorator(
                BTParamText.ReadString(Params, "Key"),
                BTParamText.ReadBool(Params, "Expected", true)),
            "CompareFloat" => new BlackboardCompareDecorator(
                BTParamText.ReadString(Params, "Key"),
                Enum.Parse<BTCompareOp>(BTParamText.ReadString(Params, "Op", nameof(BTCompareOp.Equal)), ignoreCase: true),
                BTParamText.ReadFloat(Params, "Value")),
            "InRange" => new InRangeDecorator(
                BTParamText.ReadString(Params, "ObjectKey"),
                BTParamText.ReadFloat(Params, "MaxDistance"),
                BTParamText.ReadFloat(Params, "MinDistance")),
            "Cooldown" => new CooldownDecorator(BTParamText.ReadFloat(Params, "Duration")),
            _ => throw new InvalidOperationException(
                $"Unknown behavior decorator type '{Type}'. Supported: BlackboardBool, CompareFloat, InRange, Cooldown."),
        };
        decorator.Invert = Invert;
        decorator.AbortRunning = AbortRunning;
        return decorator;
    }
}

internal sealed class ServiceDocument
{
    public string Type { get; set; } = string.Empty;

    public Dictionary<string, string> Params { get; set; } = new(StringComparer.Ordinal);

    public static ServiceDocument From(BTService service)
    {
        return service switch
        {
            MoveTargetService moveTarget => new ServiceDocument
            {
                Type = "MoveTarget",
                Params = BTParamText.Params(
                    ("ObjectKey", moveTarget.ObjectKey),
                    ("VectorKey", moveTarget.VectorKey)),
            },
            CustomService => throw new InvalidOperationException(
                "CustomService nodes are code-built only and cannot be saved to a .behavior asset."),
            _ => throw new InvalidOperationException(
                $"Service type '{service.GetType().Name}' has no .behavior representation."),
        };
    }

    public BTService Build() => Type switch
    {
        "MoveTarget" => new MoveTargetService(
            BTParamText.ReadString(Params, "ObjectKey"),
            BTParamText.ReadString(Params, "VectorKey")),
        _ => throw new InvalidOperationException(
            $"Unknown behavior service type '{Type}'. Supported: MoveTarget."),
    };
}
