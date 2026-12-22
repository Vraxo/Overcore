using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Utils;
using System.Security.Cryptography;
using System.Text;

namespace Overcore.Addressables;

/// <summary>Inputs for a content-addressable bundle build.</summary>
public sealed class BundleBuildOptions
{
    /// <summary>Root of the project to build.</summary>
    public string ProjectRoot { get; set; } = string.Empty;

    /// <summary>Directory to write <c>.pak</c> bundles and <c>content_catalog.yaml</c> into.</summary>
    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>Optional authored config; loaded from <c>.addressables.yaml</c> when omitted.</summary>
    public AddressablesConfig? Config { get; set; }

    /// <summary>Soft size limit in MB for splitting a large group into numbered bundles; 0 disables splitting.</summary>
    public int MaxBundleSizeMb { get; set; } = 64;
}

/// <summary>The outcome of <see cref="AddressablesBuilder.Build"/>.</summary>
public sealed class BundleBuildResult
{
    public required AddressCatalog Catalog { get; init; }
    public List<string> Warnings { get; } = [];
    public int BundleCount => Catalog.Bundles.Count;
    public int AssetCount => Catalog.Bundles.Sum(b => b.Assets.Count);
}

/// <summary>
/// Turns a project folder into split, content-addressed <c>CHPK</c> version 2 bundles plus a
/// <c>content_catalog.yaml</c>. Given the same inputs the output names and hashes are identical,
/// so an incremental build can skip bundles that are already up to date.
/// </summary>
public static class AddressablesBuilder
{
    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase) { ".meta", ".pak" };
    private static readonly HashSet<string> IgnoredFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "project.yaml",
        AddressablesConfig.FileName,
        AddressCatalog.FileName
    };

    public static BundleBuildResult Build(BundleBuildOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string root = Path.GetFullPath(options.ProjectRoot);
        string output = Path.GetFullPath(options.OutputDirectory);

        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Project root not found: {root}");
        }

        Directory.CreateDirectory(output);

        AddressCatalog? previousCatalog = AddressCatalog.TryLoad(Path.Combine(output, AddressCatalog.FileName));
        var result = new BundleBuildResult { Catalog = new AddressCatalog() };
        AddressablesConfig config = options.Config ?? AddressablesConfig.TryLoad(root) ?? new AddressablesConfig();

        Dictionary<string, string> files = CollectFiles(root);
        AssetDependencyGraph graph = AssetDependencyGraph.Build(root);
        foreach (string warning in graph.Warnings)
        {
            result.Warnings.Add(warning);
        }

        Dictionary<string, AddressEntry> entriesByPath = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenAddresses = new(StringComparer.OrdinalIgnoreCase);

        foreach (AddressGroup group in config.Groups)
        {
            foreach (AddressEntry entry in group.Entries)
            {
                string path = AddressCatalog.NormalizePath(entry.Path);
                if (path.Length == 0)
                {
                    result.Warnings.Add($"Address '{entry.Address}' has no Path and was ignored.");
                    continue;
                }

                if (!files.ContainsKey(path))
                {
                    result.Warnings.Add($"Address '{entry.Address}' points at missing file '{path}'.");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(entry.Address)
                    && !seenAddresses.Add(AddressCatalog.Normalize(entry.Address)))
                {
                    result.Warnings.Add($"Duplicate address '{entry.Address}'.");
                }

                AddressEntry copy = new()
                {
                    Address = entry.Address,
                    Path = path,
                    Guid = entry.Guid,
                    Group = string.IsNullOrWhiteSpace(group.Name) ? entry.Group : group.Name,
                    Labels = [.. entry.Labels]
                };

                entriesByPath[path] = copy;
            }
        }

        // Every asset belongs to exactly one bundle; dependencies become bundle edges instead of
        // duplicated payloads.
        Dictionary<string, string> groupByPath = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, string fullPath) in files)
        {
            groupByPath[path] = ResolveGroup(path, entriesByPath, fullPath);
        }

        long splitLimitBytes = Math.Max(0, options.MaxBundleSizeMb) * 1024L * 1024L;
        Dictionary<string, List<string>> pathsByGroup = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in files.Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string group = groupByPath[path];
            if (!pathsByGroup.TryGetValue(group, out List<string>? list))
            {
                list = [];
                pathsByGroup[group] = list;
            }

            list.Add(path);
        }

        Dictionary<string, string> bundleByPath = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Dictionary<string, string>> bundleFiles = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> bundleContentHashes = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string group, List<string> groupPaths) in pathsByGroup.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            List<List<string>> splits = SplitGroup(groupPaths, files, splitLimitBytes);
            for (int index = 0; index < splits.Count; index++)
            {
                string suffix = splits.Count > 1 ? $"-{index + 1}" : string.Empty;
                string stem = Sanitize(group) + suffix;

                Dictionary<string, string> payload = [];
                StringBuilder material = new();
                foreach (string path in splits[index])
                {
                    string fullPath = files[path];
                    payload[path] = fullPath;
                    string guid = AssetMeta.TryGet(fullPath, out string sidecarGuid)
                        ? sidecarGuid
                        : AssetMeta.StableFromPath(fullPath);
                    material.Append(path).Append(':').Append(guid).Append(':')
                        .Append(new FileInfo(fullPath).Length).Append('\n');

                    bundleByPath[path] = stem;
                }

                string contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material.ToString())))[..12].ToLowerInvariant();
                string bundleName = $"{stem}-{contentHash}.pak";

                if (bundleFiles.ContainsKey(bundleName))
                {
                    // Extremely unlikely hash collision: disambiguate deterministically.
                    bundleName = $"{stem}-{contentHash}-{bundleFiles.Count}.pak";
                }

                bundleFiles[bundleName] = payload;
                bundleContentHashes[bundleName] = contentHash;
            }
        }

        // Bundle edges: for each dependency edge between assets in different bundles, record the edge.
        Dictionary<string, SortedSet<string>> bundleDeps = new(StringComparer.OrdinalIgnoreCase);
        foreach (string bundleName in bundleFiles.Keys)
        {
            bundleDeps[bundleName] = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        foreach ((string path, IReadOnlyList<string> deps) in EnumerateDependencies(graph))
        {
            if (!bundleByPath.TryGetValue(path, out string? ownerBundle))
            {
                continue;
            }

            foreach (string dep in deps)
            {
                if (bundleByPath.TryGetValue(dep, out string? depBundle)
                    && !string.Equals(ownerBundle, depBundle, StringComparison.OrdinalIgnoreCase))
                {
                    bundleDeps[ownerBundle].Add(depBundle);
                }
            }
        }

        foreach ((string bundleName, Dictionary<string, string> payload) in bundleFiles.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            string bundlePath = Path.Combine(output, bundleName);
            string existingHash = bundleContentHashes[bundleName];

            // Incremental build: an identical bundle need not be rewritten.
            bool reuse = false;
            if (File.Exists(bundlePath))
            {
                try
                {
                    using FileStream stream = File.OpenRead(bundlePath);
                    byte[] headerHash = Convert.ToHexString(SHA256.HashData(stream))[..16].ToLowerInvariant();
                    CatalogBundle? existing = previousCatalog?.FindBundle(bundleName);
                    reuse = existing is not null && string.Equals(existing.Hash, headerHash, StringComparison.OrdinalIgnoreCase);
                }
                catch (IOException)
                {
                    reuse = false;
                }
            }

            List<string> deps = bundleDeps[bundleName].ToList();
            if (!reuse)
            {
                try
                {
                    AssetBundle.CreateBundle(bundlePath, bundleName, deps, payload);
                }
                catch (Exception exception)
                {
                    result.Warnings.Add($"Failed to write bundle '{bundleName}': {exception.Message}");
                    continue;
                }
            }

            string fileHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(bundlePath)))[..16].ToLowerInvariant();
            CatalogBundle catalogBundle = new()
            {
                Name = bundleName,
                Hash = fileHash,
                Size = new FileInfo(bundlePath).Length,
                Dependencies = deps
            };

            foreach (string path in payload.Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string fullPath = files[path];
                string guid = AssetMeta.TryGet(fullPath, out string sidecarGuid)
                    ? sidecarGuid
                    : AssetMeta.StableFromPath(fullPath);

                entriesByPath.TryGetValue(path, out AddressEntry? entry);
                catalogBundle.Assets.Add(new CatalogAsset
                {
                    Path = path,
                    Guid = guid,
                    Address = entry is { Address.Length: > 0 } ? AddressCatalog.Normalize(entry.Address) : path,
                    Labels = entry is null ? [] : [.. entry.Labels],
                    Bundle = bundleName
                });
            }

            result.Catalog.Bundles.Add(catalogBundle);
        }

        result.Catalog.RebuildIndices();
        result.Catalog.Save(Path.Combine(output, AddressCatalog.FileName));

        Logger.Info($"[Addressables] Built {result.BundleCount} bundles for {result.AssetCount} assets in '{output}'.");
        foreach (string warning in result.Warnings)
        {
            Logger.Warning($"[Addressables] {warning}");
        }

        return result;
    }

    /// <summary>Enumerates the graph's dependency edges as (assetPath, directDependencies) pairs.</summary>
    private static IEnumerable<(string Path, IReadOnlyList<string> Dependencies)> EnumerateDependencies(AssetDependencyGraph graph)
    {
        foreach (string path in graph.Paths)
        {
            yield return (path, graph.GetDependencies(path));
        }
    }

    private static Dictionary<string, string> CollectFiles(string root)
    {
        Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);

        foreach (string fullPath in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string relative = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
            string fileName = Path.GetFileName(fullPath);
            string extension = Path.GetExtension(fullPath);

            if (IgnoredExtensions.Contains(extension) || IgnoredFileNames.Contains(fileName))
            {
                continue;
            }

            if (relative.StartsWith("Snapshots/", StringComparison.OrdinalIgnoreCase)
                || relative.Split('/').Any(s =>
                    string.Equals(s, "obj", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s, "bin", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            files[relative] = fullPath;
        }

        return files;
    }

    private static string ResolveGroup(string relativePath, IReadOnlyDictionary<string, AddressEntry> entries, string fullPath)
    {
        if (entries.TryGetValue(relativePath, out AddressEntry? entry)
            && !string.IsNullOrWhiteSpace(entry.Group))
        {
            return entry.Group;
        }

        string[] parts = relativePath.Split('/');
        if (parts.Length > 2 && string.Equals(parts[0], "Assets", StringComparison.OrdinalIgnoreCase))
        {
            return parts[1];
        }

        return parts.Length > 1 ? parts[0] : "Root";
    }

    private static List<List<string>> SplitGroup(
        List<string> paths,
        IReadOnlyDictionary<string, string> files,
        long limitBytes)
    {
        if (limitBytes <= 0)
        {
            return [paths];
        }

        List<List<string>> splits = [];
        List<string> current = [];
        long currentSize = 0;

        foreach (string path in paths)
        {
            long size = new FileInfo(files[path]).Length;
            if (current.Count > 0 && currentSize + size > limitBytes)
            {
                splits.Add(current);
                current = [];
                currentSize = 0;
            }

            current.Add(path);
            currentSize += size;
        }

        if (current.Count > 0)
        {
            splits.Add(current);
        }

        return splits.Count > 0 ? splits : [[]];
    }

    private static string Sanitize(string name)
    {
        char[] cleaned = name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray();
        string result = new(cleaned).Trim('-');
        return result.Length > 0 ? result : "Bundle";
    }
}
