using Overcore.Core;

namespace Overcore.Utils;

/// <summary>
/// The project's virtual file system: loose files on disk, a legacy single <c>Assets.pak</c>,
/// and any content-addressable bundles registered by <see cref="Addressables.AssetService"/>.
/// </summary>
/// <remarks>
/// Bundles registered at runtime take precedence over disk so a streamed bundle can supply an
/// asset even when a loose copy is also present (editor simulation versus packed build).
/// </remarks>
public static class ProjectFiles
{
    public static string? ProjectRoot { get; set; }
    private static readonly List<AssetBundle> _bundles = [];

    public static void Initialize(string rootPath)
    {
        ProjectRoot = rootPath;
        ClearBundles();

        string bundlePath = Path.Combine(rootPath, "Assets.pak");
        if (File.Exists(bundlePath))
        {
            RegisterBundle(AssetBundle.Load(bundlePath));
        }
    }

    /// <summary>Makes a bundle's entries visible to every existing loader (<c>SceneLoader</c>, <c>ResourceManager</c>, ...).</summary>
    public static void RegisterBundle(AssetBundle? bundle)
    {
        if (bundle is not null && !_bundles.Contains(bundle))
        {
            _bundles.Add(bundle);
        }
    }

    /// <summary>Stops serving a bundle's entries and releases the caller's ownership of it.</summary>
    public static void UnregisterBundle(AssetBundle? bundle)
    {
        _bundles.Remove(bundle);
    }

    /// <summary>Clears all registered bundles, leaving <see cref="ProjectRoot"/> alone.</summary>
    public static void ClearBundles()
    {
        _bundles.Clear();
    }

    public static Stream? Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string normalized = path.Replace('\\', '/');

        // 1. Registered bundles (streamed content-addressable bundles and the legacy Assets.pak).
        for (int index = _bundles.Count - 1; index >= 0; index--)
        {
            AssetBundle? bundle = _bundles[index];
            if (bundle is null)
            {
                continue;
            }

            if (bundle.HasFile(normalized))
            {
                return bundle.Open(normalized);
            }

            // Fuzzy match (extensions), for callers that pass an extensionless path.
            if (!Path.HasExtension(normalized) && bundle.FindPath(normalized) is { } found)
            {
                return bundle.Open(found);
            }
        }

        // 2. Disk
        string? realPath = Find(path);
        return realPath != null ? File.OpenRead(realPath) : null;
    }

    /// <summary>True when <paramref name="path"/> is available in a loaded bundle or on disk.</summary>
    public static bool HasFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string normalized = path.Replace('\\', '/');
        for (int index = _bundles.Count - 1; index >= 0; index--)
        {
            AssetBundle? bundle = _bundles[index];
            if (bundle is not null && (bundle.HasFile(normalized) || (!Path.HasExtension(normalized) && bundle.FindPath(normalized) is not null)))
            {
                return true;
            }
        }

        return Find(path) is not null;
    }

    public static string? Find(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        // If path is absolute and exists, return it.
        if (Path.IsPathRooted(path) && File.Exists(path))
        {
            return path;
        }

        string searchPath = path;
        string baseDir = AppContext.BaseDirectory;

        if (Path.IsPathRooted(path) && path.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
        {
            searchPath = path[baseDir.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        string root = !string.IsNullOrWhiteSpace(ProjectRoot) ? ProjectRoot : GetRuntimeContentRoot();
        string fullPath = Path.GetFullPath(Path.Combine(root, searchPath));

        if (File.Exists(fullPath))
        {
            return fullPath;
        }

        // Addresses often omit the conventional "Assets/" folder.
        if (!searchPath.Replace('\\', '/').StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
        {
            string assetsPath = Path.GetFullPath(Path.Combine(root, "Assets", searchPath));
            if (File.Exists(assetsPath))
            {
                return assetsPath;
            }
        }

        // Fuzzy search
        if (!Path.HasExtension(fullPath))
        {
            string? directory = Path.GetDirectoryName(fullPath);
            string fileName = Path.GetFileName(fullPath);

            if (directory is not null && Directory.Exists(directory))
            {
                string[] files = Directory.GetFiles(directory, $"{fileName}.*");
                if (files.Any())
                {
                    return files[0];
                }
            }
        }

        return null;
    }

    private static string GetRuntimeContentRoot()
    {
        string assetsPath = Path.Combine(AppContext.BaseDirectory, "Assets");
        return Directory.Exists(assetsPath) ? assetsPath : AppContext.BaseDirectory;
    }
}
