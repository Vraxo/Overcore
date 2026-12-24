using System.Numerics;
using System.Text;
using Overcore.Serialization;
using Overcore.Utils;
using YamlDotNet.Serialization;

namespace Overcore.Rendering.Lighting;

/// <summary>
/// The <c>.lightprobes</c> file: a baked probe cloud as YAML, with a <c>.meta</c> guid beside it — the same
/// sidecar convention every asset in this engine follows.
/// </summary>
/// <remarks>
/// <para>
/// The tetrahedralisation is not stored. It is derived from the positions when the file is loaded, which keeps
/// the asset honest — a hand-edited position cannot leave the mesh describing a cell that no longer exists —
/// and keeps the file readable, since nine coefficients per probe are already the bulk of it. Loading is
/// therefore a bake-free but not a cost-free operation: tetrahedralising a few hundred probes is instant, and
/// the volume is built once and cached by the group that owns the file.
/// </para>
/// <para>
/// The editor's bake command writes these; a runtime or an editor session loads them. A project without them
/// simply has no probe lighting, which is exactly what a scene without probes should look like.
/// </para>
/// </remarks>
public static class LightProbeAsset
{
    /// <summary>The file extension a baked probe cloud is saved with.</summary>
    public const string Extension = ".lightprobes";

    /// <summary>The format's version, written into every file so a future reader can refuse an older shape.</summary>
    public const int CurrentVersion = 1;

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithTypeConverter(new Vector3YamlTypeConverter())
        .Build();

    /// <summary>
    /// Writes one volume's probes to <paramref name="filePath"/>, through a temporary file and a move so a crash
    /// mid-save cannot tear the asset, plus its <c>.meta</c> sidecar.
    /// </summary>
    public static void Save(string filePath, LightProbeVolume volume)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(volume);

        Save(filePath, volume.Positions, volume.Coefficients);
    }

    /// <summary>Writes probe positions and their fields, which must be the same length.</summary>
    public static void Save(string filePath, IReadOnlyList<Vector3> positions, IReadOnlyList<SphericalHarmonicsL2> fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(fields);

        if (positions.Count != fields.Count)
        {
            throw new ArgumentException("A probe asset needs one field per position.", nameof(fields));
        }

        LightProbeFileDocument document = new() { Version = CurrentVersion };
        for (int i = 0; i < positions.Count; i++)
        {
            List<Vector3> coefficients = new(SphericalHarmonicsL2.CoefficientCount);
            for (int coefficient = 0; coefficient < SphericalHarmonicsL2.CoefficientCount; coefficient++)
            {
                coefficients.Add(fields[i][coefficient]);
            }

            document.Probes.Add(new LightProbeFileEntry { Position = positions[i], Coefficients = coefficients });
        }

        string temporary = filePath + ".tmp";
        File.WriteAllText(temporary, Serializer.Serialize(document), new UTF8Encoding(false));
        File.Move(temporary, filePath, overwrite: true);
        AssetMeta.GetOrCreate(filePath);
    }

    /// <summary>
    /// Reads a baked cloud and builds its volume. Throws on a file that is not a probe asset, names a newer
    /// version, or holds a probe without exactly nine finite coefficients — a half-read cloud would light a
    /// scene with garbage, and silence is worse than a failed bake.
    /// </summary>
    public static LightProbeVolume LoadVolume(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        LightProbeFileDocument document = Deserializer.Deserialize<LightProbeFileDocument>(File.ReadAllText(filePath))
            ?? throw new InvalidDataException($"'{filePath}' is not a light probe asset.");

        if (document.Version is < 1 or > CurrentVersion)
        {
            throw new InvalidDataException($"'{filePath}' is a version {document.Version} probe asset; this build reads version {CurrentVersion}.");
        }

        Vector3[] positions = new Vector3[document.Probes.Count];
        SphericalHarmonicsL2[] fields = new SphericalHarmonicsL2[document.Probes.Count];
        for (int i = 0; i < document.Probes.Count; i++)
        {
            LightProbeFileEntry entry = document.Probes[i];
            if (entry.Coefficients.Count != SphericalHarmonicsL2.CoefficientCount)
            {
                throw new InvalidDataException($"Probe {i} of '{filePath}' has {entry.Coefficients.Count} coefficients; an order-2 field has {SphericalHarmonicsL2.CoefficientCount}.");
            }

            SphericalHarmonicsL2 field = default;
            for (int coefficient = 0; coefficient < SphericalHarmonicsL2.CoefficientCount; coefficient++)
            {
                field[coefficient] = entry.Coefficients[coefficient];
            }

            if (!field.IsFinite)
            {
                throw new InvalidDataException($"Probe {i} of '{filePath}' holds a non-finite coefficient.");
            }

            positions[i] = entry.Position;
            fields[i] = field;
        }

        return LightProbeVolume.Build(positions, fields);
    }

    /// <summary>Whether <paramref name="filePath"/> names a probe asset this build can read.</summary>
    public static bool Applies(string? filePath) =>
        !string.IsNullOrWhiteSpace(filePath) &&
        string.Equals(Path.GetExtension(filePath), Extension, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(filePath);
}

internal sealed class LightProbeFileDocument
{
    public int Version { get; set; } = LightProbeAsset.CurrentVersion;

    public List<LightProbeFileEntry> Probes { get; set; } = [];
}

internal sealed class LightProbeFileEntry
{
    public Vector3 Position { get; set; }

    public List<Vector3> Coefficients { get; set; } = [];
}
