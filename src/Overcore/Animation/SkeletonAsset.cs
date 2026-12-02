using Overcore.Serialization;
using Overcore.Utils;
using System.Text;
using YamlDotNet.Serialization;

namespace Overcore.Animation;

/// <summary>
/// The <c>&lt;Model&gt;.skeletons.yaml</c> file: every skeleton a model import found, as node paths in weight
/// order and their bind-pose inverses — the shape <c>docs/animation.md</c> §6 contracts, with the same
/// <c>.meta</c> guid sidecar convention as every other asset.
/// </summary>
public static class SkeletonAsset
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithTypeConverter(new Matrix4x4YamlTypeConverter())
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithTypeConverter(new Matrix4x4YamlTypeConverter())
        .Build();

    /// <summary>Writes skeletons to <paramref name="filePath"/>, plus its <c>.meta</c> sidecar.</summary>
    public static void Save(string filePath, IReadOnlyList<SkeletonData> skeletons)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(skeletons);

        SkeletonFileDocument document = new() { Skeletons = [.. skeletons] };

        File.WriteAllText(filePath, Serializer.Serialize(document), new UTF8Encoding(false));
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>Reads skeletons from a <c>.skeletons.yaml</c> file.</summary>
    public static List<SkeletonData> Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        SkeletonFileDocument document = Deserializer.Deserialize<SkeletonFileDocument>(File.ReadAllText(filePath));
        return document?.Skeletons ?? [];
    }
}

internal sealed class SkeletonFileDocument
{
    public List<SkeletonData> Skeletons { get; set; } = [];
}
