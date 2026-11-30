using Overcore.Components;

namespace OvercoreEditorSession;

/// <summary>
/// One data asset as the inspector shows it: its file, its type, its name, and its editable properties.
/// </summary>
/// <param name="AssetPath">The project-relative path of the <c>.asset</c> file.</param>
/// <param name="TypeName">The asset's type name, which an edit names to find it again.</param>
/// <param name="Name">The asset's display name.</param>
/// <param name="Properties">The properties the inspector draws, in declaration order.</param>
public sealed record ScriptableObjectSnapshot(
    string AssetPath,
    string TypeName,
    string Name,
    IReadOnlyList<PropertySnapshot> Properties);

/// <summary>Builds <see cref="ScriptableObjectSnapshot"/> instances from a live asset.</summary>
public static class ScriptableObjectSnapshotBuilder
{
    /// <summary>Copies an asset into an immutable snapshot. Call from the thread that owns it.</summary>
    /// <param name="asset">The live asset.</param>
    /// <param name="assetPath">The project-relative path, or the asset's own when omitted.</param>
    public static ScriptableObjectSnapshot Build(ScriptableObject asset, string? assetPath = null)
    {
        ArgumentNullException.ThrowIfNull(asset);

        string path = !string.IsNullOrWhiteSpace(assetPath)
            ? assetPath!
            : asset.AssetPath;

        return new ScriptableObjectSnapshot(
            path,
            asset.GetType().Name,
            asset.Name,
            ScriptableObjectProperties.Read(asset));
    }
}
