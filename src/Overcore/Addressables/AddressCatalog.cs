using Overcore.Core.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Overcore.Addressables;

/// <summary>One authored address pointing at a project-relative asset path.</summary>
public sealed class AddressEntry
{
    public string Address { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? Guid { get; set; }
    public string Group { get; set; } = "Default";
    public List<string> Labels { get; set; } = [];
}

/// <summary>A named group of addresses, which becomes one or more content-addressable bundles.</summary>
public sealed class AddressGroup
{
    public string Name { get; set; } = "Default";
    public List<AddressEntry> Entries { get; set; } = [];
}

/// <summary>
/// The editor-authored <c>.addressables.yaml</c> file. Addresses are optional: any asset in the
/// project can be loaded by its normalized project-relative path, and entries here add short names,
/// labels and explicit bundle grouping on top.
/// </summary>
public sealed class AddressablesConfig
{
    public const string FileName = ".addressables.yaml";

    public List<AddressGroup> Groups { get; set; } = [];

    public static AddressablesConfig? TryLoad(string projectRootOrFile)
    {
        string path = Directory.Exists(projectRootOrFile)
            ? Path.Combine(projectRootOrFile, FileName)
            : projectRootOrFile;

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            IDeserializer deserializer = new DeserializerBuilder()
                .WithNamingConvention(PascalCaseNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();

            return deserializer.Deserialize<AddressablesConfig>(File.ReadAllText(path)) ?? new AddressablesConfig();
        }
        catch (Exception exception)
        {
            Logger.Error($"[Addressables] Could not read '{path}': {exception.Message}");
            return null;
        }
    }

    public void Save(string path)
    {
        ISerializer serializer = new SerializerBuilder()
            .WithNamingConvention(PascalCaseNamingConvention.Instance)
            .Build();

        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, serializer.Serialize(this));
    }

    public AddressEntry? FindByAddress(string address)
    {
        string key = AddressCatalog.Normalize(address);
        foreach (AddressGroup group in Groups)
        {
            foreach (AddressEntry entry in group.Entries)
            {
                if (string.Equals(AddressCatalog.Normalize(entry.Address), key, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        return null;
    }

    public AddressEntry? FindByPath(string path)
    {
        string key = AddressCatalog.NormalizePath(path);
        foreach (AddressGroup group in Groups)
        {
            foreach (AddressEntry entry in group.Entries)
            {
                if (string.Equals(AddressCatalog.NormalizePath(entry.Path), key, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        return null;
    }

    /// <summary>Returns all addresses carrying <paramref name="label"/>, case-insensitive.</summary>
    public IEnumerable<AddressEntry> FindByLabel(string label)
    {
        foreach (AddressGroup group in Groups)
        {
            foreach (AddressEntry entry in group.Entries)
            {
                if (entry.Labels.Any(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return entry;
                }
            }
        }
    }
}

/// <summary>An asset's entry in the built content catalog.</summary>
public sealed class CatalogAsset
{
    public string Path { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public List<string> Labels { get; set; } = [];
    public string Bundle { get; set; } = string.Empty;
}

/// <summary>A built bundle and the assets it contains.</summary>
public sealed class CatalogBundle
{
    public string Name { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;
    public long Size { get; set; }
    public List<string> Dependencies { get; set; } = [];
    public List<CatalogAsset> Assets { get; set; } = [];
}

/// <summary>
/// The built <c>content_catalog.yaml</c> shipped beside split <c>.pak</c> bundles: a deterministic,
/// content-addressed map from addresses, paths and guids to bundle files.
/// </summary>
public sealed class AddressCatalog
{
    public const string FileName = "content_catalog.yaml";
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<CatalogBundle> Bundles { get; set; } = [];

    private readonly Dictionary<string, CatalogAsset> _byAddress = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CatalogAsset> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CatalogAsset> _byGuid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CatalogBundle> _byBundle = new(StringComparer.OrdinalIgnoreCase);

    public static AddressCatalog? TryLoad(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            IDeserializer deserializer = new DeserializerBuilder()
                .WithNamingConvention(PascalCaseNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();

            AddressCatalog? catalog = deserializer.Deserialize<AddressCatalog>(File.ReadAllText(path));
            catalog?.RebuildIndices();
            return catalog;
        }
        catch (Exception exception)
        {
            Logger.Error($"[Addressables] Could not read catalog '{path}': {exception.Message}");
            return null;
        }
    }

    public void Save(string path)
    {
        ISerializer serializer = new SerializerBuilder()
            .WithNamingConvention(PascalCaseNamingConvention.Instance)
            .Build();

        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        RebuildIndices();
        File.WriteAllText(path, serializer.Serialize(this));
    }

    /// <summary>Rebuilds lookup indices after loading or programmatic construction.</summary>
    public void RebuildIndices()
    {
        _byAddress.Clear();
        _byPath.Clear();
        _byGuid.Clear();
        _byBundle.Clear();

        foreach (CatalogBundle bundle in Bundles)
        {
            _byBundle[bundle.Name] = bundle;
            foreach (CatalogAsset asset in bundle.Assets)
            {
                asset.Bundle = bundle.Name;
                _byPath[NormalizePath(asset.Path)] = asset;

                if (!string.IsNullOrWhiteSpace(asset.Guid))
                {
                    _byGuid[asset.Guid] = asset;
                }

                if (string.IsNullOrWhiteSpace(asset.Address))
                {
                    continue;
                }

                _byAddress[Normalize(asset.Address)] = asset;
                // Every asset is also addressable by its path, so a short address never hides the path form.
                _byAddress.TryAdd(NormalizePath(asset.Path), asset);
                string withoutExtension = StripExtension(NormalizePath(asset.Path));
                _byAddress.TryAdd(withoutExtension, asset);
            }
        }
    }

    public CatalogAsset? FindByAddress(string address)
    {
        string key = Normalize(address);
        if (_byAddress.TryGetValue(key, out CatalogAsset? asset))
        {
            return asset;
        }

        string pathKey = NormalizePath(address);
        return _byPath.TryGetValue(pathKey, out asset) ? asset : null;
    }

    public CatalogAsset? FindByPath(string path) =>
        _byPath.TryGetValue(NormalizePath(path), out CatalogAsset? asset) ? asset : null;

    public CatalogAsset? FindByGuid(string guid) =>
        _byGuid.TryGetValue(guid, out CatalogAsset? asset) ? asset : null;

    public CatalogBundle? FindBundle(string name) =>
        _byBundle.TryGetValue(name, out CatalogBundle? bundle) ? bundle : null;

    /// <summary>
    /// Returns <paramref name="bundleName"/> and all of its transitive dependencies in load order
    /// (dependencies first), guarding against cycles.
    /// </summary>
    public IReadOnlyList<string> ResolveBundleClosure(string bundleName)
    {
        List<string> ordered = [];
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        Visit(bundleName, ordered, visited, null);
        return ordered;
    }

    private void Visit(string name, List<string> ordered, HashSet<string> visited, HashSet<string>? stack)
    {
        if (!visited.Add(name))
        {
            return;
        }

        stack ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!stack.Add(name))
        {
            Logger.Warning($"[Addressables] Bundle dependency cycle involving '{name}'.");
            return;
        }

        if (FindBundle(name) is { } bundle)
        {
            foreach (string dependency in bundle.Dependencies)
            {
                Visit(dependency, ordered, visited, stack);
            }
        }

        ordered.Add(name);
        stack.Remove(name);
    }

    /// <summary>Normalizes an address or path to forward slashes, collapsing <c>.</c> and <c>..</c> segments.</summary>
    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        Stack<string> segments = new();
        foreach (string segment in value.Trim().Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.Pop();
                }

                continue;
            }

            segments.Push(segment);
        }

        return string.Join('/', segments.Reverse());
    }

    public static string NormalizePath(string path)
    {
        string normalized = Normalize(path);
        int index = normalized.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
        return index > 0 ? normalized[index..] : normalized;
    }

    private static string StripExtension(string path)
    {
        int slash = path.LastIndexOf('/');
        int dot = path.LastIndexOf('.');
        return dot > slash ? path[..dot] : path;
    }
}
