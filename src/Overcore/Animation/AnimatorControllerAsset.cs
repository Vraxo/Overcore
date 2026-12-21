using Overcore.Serialization;
using Overcore.Utils;
using System.Numerics;
using System.Text;
using YamlDotNet.Serialization;

namespace Overcore.Animation;

/// <summary>
/// The <c>.controller</c> file: a state machine as YAML with a <c>.meta</c> guid beside it — the shape
/// <c>docs/animation.md</c> §6 contracts (<c>Parameters:</c>, <c>Layers:</c> → <c>States:</c> /
/// <c>Transitions:</c>). The graph round-trips exactly: transitions name their destinations, conditions and
/// blend trees quote parameter names next to their hashes — the file format never trusts a hash alone — and a
/// state's motion is an embedded clip document, because Overcore has no sub-assets to reference.
/// </summary>
public static class AnimatorControllerAsset
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .WithTypeConverter(new QuaternionYamlTypeConverter())
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .WithTypeConverter(new QuaternionYamlTypeConverter())
        .Build();

    /// <summary>Writes a controller to <paramref name="filePath"/>, plus its <c>.meta</c> sidecar.</summary>
    public static void Save(string filePath, AnimatorController controller)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(controller);

        File.WriteAllText(filePath, Serializer.Serialize(ControllerDocument.From(controller)), new UTF8Encoding(false));
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>Reads a controller from a <c>.controller</c> file, stamping the file's identity onto it.</summary>
    public static AnimatorController Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        ControllerDocument document = Deserializer.Deserialize<ControllerDocument>(File.ReadAllText(filePath));
        AnimatorController controller = document.Build();
        controller.AssetPath = filePath;

        if (AssetMeta.TryGet(filePath, out string guid))
        {
            controller.AssetGuid = guid;
        }

        return controller;
    }
}

internal sealed class ControllerDocument
{
    public string Name { get; set; } = string.Empty;

    public List<ParameterDocument> Parameters { get; set; } = [];

    public List<LayerDocument> Layers { get; set; } = [];

    public static ControllerDocument From(AnimatorController controller)
    {
        ControllerDocument document = new() { Name = controller.Name };

        foreach (AnimatorParameter parameter in controller.Parameters)
        {
            document.Parameters.Add(new ParameterDocument
            {
                Name = parameter.Name,
                Type = AssetEnums.Name(parameter.Type),
                FloatValue = parameter.FloatValue,
                IntValue = parameter.IntValue,
                BoolValue = parameter.BoolValue,
            });
        }

        foreach (AnimatorLayer layer in controller.Layers)
        {
            document.Layers.Add(LayerDocument.From(controller, layer));
        }

        return document;
    }

    public AnimatorController Build()
    {
        AnimatorController controller = new(Name);

        foreach (ParameterDocument parameter in Parameters)
        {
            AnimatorParameter added = controller.AddParameter(parameter.Name, AssetEnums.Read(parameter.Type, AnimatorParameterType.Float));
            added.FloatValue = parameter.FloatValue;
            added.IntValue = parameter.IntValue;
            added.BoolValue = parameter.BoolValue;
        }

        foreach (LayerDocument layer in Layers)
        {
            layer.Build(controller);
        }

        return controller;
    }
}

internal sealed class ParameterDocument
{
    public string Name { get; set; } = string.Empty;

    public string Type { get; set; } = "Float";

    public float FloatValue { get; set; }

    public int IntValue { get; set; }

    public bool BoolValue { get; set; }
}

internal sealed class LayerDocument
{
    public string Name { get; set; } = string.Empty;

    public float Weight { get; set; } = 1f;

    public string BlendMode { get; set; } = "Override";

    public MaskDocument? Mask { get; set; }

    public string? DefaultState { get; set; }

    public PoseDocument? AdditiveReferencePose { get; set; }

    public List<StateDocument> States { get; set; } = [];

    public List<TransitionDocument> Transitions { get; set; } = [];

    public List<TransitionDocument> AnyStateTransitions { get; set; } = [];

    public static LayerDocument From(AnimatorController controller, AnimatorLayer layer)
    {
        LayerDocument document = new()
        {
            Name = layer.Name,
            Weight = layer.Weight,
            BlendMode = AssetEnums.Name(layer.BlendMode),
            DefaultState = layer.DefaultState?.Name,
            Mask = layer.Mask is null ? null : MaskDocument.From(layer.Mask),
            AdditiveReferencePose = layer.AdditiveReferencePose is null ? null : PoseDocument.From(layer.AdditiveReferencePose),
        };

        foreach (AnimatorState state in layer.States.Values)
        {
            document.States.Add(StateDocument.From(controller, state));
        }

        // Flattened per state, in state order, so the file's list order is the per-state order on the way back.
        foreach (AnimatorState state in layer.States.Values)
        {
            foreach (AnimatorTransition transition in state.Transitions)
            {
                document.Transitions.Add(TransitionDocument.Capture(controller, state.Name, transition));
            }
        }

        foreach (AnimatorTransition transition in layer.AnyStateTransitions)
        {
            document.AnyStateTransitions.Add(TransitionDocument.Capture(controller, string.Empty, transition));
        }

        return document;
    }

    public void Build(AnimatorController controller)
    {
        AnimatorLayer layer = controller.AddLayer(Name);
        layer.Weight = Weight;
        layer.BlendMode = AssetEnums.Read(BlendMode, AnimatorLayerBlendMode.Override);

        if (Mask is not null)
        {
            AvatarMask mask = new() { Name = Mask.Name };

            foreach (string bone in Mask.Bones)
            {
                if (Enum.TryParse(bone, ignoreCase: true, out HumanBodyBones parsed))
                {
                    mask.Include(parsed);
                }
            }

            layer.Mask = mask;
        }

        if (AdditiveReferencePose is not null)
        {
            layer.AdditiveReferencePose = AdditiveReferencePose.Build();
        }

        foreach (StateDocument state in States)
        {
            AnimatorState added = layer.AddState(state.Name, state.BuildMotion());
            added.Speed = state.Speed;
            added.CycleOffset = state.CycleOffset;
        }

        foreach (TransitionDocument transition in Transitions)
        {
            transition.Build(controller, layer);
        }

        foreach (TransitionDocument transition in AnyStateTransitions)
        {
            transition.BuildAnyState(controller, layer);
        }

        if (DefaultState is not null && layer.States.TryGetValue(DefaultState, out AnimatorState? defaultState))
        {
            layer.DefaultState = defaultState;
        }
    }
}

internal sealed class MaskDocument
{
    public string Name { get; set; } = "Mask";

    public List<string> Bones { get; set; } = [];

    public static MaskDocument From(AvatarMask mask)
    {
        MaskDocument document = new() { Name = mask.Name };

        foreach (HumanBodyBones bone in mask.Bones)
        {
            document.Bones.Add(AssetEnums.Name(bone));
        }

        return document;
    }
}

internal sealed class PoseDocument
{
    public List<PoseBoneDocument> Bones { get; set; } = [];

    public static PoseDocument From(AnimationPose pose)
    {
        PoseDocument document = new();

        foreach (string path in pose.BonePaths)
        {
            AnimationPose.BonePose bone = pose.Get(path);
            document.Bones.Add(new PoseBoneDocument
            {
                Path = path,
                Position = bone.Position,
                Rotation = bone.Rotation,
                Scale = bone.Scale,
            });
        }

        return document;
    }

    public AnimationPose Build()
    {
        AnimationPose pose = new();

        foreach (PoseBoneDocument bone in Bones)
        {
            pose.Set(bone.Path, bone.Position, bone.Rotation, bone.Scale);
        }

        return pose;
    }
}

internal sealed class PoseBoneDocument
{
    public string Path { get; set; } = string.Empty;

    public Vector3 Position { get; set; }

    public Quaternion Rotation { get; set; } = Quaternion.Identity;

    public Vector3 Scale { get; set; } = Vector3.One;
}

internal sealed class StateDocument
{
    public string Name { get; set; } = string.Empty;

    public float Speed { get; set; } = 1f;

    public float CycleOffset { get; set; }

    public MotionDocument? Motion { get; set; }

    public static StateDocument From(AnimatorController controller, AnimatorState state) => new()
    {
        Name = state.Name,
        Speed = state.Speed,
        CycleOffset = state.CycleOffset,
        Motion = MotionDocument.From(controller, state.Motion),
    };

    public AnimatorMotion? BuildMotion() => Motion?.Build();
}

internal sealed class MotionDocument
{
    public ClipDocument? Clip { get; set; }

    public BlendTreeDocument? BlendTree { get; set; }

    public BlendTree2DDocument? BlendTree2D { get; set; }

    public static MotionDocument? From(AnimatorController controller, AnimatorMotion? motion) => motion switch
    {
        ClipMotion clip => new MotionDocument { Clip = ClipDocument.From(clip.Clip) },
        BlendTree1D tree => new MotionDocument { BlendTree = BlendTreeDocument.From(controller, tree) },
        BlendTree2D tree => new MotionDocument { BlendTree2D = BlendTree2DDocument.From(controller, tree) },
        _ => null,
    };

    public AnimatorMotion? Build()
    {
        if (Clip is not null)
        {
            return new ClipMotion(Clip.Build());
        }

        if (BlendTree2D is not null)
        {
            return BlendTree2D.Build();
        }

        return BlendTree?.Build();
    }
}

internal sealed class BlendTreeDocument
{
    public string? Parameter { get; set; }

    public int? ParameterHash { get; set; }

    public List<BlendEntryDocument> Entries { get; set; } = [];

    public static BlendTreeDocument From(AnimatorController controller, BlendTree1D tree)
    {
        AnimatorParameter? parameter = controller.FindParameter(tree.ParameterHash);

        BlendTreeDocument document = new()
        {
            Parameter = parameter?.Name,
            ParameterHash = parameter is null ? tree.ParameterHash : null,
        };

        foreach (BlendTreeEntry entry in tree.Entries)
        {
            document.Entries.Add(new BlendEntryDocument
            {
                Threshold = entry.Threshold,
                Clip = ClipDocument.From(entry.Clip),
            });
        }

        return document;
    }

    public BlendTree1D Build()
    {
        BlendTree1D tree = new(ParameterHash ?? AnimatorController.StringToHash(Parameter ?? string.Empty));

        foreach (BlendEntryDocument entry in Entries)
        {
            tree.Add(entry.Clip?.Build() ?? new AnimationClip(string.Empty), entry.Threshold);
        }

        return tree;
    }
}

internal sealed class BlendEntryDocument
{
    public float Threshold { get; set; }

    public ClipDocument? Clip { get; set; }
}

/// <summary>
/// A 2D blend tree's file shape: both parameter names (next to their hashes, as the 1D tree stores
/// its one), the blend mode by name, and the entries at their positions — a Direct entry instead
/// quotes the parameter that drives it and leaves the position at zero.
/// </summary>
internal sealed class BlendTree2DDocument
{
    public string? ParameterX { get; set; }

    public int? ParameterXHash { get; set; }

    public string? ParameterY { get; set; }

    public int? ParameterYHash { get; set; }

    /// <summary>The blend mode's name, e.g. <c>FreeformDirectional2D</c>; unknown names build as freeform directional.</summary>
    public string? Type { get; set; }

    public List<BlendTree2DEntryDocument> Entries { get; set; } = [];

    public static BlendTree2DDocument From(AnimatorController controller, BlendTree2D tree)
    {
        AnimatorParameter? parameterX = controller.FindParameter(tree.ParameterXHash);
        AnimatorParameter? parameterY = controller.FindParameter(tree.ParameterYHash);

        BlendTree2DDocument document = new()
        {
            ParameterX = parameterX?.Name,
            ParameterXHash = parameterX is null ? tree.ParameterXHash : null,
            ParameterY = parameterY?.Name,
            ParameterYHash = parameterY is null ? tree.ParameterYHash : null,
            Type = tree.Type.ToString(),
        };

        foreach (BlendTree2DEntry entry in tree.Entries)
        {
            BlendTree2DEntryDocument entryDocument = new()
            {
                X = entry.X,
                Y = entry.Y,
                Clip = ClipDocument.From(entry.Clip),
            };

            if (entry.DirectParameterHash != 0)
            {
                AnimatorParameter? direct = controller.FindParameter(entry.DirectParameterHash);
                entryDocument.DirectParameter = direct?.Name;
                entryDocument.DirectParameterHash = direct is null ? entry.DirectParameterHash : null;
            }

            document.Entries.Add(entryDocument);
        }

        return document;
    }

    public BlendTree2D Build()
    {
        BlendTree2DType type = Enum.TryParse<BlendTree2DType>(Type, ignoreCase: false, out BlendTree2DType parsed)
            ? parsed
            : BlendTree2DType.FreeformDirectional2D;
        BlendTree2D tree = new(
            ParameterXHash ?? AnimatorController.StringToHash(ParameterX ?? string.Empty),
            ParameterYHash ?? AnimatorController.StringToHash(ParameterY ?? string.Empty),
            type);

        foreach (BlendTree2DEntryDocument entry in Entries)
        {
            AnimationClip clip = entry.Clip?.Build() ?? new AnimationClip(string.Empty);
            int? directHash = entry.DirectParameterHash
                ?? (entry.DirectParameter is not null
                    ? AnimatorController.StringToHash(entry.DirectParameter)
                    : null);
            if (directHash is { } hash && hash != 0)
            {
                tree.AddDirect(clip, hash);
            }
            else
            {
                tree.Add(clip, entry.X, entry.Y);
            }
        }

        return tree;
    }
}

internal sealed class BlendTree2DEntryDocument
{
    public float X { get; set; }

    public float Y { get; set; }

    public string? DirectParameter { get; set; }

    public int? DirectParameterHash { get; set; }

    public ClipDocument? Clip { get; set; }
}

internal sealed class TransitionDocument
{
    public string? From { get; set; }

    public string To { get; set; } = string.Empty;

    public float Duration { get; set; }

    public float ExitTime { get; set; } = 1f;

    public bool HasExitTime { get; set; }

    public float TransitionOffset { get; set; }

    public List<ConditionDocument> Conditions { get; set; } = [];

    public static TransitionDocument Capture(AnimatorController controller, string fromState, AnimatorTransition transition)
    {
        TransitionDocument document = new()
        {
            From = fromState.Length == 0 ? null : fromState,
            To = transition.Destination.Name,
            Duration = transition.Duration,
            ExitTime = transition.ExitTime,
            HasExitTime = transition.HasExitTime,
            TransitionOffset = transition.TransitionOffset,
        };

        foreach (AnimatorCondition condition in transition.Conditions)
        {
            document.Conditions.Add(ConditionDocument.From(controller, condition));
        }

        return document;
    }

    public void Build(AnimatorController controller, AnimatorLayer layer)
    {
        if (From is null
            || !layer.States.TryGetValue(From, out AnimatorState? source)
            || !layer.States.TryGetValue(To, out AnimatorState? destination))
        {
            return;
        }

        Apply(source.TransitionTo(destination));
    }

    public void BuildAnyState(AnimatorController controller, AnimatorLayer layer)
    {
        if (!layer.States.TryGetValue(To, out AnimatorState? destination))
        {
            return;
        }

        Apply(layer.AnyState(destination));
    }

    private void Apply(AnimatorTransition transition)
    {
        transition.Duration = Duration;
        transition.ExitTime = ExitTime;
        transition.HasExitTime = HasExitTime;
        transition.TransitionOffset = TransitionOffset;

        foreach (ConditionDocument condition in Conditions)
        {
            transition.Conditions.Add(condition.Build());
        }
    }
}

internal sealed class ConditionDocument
{
    public string? Parameter { get; set; }

    public int? ParameterHash { get; set; }

    public string Mode { get; set; } = "If";

    public float Threshold { get; set; }

    public static ConditionDocument From(AnimatorController controller, AnimatorCondition condition)
    {
        AnimatorParameter? parameter = controller.FindParameter(condition.ParameterHash);

        return new ConditionDocument
        {
            Parameter = parameter?.Name,
            ParameterHash = parameter is null ? condition.ParameterHash : null,
            Mode = AssetEnums.Name(condition.Mode),
            Threshold = condition.Threshold,
        };
    }

    public AnimatorCondition Build() => new(
        ParameterHash ?? AnimatorController.StringToHash(Parameter ?? string.Empty),
        AssetEnums.Read(Mode, AnimatorConditionMode.If),
        Threshold);
}
