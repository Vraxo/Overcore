using Overcore.Utils;
using System.Text.RegularExpressions;

namespace Overcore.Addressables;

/// <summary>
/// A static dependency graph over a project folder. Edges come from <c>.meta</c> guids quoted by
/// scene/prefab/data-asset YAML, project-relative path fields, and glTF/Sprite JSON URIs.
/// No Unity <c>AssetDatabase</c> or engine runtime is needed: the same walker runs in the editor,
/// in the build pipeline and in headless tests.
/// </summary>
public sealed class AssetDependencyGraph
{
    private static readonly Regex YamlReferenceRegex = new(
        @"\b(?:Asset|Prefab|Path|Texture|Font|SourcePath|AudioClip|Script|Sprite|Atlas|Model|Clip|Controller|Avatar|Skeleton|Guid)\s*:\s*""?([A-Za-z0-9_./\\\-:]+)""?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TokenGuidRegex = new(
        @"\b(?:asset|prefab):([0-9a-fA-F]{32})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UriRegex = new(
        @"""uri""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TextureJsonRegex = new(
        @"""texture""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".meta", ".pak"
    };

    private static readonly HashSet<string> IgnoredFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "project.yaml",
        AddressablesConfig.FileName,
        AddressCatalog.FileName
    };

    private readonly Dictionary<string, List<string>> _dependencies;
    private readonly List<string> _warnings;

    private AssetDependencyGraph(Dictionary<string, List<string>> dependencies, List<string> warnings)
    {
        _dependencies = dependencies;
        _warnings = warnings;
    }

    /// <summary>All relative paths in the graph, sorted.</summary>
    public IReadOnlyCollection<string> Paths => _dependencies.Keys;

    /// <summary>Diagnostics for unresolved guids/paths and dependency cycles.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Direct dependencies of <paramref name="relativePath"/>, sorted and deduplicated.</summary>
    public IReadOnlyList<string> GetDependencies(string relativePath) =>
        _dependencies.TryGetValue(AddressCatalog.NormalizePath(relativePath), out List<string>? deps)
            ? deps
            : Array.Empty<string>();

    /// <summary>Transitive closure of <paramref name="roots"/> including the roots themselves, sorted.</summary>
    public IReadOnlyList<string> GetClosure(IEnumerable<string> roots)
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            string key = AddressCatalog.NormalizePath(root);
            if (_dependencies.ContainsKey(key))
            {
                result.Add(key);
            }
        }

        if (result.Count == 0)
        {
            return Array.Empty<string>();
        }

        // BFS over an immutable graph cannot loop, so no explicit stack is needed here.
        Queue<string> pending = new(result);
        while (pending.Count > 0)
        {
            foreach (string dependency in GetDependencies(pending.Dequeue()))
            {
                if (result.Add(dependency))
                {
                    pending.Enqueue(dependency);
                }
            }
        }

        return result.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Analyzes every asset under <paramref name="projectRoot"/>. When <paramref name="roots"/> is given,
    /// only those roots and their transitive dependencies are returned.
    /// </summary>
    public static AssetDependencyGraph Build(string projectRoot, IEnumerable<string>? roots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        string root = Path.GetFullPath(projectRoot);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Project root not found: {root}");
        }

        Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> guidToPath = new(StringComparer.OrdinalIgnoreCase);
        List<string> warnings = [];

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

            // Generated build artifacts and platform folders are not project assets.
            if (IsGeneratedFolder(relative))
            {
                continue;
            }

            files[relative] = fullPath;
            string guid = AssetMeta.TryGet(fullPath, out string sidecarGuid)
                ? sidecarGuid
                : AssetMeta.StableFromPath(fullPath);
            guidToPath[guid] = relative;
        }

        Dictionary<string, List<string>> dependencies = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> warningSet = new(StringComparer.Ordinal);

        foreach ((string relative, string fullPath) in files)
        {
            HashSet<string> found = new(StringComparer.OrdinalIgnoreCase);

            if (IsTextAsset(relative))
            {
                string text;
                try
                {
                    text = File.ReadAllText(fullPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    warningSet.Add($"Could not read '{relative}': {exception.Message}");
                    continue;
                }

                foreach (Match match in YamlReferenceRegex.Matches(text))
                {
                    string value = match.Groups[1].Value;
                    if (IsHexGuid(value))
                    {
                        if (guidToPath.TryGetValue(value, out string? dep))
                        {
                            found.Add(dep);
                        }
                        else
                        {
                            warningSet.Add($"'{relative}' references missing guid '{value}'.");
                        }

                        continue;
                    }

                    if (TryResolvePath(value, relative, files, out string? resolved))
                    {
                        found.Add(resolved);
                    }
                }

                foreach (Match match in TokenGuidRegex.Matches(text))
                {
                    string guid = match.Groups[1].Value;
                    if (guidToPath.TryGetValue(guid, out string? dep))
                    {
                        found.Add(dep);
                    }
                    else
                    {
                        warningSet.Add($"'{relative}' references missing guid '{guid}'.");
                    }
                }

                if (relative.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match match in UriRegex.Matches(text))
                    {
                        string uri = match.Groups[1].Value;
                        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                            || uri.Contains("://", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        uri = Uri.UnescapeDataString(uri);
                        string combined = Path.GetDirectoryName(relative) is { Length: > 0 } dir
                            ? dir + "/" + uri
                            : uri;

                        if (TryResolvePath(combined, relative, files, out string? resolved))
                        {
                            found.Add(resolved);
                        }
                        else
                        {
                            warningSet.Add($"'{relative}' references missing URI '{uri}'.");
                        }
                    }
                }

                if (relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match match in TextureJsonRegex.Matches(text))
                    {
                        if (TryResolvePath(match.Groups[1].Value, relative, files, out string? resolved))
                        {
                            found.Add(resolved);
                        }
                    }
                }
            }

            found.Remove(relative);
            dependencies[relative] = found.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Detect cycles once, on the complete graph, and report them deterministically.
        HashSet<string> completed = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in dependencies.Keys)
        {
            if (completed.Contains(path))
            {
                continue;
            }

            List<string> chain = [];
            HashSet<string> active = new(StringComparer.OrdinalIgnoreCase);
            DetectCycle(path, dependencies, completed, active, chain, warningSet);
        }

        Dictionary<string, List<string>> result = dependencies;
        if (roots is not null)
        {
            var index = new AssetDependencyGraph(dependencies, []);
            HashSet<string> closure = new(index.GetClosure(roots), StringComparer.OrdinalIgnoreCase);
            result = dependencies
                .Where(pair => closure.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        }

        warnings.AddRange(warningSet.OrderBy(w => w, StringComparer.Ordinal));
        return new AssetDependencyGraph(result, warnings);
    }

    private static void DetectCycle(
        string current,
        Dictionary<string, List<string>> graph,
        HashSet<string> completed,
        HashSet<string> active,
        List<string> chain,
        HashSet<string> warnings)
    {
        if (completed.Contains(current))
        {
            return;
        }

        if (!active.Add(current))
        {
            int start = chain.IndexOf(current);
            string cycle = start >= 0
                ? string.Join(" -> ", chain.Skip(start).Append(current))
                : current;
            warnings.Add($"Dependency cycle: {cycle}");
            return;
        }

        chain.Add(current);
        if (graph.TryGetValue(current, out List<string>? deps))
        {
            foreach (string dep in deps)
            {
                DetectCycle(dep, graph, completed, active, chain, warnings);
            }
        }

        chain.RemoveAt(chain.Count - 1);
        active.Remove(current);
        completed.Add(current);
    }

    private static bool IsGeneratedFolder(string relative)
    {
        return relative.StartsWith("Snapshots/", StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
            || relative.Split('/').Any(segment =>
                string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTextAsset(string relative)
    {
        string extension = Path.GetExtension(relative);
        return extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".yml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".prefab", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".asset", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".mixer", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".behavior", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".inputactions", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".controller", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".anim", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".avatar", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gltf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHexGuid(string value)
    {
        return value.Length == 32 && value.All(Uri.IsHexDigit);
    }

    private static bool TryResolvePath(
        string raw,
        string owner,
        Dictionary<string, string> files,
        out string? resolved)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string normalized = AddressCatalog.NormalizePath(raw);
        if (normalized.Length == 0 || normalized.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (files.ContainsKey(normalized))
        {
            resolved = normalized;
            return true;
        }

        string extensionless = normalized;
        int dot = normalized.LastIndexOf('.');
        if (dot > normalized.LastIndexOf('/'))
        {
            extensionless = normalized[..dot];
        }

        string prefix = extensionless + ".";
        foreach (string key in files.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                resolved = key;
                return true;
            }
        }

        // A bare file name in a reference is matched against any asset with that name.
        string fileName = normalized[(normalized.LastIndexOf('/') + 1)..];
        if (!string.IsNullOrEmpty(fileName))
        {
            foreach (string key in files.Keys)
            {
                string keyName = key[(key.LastIndexOf('/') + 1)..];
                if (string.Equals(keyName, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    resolved = key;
                    return true;
                }
            }
        }

        return false;
    }
}
