using System.Text;
using Overcore.Serialization;
using Overcore.Utils;
using YamlDotNet.Serialization;

namespace Overcore.Animation;

/// <summary>
/// Saves and loads a <see cref="HumanDescription"/> as an <c>.avatar</c> YAML asset — the human mapping and its
/// skeleton rows, in the shape <c>docs/avatar.md</c> §2 writes down. Saves also write the <c>.meta</c> sidecar
/// every asset gets, so an avatar is as portable as a texture.
/// </summary>
/// <remarks>
/// The YAML is the public format: hand-editable, diffable, and the only thing the importer needs to bring an
/// avatar into a scene.
/// </remarks>
public static class AvatarAsset
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .WithTypeConverter(new QuaternionYamlTypeConverter())
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .WithTypeConverter(new QuaternionYamlTypeConverter())
        .Build();

    /// <summary>Writes a human description to <paramref name="filePath"/>, plus its <c>.meta</c> sidecar.</summary>
    public static void Save(string filePath, HumanDescription description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(description);

        File.WriteAllText(filePath, Serializer.Serialize(description), new UTF8Encoding(false));
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>Reads a human description from an <c>.avatar</c> file.</summary>
    public static HumanDescription Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return Deserializer.Deserialize<HumanDescription>(File.ReadAllText(filePath));
    }
}
