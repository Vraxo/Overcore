using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Rendering;
using Overcore.Serialization;
using Overcore.Utils;
using System.Text;

namespace Overcore.Addressables;

/// <summary>A reference-counted handle to an asset loaded through <see cref="AssetService"/>.</summary>
public class AssetHandle : IDisposable
{
    private AssetService? _owner;

    internal AssetHandle(AssetService owner, string key, string cacheKey, IReadOnlyList<string>? bundleRefs = null)
    {
        _owner = owner;
        Key = key;
        BaseCacheKey = cacheKey;
        BundleRefs = bundleRefs ?? [];
    }

    /// <summary>The address or path this handle was loaded with.</summary>
    public string Key { get; }

    /// <summary>Resolved asset key shared by all typed loads of the same asset.</summary>
    internal string BaseCacheKey { get; }

    /// <summary>Cache key including the loaded value's type, so byte[], string and typed assets never collide.</summary>
    internal virtual string CacheKey => BaseCacheKey;

    /// <summary>Bundle closure kept alive by this handle's cache entry.</summary>
    internal IReadOnlyList<string> BundleRefs { get; }

    /// <summary>True until <see cref="Release"/> or <see cref="Dispose"/> is called.</summary>
    public bool IsValid => _owner is not null;

    /// <summary>Returns this handle's reference on the asset and its bundles.</summary>
    public virtual void Release()
    {
        AssetService? owner = Interlocked.Exchange(ref _owner, null);
        if (owner is null)
        {
            return;
        }

        owner.ReleaseHandle(CacheKey);
        owner.ReleaseBundles(BundleRefs);
    }

    /// <summary>
    /// Drops only the cache reference when ownership of this handle's bundle closure has been
    /// transferred to a typed handle (as in <c>LoadTextAsync</c>).
    /// </summary>
    internal void ReleaseCacheRefOnly()
    {
        Interlocked.Exchange(ref _owner, null)?.ReleaseHandle(CacheKey);
    }

    public void Dispose() => Release();
}

/// <summary>A typed, reference-counted handle whose <see cref="Value"/> is disposed with the handle.</summary>
public sealed class AssetHandle<T> : AssetHandle
{
    private readonly T _value;
    private readonly string _cacheKey;

    internal AssetHandle(AssetService owner, string key, string cacheKey, T value, IReadOnlyList<string>? bundleRefs = null)
        : base(owner, key, cacheKey, bundleRefs)
    {
        _value = value;
        _cacheKey = cacheKey;
    }

    internal override string CacheKey => _cacheKey;

    public T Value => IsValid
        ? _value
        : throw new ObjectDisposedException($"{nameof(AssetHandle<T>)}<{typeof(T).Name}>", $"Handle '{Key}' was released.");
}

/// <summary>A handle to a scene loaded additively; releasing it unloads that scene.</summary>
public sealed class SceneHandle : AssetHandle
{
    private readonly SceneManager _sceneManager;
    private readonly AssetHandle _sourceHandle;
    private int _released;

    internal SceneHandle(AssetService owner, string key, string cacheKey, Scene scene, SceneManager sceneManager, AssetHandle sourceHandle)
        : base(owner, key, cacheKey)
    {
        Scene = scene;
        _sceneManager = sceneManager;
        _sourceHandle = sourceHandle;
    }

    public Scene Scene { get; }

    public override void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        base.Release();
        _sourceHandle.Release();
        _sceneManager.UnloadScene(Scene);
    }
}

/// <summary>
/// Unity's Addressables, rebuilt on Overcore's GUID/YAML and <c>CHPK</c> foundations:
/// load by address, path or guid with <c>await</c>, shared ref-counted handles, streamed bundle
/// acquisition, and additive scene loading. Works identically against split bundles and loose
/// project files (editor simulation mode).
/// </summary>
/// <remarks>
/// Call the load methods from the scene thread. File IO runs on the thread pool; deserialization
/// and scene construction resume on the caller's synchronization context.
/// </remarks>
public sealed class AssetService : IDisposable
{
    private sealed class LoadedAsset(object value)
    {
        public object Value { get; } = value;
        public int RefCount { get; set; } = 1;
    }

    private sealed class LoadedBundle(AssetBundle bundle, IReadOnlyList<string> dependencies)
    {
        public AssetBundle Bundle { get; } = bundle;
        public IReadOnlyList<string> Dependencies { get; } = dependencies;
        public int RefCount { get; set; } = 1;
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, LoadedAsset> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LoadedBundle> _bundles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, Func<byte[], string, object>> _loaders = [];
    private readonly Dictionary<string, string> _guidToPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The active service for the current engine or editor session.</summary>
    public static AssetService? Current { get; private set; }

    public string? RootPath { get; private set; }
    public AddressCatalog? Catalog { get; private set; }
    public AddressablesConfig? Config { get; private set; }

    /// <summary>Wired by <see cref="Engine"/> so prefabs and scenes get the engine's resource manager.</summary>
    public IResourceManager? ResourceManager { get; set; }

    /// <summary>Wired by <see cref="Engine"/> so <see cref="LoadSceneAsync"/> can open scenes.</summary>
    public SceneManager? SceneManager { get; set; }

    public AssetService()
    {
        RegisterDefaultLoaders();
    }

    /// <summary>Initializes the service for a project root, loading <c>content_catalog.yaml</c> when present.</summary>
    public void Initialize(string rootPath, AddressCatalog? catalog = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        ReleaseAll();
        RootPath = Path.GetFullPath(rootPath);
        ProjectFiles.ProjectRoot = RootPath;
        Catalog = catalog ?? AddressCatalog.TryLoad(Path.Combine(RootPath, AddressCatalog.FileName));
        Config = AddressablesConfig.TryLoad(RootPath);
        BuildLooseGuidIndex();
        Current = this;

        Logger.Info($"[Addressables] Initialized '{RootPath}' ({(Catalog is null ? "loose files" : $"{Catalog.Bundles.Count} catalogued bundles")}).");
    }

    /// <summary>Registers a custom typed loader, e.g. for a texture, audio clip or model type.</summary>
    public void RegisterLoader<T>(Func<byte[], string, T> loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        lock (_sync)
        {
            _loaders[typeof(T)] = (bytes, path) => loader(bytes, path)!;
        }
    }

    /// <summary>Loads raw bytes for an address, path or guid, keeping its bundle alive until the handle is released.</summary>
    public async Task<AssetHandle<byte[]>> LoadBytesAsync(string address, CancellationToken cancellationToken = default)
    {
        ResolvedAsset resolved = Resolve(address);
        List<string> bundles = AcquireBundles(resolved);
        try
        {
            byte[] bytes = await Task.Run(() => ReadBytes(resolved.Path), cancellationToken).ConfigureAwait(false);
            return CreateHandle<byte[]>(TypedKey<byte[]>(resolved.CacheKey), bytes, bundles, address);
        }
        catch
        {
            ReleaseBundles(bundles);
            throw;
        }
    }

    /// <summary>Loads a text asset as UTF-8.</summary>
    public async Task<AssetHandle<string>> LoadTextAsync(string address, CancellationToken cancellationToken = default)
    {
        AssetHandle<byte[]> bytes = await LoadBytesAsync(address, cancellationToken);
        try
        {
            return CreateHandle<string>(
                TypedKey<string>(bytes.BaseCacheKey),
                Encoding.UTF8.GetString(bytes.Value),
                bytes.BundleRefs,
                address);
        }
        finally
        {
            bytes.ReleaseCacheRefOnly();
        }
    }

    /// <summary>Loads a typed asset. Built-in types: <c>byte[]</c>, <c>string</c>, <c>PrefabAsset</c>,
    /// <c>ScriptableObjectAsset</c>, <c>ScriptableObject</c> subclasses, <c>IReadOnlyList&lt;GameObject&gt;</c>,
    /// <c>List&lt;GameObject&gt;</c>, <c>GameObject</c> and <c>object</c> (bytes). Custom types can be
    /// added with <see cref="RegisterLoader{T}"/>.</summary>
    public async Task<AssetHandle<T>> LoadAssetAsync<T>(string address, CancellationToken cancellationToken = default)
    {
        if (typeof(T) == typeof(byte[]))
        {
            return (AssetHandle<T>)(object)await LoadBytesAsync(address, cancellationToken);
        }

        AssetHandle<byte[]> bytes = await LoadBytesAsync(address, cancellationToken);
        try
        {
            string path = Resolve(address).Path;
            T value = (T)Deserialize(typeof(T), bytes.Value, path, address);
            return CreateHandle<T>(TypedKey<T>(bytes.BaseCacheKey), value, bytes.BundleRefs, address);
        }
        finally
        {
            bytes.ReleaseCacheRefOnly();
        }
    }

    /// <summary>Loads a prefab hierarchy as detached roots.</summary>
    public async Task<AssetHandle<IReadOnlyList<GameObject>>> LoadPrefabAsync(
        string address, CancellationToken cancellationToken = default) =>
        await LoadAssetAsync<IReadOnlyList<GameObject>>(address, cancellationToken);

    /// <summary>Loads the shared instance of a <see cref="ScriptableObject"/> data asset.</summary>
    public async Task<AssetHandle<ScriptableObject>> LoadScriptableObjectAsync(
        string address, CancellationToken cancellationToken = default) =>
        await LoadAssetAsync<ScriptableObject>(address, cancellationToken);

    /// <summary>
    /// Loads a <c>.yaml</c> scene and opens it in <paramref name="mode"/> (default: additive).
    /// Releasing the returned handle unloads that scene.
    /// </summary>
    public async Task<SceneHandle> LoadSceneAsync(
        string address,
        LoadSceneMode mode = LoadSceneMode.Additive,
        CancellationToken cancellationToken = default)
    {
        SceneManager manager = SceneManager ?? throw new InvalidOperationException(
            "AssetService needs a SceneManager to load scenes.");

        ResolvedAsset resolved = Resolve(address);
        AssetHandle<string> yaml = await LoadTextAsync(address, cancellationToken);
        try
        {
            Scene scene = await manager.LoadSceneFromYamlAsync(resolved.Path, yaml.Value, mode, cancellationToken)
                ?? throw new InvalidOperationException($"Could not open scene '{address}'.");

            return new SceneHandle(this, address, resolved.CacheKey, scene, manager, yaml);
        }
        catch
        {
            yaml.Release();
            throw;
        }
    }

    /// <summary>All cache keys that still have live handles — useful for play-mode leak diagnostics.</summary>
    public IReadOnlyList<string> ActiveHandleKeys
    {
        get
        {
            lock (_sync)
            {
                return _cache
                    .Where(pair => pair.Value.RefCount > 0)
                    .Select(pair => pair.Key.Split('|')[0])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
    }

    /// <summary>Current ref counts of loaded bundles.</summary>
    public IReadOnlyDictionary<string, int> LoadedBundleRefCounts
    {
        get
        {
            lock (_sync)
            {
                return _bundles.ToDictionary(pair => pair.Key, pair => pair.Value.RefCount, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Releases every live handle and unloads all streamed bundles.</summary>
    public void ReleaseAll()
    {
        lock (_sync)
        {
            _cache.Clear();
        }

        List<string> bundleNames;
        lock (_sync)
        {
            bundleNames = [.. _bundles.Keys];
        }

        foreach (string name in bundleNames)
        {
            // Each live handle held its own acquisition; drop them all.
            while (true)
            {
                lock (_sync)
                {
                    if (!_bundles.ContainsKey(name))
                    {
                        break;
                    }
                }

                ReleaseBundle(name);
            }
        }
    }

    private void RegisterDefaultLoaders()
    {
        _loaders[typeof(string)] = (bytes, _) => Encoding.UTF8.GetString(bytes);
        _loaders[typeof(object)] = (bytes, _) => bytes;
        _loaders[typeof(PrefabAsset)] = (_, path) => PrefabAsset.FromPath(path, RootPath);
        _loaders[typeof(ScriptableObjectAsset)] = (_, path) => ScriptableObjectAsset.FromPath(path, RootPath);
        _loaders[typeof(IReadOnlyList<GameObject>)] = (_, path) =>
            PrefabAsset.FromPath(path, RootPath).Load(ResourceManager, RootPath);
        _loaders[typeof(List<GameObject>)] = (_, path) =>
            PrefabAsset.FromPath(path, RootPath).Load(ResourceManager, RootPath).ToList();
        _loaders[typeof(GameObject)] = (_, path) =>
            PrefabAsset.FromPath(path, RootPath).Load(ResourceManager, RootPath).FirstOrDefault()!;

        // ScriptableObject subclasses are matched by assignability at deserialization time.
    }

    private object Deserialize(Type type, byte[] bytes, string path, string cacheKey)
    {
        if (type == typeof(string))
        {
            return Encoding.UTF8.GetString(bytes);
        }

        if (type == typeof(object))
        {
            return bytes;
        }

        if (type == typeof(PrefabAsset))
        {
            return PrefabAsset.FromPath(path, RootPath);
        }

        if (type == typeof(ScriptableObjectAsset))
        {
            return ScriptableObjectAsset.FromPath(path, RootPath);
        }

        if (typeof(ScriptableObject).IsAssignableFrom(type))
        {
            ScriptableObjectAsset asset = ScriptableObjectAsset.FromPath(path, RootPath);
            object? loaded = asset.Load();
            if (loaded is null)
            {
                throw new InvalidOperationException($"Could not load data asset '{path}' as {type.Name}.");
            }

            if (!type.IsInstanceOfType(loaded))
            {
                throw new InvalidCastException($"Asset '{path}' is {loaded.GetType().Name}, not {type.Name}.");
            }

            return loaded;
        }

        if (type == typeof(IReadOnlyList<GameObject>) || type == typeof(List<GameObject>))
        {
            IReadOnlyList<GameObject> roots = PrefabAsset.FromPath(path, RootPath).Load(ResourceManager, RootPath);
            return type == typeof(List<GameObject>) ? roots.ToList() : roots;
        }

        if (type == typeof(GameObject))
        {
            return PrefabAsset.FromPath(path, RootPath).Load(ResourceManager, RootPath).FirstOrDefault()!;
        }

        lock (_sync)
        {
            if (_loaders.TryGetValue(type, out Func<byte[], string, object>? loader))
            {
                return loader(bytes, path);
            }
        }

        throw new NotSupportedException(
            $"No asset loader for {type.Name} (key '{cacheKey}'). Register one with AssetService.RegisterLoader<{type.Name}>.");
    }

    /// <summary>Editor simulation mode: a guid→path index from <c>.meta</c> sidecars.</summary>
    private void BuildLooseGuidIndex()
    {
        _guidToPath.Clear();
        if (RootPath is null || !Directory.Exists(RootPath))
        {
            return;
        }

        foreach (string meta in Directory.EnumerateFiles(RootPath, "*.meta", SearchOption.AllDirectories))
        {
            string assetPath = meta[..^".meta".Length];
            if (AssetMeta.TryGet(assetPath, out string guid))
            {
                _guidToPath[guid] = Path.GetRelativePath(RootPath, assetPath).Replace('\\', '/');
            }
        }
    }

    private ResolvedAsset Resolve(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);

        if (Catalog is not null)
        {
            CatalogAsset? entry = AddressCatalog.Normalize(address).Length == 32 && IsHexGuid(address)
                ? Catalog.FindByGuid(address)
                : Catalog.FindByAddress(address);

            if (entry is not null)
            {
                return new ResolvedAsset(entry.Path, entry.Guid, entry.Address, entry.Bundle, entry.Bundle.Length > 0 ? entry.Bundle : entry.Path);
            }
        }

        string? configuredPath = Config?.FindByAddress(address)?.Path;
        string addressKey = AddressCatalog.Normalize(address);
        if (configuredPath is null && _guidToPath.TryGetValue(addressKey, out string? guidPath))
        {
            configuredPath = guidPath;
        }

        string path = AddressCatalog.NormalizePath(configuredPath ?? address);

        if (path.Length > 0 && !path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        {
            // Addresses may omit the leading "Assets/" that catalog paths carry.
            // Prefer the canonical "Assets/..." spelling so path and guid loads share one cache key.
            string[] candidates = path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                ? [path]
                : ["Assets/" + path, path];

            foreach (string candidate in candidates)
            {
                // A bundle may hold the asset even when no loose file exists on disk.
                if (Catalog is not null || ProjectFiles.HasFile(candidate))
                {
                    return new ResolvedAsset(candidate, string.Empty, AddressCatalog.Normalize(address), string.Empty, candidate);
                }
            }
        }

        throw new FileNotFoundException($"Address '{address}' could not be resolved.", address);
    }

    private static bool IsHexGuid(string value) => value.Length == 32 && value.All(Uri.IsHexDigit);

    private byte[] ReadBytes(string relativePath)
    {
        using Stream? stream = ProjectFiles.Open(relativePath);
        if (stream is null)
        {
            throw new FileNotFoundException($"Asset '{relativePath}' was not found in the catalog or on disk.", relativePath);
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private List<string> AcquireBundles(ResolvedAsset resolved)
    {
        if (string.IsNullOrWhiteSpace(resolved.Bundle))
        {
            return [];
        }

        List<string> acquired = [];
        try
        {
            lock (_sync)
            {
                IEnumerable<string> closure = Catalog?.ResolveBundleClosure(resolved.Bundle) ?? [resolved.Bundle];
                foreach (string name in closure)
                {
                    if (_bundles.TryGetValue(name, out LoadedBundle? loaded))
                    {
                        loaded.RefCount++;
                    }
                    else
                    {
                        string bundlePath = RootPath is null ? name : Path.Combine(RootPath, name);
                        AssetBundle? bundle = AssetBundle.Load(bundlePath);
                        if (bundle is null)
                        {
                            throw new FileNotFoundException($"Bundle '{bundlePath}' was not found.");
                        }

                        IReadOnlyList<string> deps = Catalog?.FindBundle(name)?.Dependencies ?? bundle.Dependencies;
                        _bundles[name] = new LoadedBundle(bundle, deps);
                        ProjectFiles.RegisterBundle(bundle);
                    }

                    acquired.Add(name);
                }
            }

            return acquired;
        }
        catch
        {
            ReleaseBundles(acquired);
            throw;
        }
    }

    internal void ReleaseBundles(IReadOnlyList<string> bundles)
    {
        for (int index = bundles.Count - 1; index >= 0; index--)
        {
            ReleaseBundle(bundles[index]);
        }
    }

    private void ReleaseBundle(string name)
    {
        LoadedBundle? removed;
        IReadOnlyList<string> dependencies;

        lock (_sync)
        {
            if (!_bundles.TryGetValue(name, out LoadedBundle? loaded))
            {
                return;
            }

            if (--loaded.RefCount > 0)
            {
                return;
            }

            _bundles.Remove(name);
            removed = loaded;
            dependencies = loaded.Dependencies;
        }

        ProjectFiles.UnregisterBundle(removed.Bundle);
        removed.Bundle.Dispose();

        foreach (string dependency in dependencies)
        {
            ReleaseBundle(dependency);
        }
    }

    private static string TypedKey<T>(string baseKey) => baseKey + "|" + typeof(T).FullName;

    private AssetHandle<T> CreateHandle<T>(string cacheKey, T value, IReadOnlyList<string> bundles, string displayKey)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue(cacheKey, out LoadedAsset? existing))
            {
                existing.RefCount++;
                return new AssetHandle<T>(this, displayKey, cacheKey, (T)existing.Value, bundles);
            }

            // Bundle ownership lives on the handles, not on the cache entry.
            _cache[cacheKey] = new LoadedAsset(value!);
        }

        return new AssetHandle<T>(this, displayKey, cacheKey, value, bundles);
    }

    internal void ReleaseHandle(string key)
    {
        lock (_sync)
        {
            if (!_cache.TryGetValue(key, out LoadedAsset? entry))
            {
                return;
            }

            if (--entry.RefCount > 0)
            {
                return;
            }

            _cache.Remove(key);
        }
    }

    public void Dispose()
    {
        ReleaseAll();
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }

        GC.SuppressFinalize(this);
    }

    private sealed record ResolvedAsset(string Path, string Guid, string Address, string Bundle, string CacheKey);
}
