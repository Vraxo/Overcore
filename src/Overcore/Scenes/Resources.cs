using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Core;

/// <summary>
/// Loads data assets by path, Unity's <c>Resources</c>: the way a script reads an item, a config or
/// a level definition without holding a reference to it.
/// </summary>
/// <remarks>
/// Paths are project-relative and extension-optional: <c>"Items/IronSword"</c> and
/// <c>"Items/IronSword.asset"</c> name the same file. Assets are found on disk or in
/// <c>Assets.pak</c>, and the shared instance is cached, so two loads of the same path return the
/// same object.
/// </remarks>
public static class Resources
{
    /// <summary>Loads a data asset by path as <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The expected data type.</typeparam>
    /// <param name="path">Project-relative path, with or without the <c>.asset</c> extension.</param>
    /// <returns>The shared instance, or null when the file is missing or of another type.</returns>
    public static T? Load<T>(string path) where T : ScriptableObject
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string normalized = ScriptableObjectAsset.NormalizePath(path);
        if (!normalized.EndsWith(ScriptableObjectAsset.Extension, StringComparison.OrdinalIgnoreCase))
        {
            normalized += ScriptableObjectAsset.Extension;
        }

        ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(normalized);
        return asset.Load<T>();
    }

    /// <summary>Loads every data asset of <typeparamref name="T"/> under a folder.</summary>
    /// <typeparam name="T">The expected data type.</typeparam>
    /// <param name="folder">Project-relative folder, e.g. <c>"Items"</c>.</param>
    /// <returns>The shared instances found, in path order.</returns>
    public static T[] LoadAll<T>(string folder) where T : ScriptableObject
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        string normalizedFolder = ScriptableObjectAsset.NormalizePath(folder);
        string? root = ProjectFiles.ProjectRoot;

        List<T> results = [];

        if (!string.IsNullOrWhiteSpace(root))
        {
            string fullFolder = Path.GetFullPath(Path.Combine(root, normalizedFolder));
            if (Directory.Exists(fullFolder))
            {
                foreach (string file in Directory.EnumerateFiles(fullFolder, "*" + ScriptableObjectAsset.Extension, SearchOption.AllDirectories)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    string relative = ScriptableObjectAsset.NormalizePath(Path.GetRelativePath(root, file));
                    ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(relative, root);
                    if (asset.Load() is T typed)
                    {
                        results.Add(typed);
                    }
                }

                return [.. results];
            }
        }

        return [];
    }
}
