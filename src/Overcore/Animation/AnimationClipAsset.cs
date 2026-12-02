using Overcore.Utils;
using System.Text;
using YamlDotNet.Serialization;

namespace Overcore.Animation;

/// <summary>
/// The <c>.anim</c> file: a clip's curves and events as YAML with a <c>.meta</c> guid beside it — the shape
/// <c>docs/animation.md</c> §6 contracts. Everything a clip carries round-trips exactly; what the file adds
/// beyond the model is nothing, and what it omits is a key's tangents unless they matter.
/// </summary>
/// <remarks>
/// The field names are the contract's own: <c>Path</c>/<c>Property</c>/<c>Axis</c>/<c>Keys</c> per curve,
/// <c>Property: localPosition</c> and <c>Axis: y</c> in camel case, <c>WrapMode: Loop</c> in the enum's own
/// spelling. Reading is liberal — any case parses — so a hand-written file is not held to the letter.
/// </remarks>
public static class AnimationClipAsset
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder().Build();

    /// <summary>Writes a clip to <paramref name="filePath"/>, plus its <c>.meta</c> sidecar.</summary>
    public static void Save(string filePath, AnimationClip clip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(clip);

        File.WriteAllText(filePath, Serializer.Serialize(ClipDocument.From(clip)), new UTF8Encoding(false));
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>Reads a clip from an <c>.anim</c> file, stamping the file's identity onto the clip.</summary>
    public static AnimationClip Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        ClipDocument document = Deserializer.Deserialize<ClipDocument>(File.ReadAllText(filePath));
        AnimationClip clip = document.Build();
        clip.AssetPath = filePath;

        if (AssetMeta.TryGet(filePath, out string guid))
        {
            clip.AssetGuid = guid;
        }

        return clip;
    }
}

/// <summary>Enum spellings in asset files: the name as written in code, or camel case where the contract says so.</summary>
internal static class AssetEnums
{
    public static string Name<T>(T value) where T : struct, Enum =>
        Enum.GetName(value) ?? value.ToString();

    public static string Camel<T>(T value) where T : struct, Enum
    {
        string name = Name(value);
        return name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static T Read<T>(string? text, T fallback) where T : struct, Enum =>
        Enum.TryParse(text, ignoreCase: true, out T parsed) ? parsed : fallback;
}

internal sealed class ClipDocument
{
    public string Name { get; set; } = string.Empty;

    public string? SourcePath { get; set; }

    public float Length { get; set; }

    public float FrameRate { get; set; } = 30f;

    public string WrapMode { get; set; } = "Loop";

    public string? Interpolation { get; set; }

    public List<CurveDocument> Curves { get; set; } = [];

    public List<EventDocument> Events { get; set; } = [];

    public static ClipDocument From(AnimationClip clip)
    {
        ClipDocument document = new()
        {
            Name = clip.Name,
            SourcePath = string.IsNullOrEmpty(clip.SourcePath) ? null : clip.SourcePath,
            Length = clip.Length,
            FrameRate = clip.FrameRate,
            WrapMode = AssetEnums.Name(clip.WrapMode),
            Interpolation = clip.Interpolation == AnimationInterpolation.Linear
                ? null
                : AssetEnums.Name(clip.Interpolation),
        };

        foreach (AnimationCurve curve in clip.Curves)
        {
            document.Curves.Add(CurveDocument.From(curve));
        }

        foreach (AnimationEvent animationEvent in clip.Events)
        {
            document.Events.Add(EventDocument.From(animationEvent));
        }

        return document;
    }

    public AnimationClip Build()
    {
        AnimationClip clip = new(Name)
        {
            SourcePath = SourcePath ?? string.Empty,
            Length = Length,
            FrameRate = FrameRate,
            WrapMode = AssetEnums.Read(WrapMode, AnimationWrapMode.Loop),
            Interpolation = AssetEnums.Read(Interpolation, AnimationInterpolation.Linear),
        };

        foreach (CurveDocument curve in Curves)
        {
            clip.AddCurve(curve.Build());
        }

        foreach (EventDocument animationEvent in Events)
        {
            clip.AddEvent(animationEvent.Build());
        }

        return clip;
    }
}

internal sealed class CurveDocument
{
    public string Path { get; set; } = string.Empty;

    public string Property { get; set; } = "localPosition";

    public string Axis { get; set; } = "x";

    /// <summary>The morph target's name for a blend-shape curve; absent for transform curves.</summary>
    public string? Target { get; set; }

    public string? Interpolation { get; set; }

    public List<KeyDocument> Keys { get; set; } = [];

    public static CurveDocument From(AnimationCurve curve)
    {
        CurveDocument document = new()
        {
            Path = curve.BonePath,
            Property = AssetEnums.Camel(curve.Property),
            Axis = AssetEnums.Camel(curve.Axis),
            Target = curve.Target.Length > 0 ? curve.Target : null,
            Interpolation = curve.Interpolation == AnimationInterpolation.Linear
                ? null
                : AssetEnums.Name(curve.Interpolation),
        };

        bool tangentsMatter = curve.Interpolation == AnimationInterpolation.Cubic;

        foreach (AnimationKey key in curve.Keys)
        {
            document.Keys.Add(new KeyDocument
            {
                Time = key.Time,
                Value = key.Value,
                InTangent = tangentsMatter || key.InTangent != 0f ? key.InTangent : null,
                OutTangent = tangentsMatter || key.OutTangent != 0f ? key.OutTangent : null,
            });
        }

        return document;
    }

    public AnimationCurve Build()
    {
        AnimationCurve curve = new(Path, AssetEnums.Read(Property, AnimationProperty.LocalPosition), AssetEnums.Read(Axis, AnimationAxis.X), Target ?? string.Empty)
        {
            Interpolation = AssetEnums.Read(Interpolation, AnimationInterpolation.Linear),
        };

        foreach (KeyDocument key in Keys)
        {
            curve.AddKey(new AnimationKey(key.Time, key.Value, key.InTangent ?? 0f, key.OutTangent ?? 0f));
        }

        return curve;
    }
}

internal sealed class KeyDocument
{
    public float Time { get; set; }

    public float Value { get; set; }

    public float? InTangent { get; set; }

    public float? OutTangent { get; set; }
}

internal sealed class EventDocument
{
    public string Function { get; set; } = string.Empty;

    public float Time { get; set; }

    public string? StringParameter { get; set; }

    public int? IntParameter { get; set; }

    public float? FloatParameter { get; set; }

    public static EventDocument From(AnimationEvent animationEvent) => new()
    {
        Function = animationEvent.Function,
        Time = animationEvent.Time,
        StringParameter = string.IsNullOrEmpty(animationEvent.StringParameter) ? null : animationEvent.StringParameter,
        IntParameter = animationEvent.IntParameter == 0 ? null : animationEvent.IntParameter,
        FloatParameter = animationEvent.FloatParameter == 0f ? null : animationEvent.FloatParameter,
    };

    public AnimationEvent Build() => new(Function, Time)
    {
        StringParameter = StringParameter ?? string.Empty,
        IntParameter = IntParameter ?? 0,
        FloatParameter = FloatParameter ?? 0f,
    };
}
