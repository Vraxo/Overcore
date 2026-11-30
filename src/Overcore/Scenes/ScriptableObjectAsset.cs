using Overcore.Components;
using Overcore.Serialization;
using Overcore.Utils;
using System.Collections.Concurrent;

namespace Overcore.Core;

/// <summary>
/// A serializable handle to a <c>.asset</c> file in the project, the data-asset counterpart of
/// <see cref="PrefabAsset"/>: scripts and components declare properties of type
/// <see cref="ScriptableObjectAsset"/> (or of a concrete <see cref="ScriptableObject"/> subclass)
/// so designers can drag an asset onto an inspector slot and read its values at run time.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Load"/> returns the shared asset instance — the same object every reference to the
/// asset sees — cached by guid. <see cref="Instantiate"/> returns a clone for per-instance tweaks.
/// </para>
/// <para>
/// The handle is what scenes store; the live instance is what scripts read. A scene field typed as a
/// concrete <see cref="ScriptableObject"/> subclass serializes to the same link and resolves to the
/// same shared instance.
/// </para>
/// </remarks>
public sealed class ScriptableObjectAsset : IEquatable<ScriptableObjectAsset>
{
    /// <summary>File extension of a data asset, as Unity writes it.</summary>
    public const string Extension = ".asset";

    private static readonly ConcurrentDictionary<string, ScriptableObject> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The 32-character lowercase hex GUID stored in the asset's <c>.meta</c> sidecar, when known.</summary>
    public string AssetGuid { get; }

    /// <summary>The project-relative or absolute path to the <c>.asset</c> file, normalized to forward slashes.</summary>
    public string AssetPath { get; }

    /// <summary>The class name of the asset's type, e.g. <c>ItemData</c>.</summary>
    public string TypeName { get; }

    /// <summary>Display name of the asset (file name without extension).</summary>
    public string Name => !string.IsNullOrWhiteSpace(AssetPath)
        ? Path.GetFileNameWithoutExtension(AssetPath)
        : (string.IsNullOrWhiteSpace(AssetGuid) ? "ScriptableObject" : AssetGuid);

    public ScriptableObjectAsset(string assetGuid, string assetPath, string typeName = "")
    {
        AssetGuid = assetGuid?.Trim() ?? string.Empty;
        AssetPath = NormalizePath(assetPath);
        TypeName = typeName?.Trim() ?? string.Empty;
    }

    /// <summary>Creates a <see cref="ScriptableObjectAsset"/> from a file path, reading or deriving its <see cref="AssetGuid"/>.</summary>
    public static ScriptableObjectAsset FromPath(string path, string? projectRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string resolved = ResolveDiskPath(path, projectRoot);
        string guid = !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved)
            ? AssetMeta.GetOrCreate(resolved)
            : string.Empty;

        string relative = MakeRelativeIfUnderRoot(path, resolved, projectRoot);
        string typeName = PeekTypeName(resolved, relative, projectRoot);

        return new ScriptableObjectAsset(guid, relative, typeName);
    }

    /// <summary>Creates a <see cref="ScriptableObjectAsset"/> from a GUID and optional fallback path.</summary>
    public static ScriptableObjectAsset? FromGuidOrPath(string? assetGuid, string? assetPath, string? projectRoot = null)
    {
        string guid = assetGuid?.Trim() ?? string.Empty;
        string path = NormalizePath(assetPath);

        if (guid.Length == 0 && path.Length == 0)
        {
            return null;
        }

        string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;

        if (guid.Length > 0 && !string.IsNullOrWhiteSpace(root))
        {
            string? found = AssetMeta.FindByGuid(root, guid);
            if (!string.IsNullOrWhiteSpace(found))
            {
                path = NormalizePath(Path.GetRelativePath(root, found));
            }
        }
        else if (guid.Length == 0 && path.Length > 0)
        {
            string resolved = ResolveDiskPath(path, root);
            if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
            {
                guid = AssetMeta.GetOrCreate(resolved);
            }
        }

        string typeName = PeekTypeName(ResolveDiskPath(path, root), path, root);
        return new ScriptableObjectAsset(guid, path, typeName);
    }

    /// <summary>Creates a new <c>.asset</c> file holding a default instance of <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The data type to create.</typeparam>
    /// <param name="path">Where the asset is written: absolute, or project-relative.</param>
    /// <param name="projectRoot">Project root for relative paths; defaults to <see cref="ProjectFiles.ProjectRoot"/>.</param>
    /// <returns>The handle to the new asset.</returns>
    public static ScriptableObjectAsset Create<T>(string path, string? projectRoot = null) where T : ScriptableObject, new() =>
        Create(typeof(T), path, projectRoot);

    /// <summary>Creates a new <c>.asset</c> file holding a default instance of the given type.</summary>
    /// <param name="type">A concrete <see cref="ScriptableObject"/> type with a parameterless constructor.</param>
    /// <param name="path">Where the asset is written: absolute, or project-relative.</param>
    /// <param name="projectRoot">Project root for relative paths; defaults to <see cref="ProjectFiles.ProjectRoot"/>.</param>
    /// <returns>The handle to the new asset.</returns>
    public static ScriptableObjectAsset Create(Type type, string path, string? projectRoot = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!typeof(ScriptableObject).IsAssignableFrom(type) || type.IsAbstract)
        {
            throw new ArgumentException($"'{type.Name}' is not a concrete ScriptableObject type.", nameof(type));
        }

        string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;
        string fullPath = Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : (!string.IsNullOrWhiteSpace(root)
                ? Path.GetFullPath(Path.Combine(root, path))
                : Path.GetFullPath(path));

        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        ScriptableObject instance = ScriptableObject.CreateInstance(type);
        instance.Name = Path.GetFileNameWithoutExtension(fullPath);
        instance.Reset();

        new ScriptableObjectSerializer().Save(instance, fullPath);

        string guid = AssetMeta.GetOrCreate(fullPath);
        string relative = MakeRelativeIfUnderRoot(path, fullPath, root);

        // The instance just written is the shared one: cache it so the first Load() does not re-read the file.
        instance.AssetGuid = guid;
        instance.AssetPath = relative;
        Cache[guid] = instance;
        Cache[relative] = instance;

        return new ScriptableObjectAsset(guid, relative, type.Name);
    }

    /// <summary>Loads the asset as the shared instance every reference sees, cached by guid.</summary>
    /// <returns>The shared instance, or null when the file is missing or its type is unregistered.</returns>
    public ScriptableObject? Load()
    {
        string cacheKey = !string.IsNullOrWhiteSpace(AssetGuid) ? AssetGuid : AssetPath;
        if (!string.IsNullOrWhiteSpace(cacheKey) && Cache.TryGetValue(cacheKey, out ScriptableObject? cached))
        {
            return cached;
        }

        string? yaml = ReadYaml();
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return null;
        }

        // Cache the instance before its references resolve, so a cyclic asset graph
        // (A references B, B references A) resolves back to the same object.
        ScriptableObject? loaded = new ScriptableObjectSerializer().LoadFromString(
            yaml,
            AssetGuid,
            AssetPath,
            onInstanceCreated: instance =>
            {
                if (!string.IsNullOrWhiteSpace(AssetGuid))
                {
                    Cache[AssetGuid] = instance;
                }

                if (!string.IsNullOrWhiteSpace(AssetPath))
                {
                    Cache[AssetPath] = instance;
                }
            });

        if (loaded is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(AssetGuid))
        {
            Cache[AssetGuid] = loaded;
        }

        if (!string.IsNullOrWhiteSpace(AssetPath))
        {
            Cache[AssetPath] = loaded;
        }

        return loaded;
    }

    /// <summary>Loads the asset as <typeparamref name="T"/>, or null when it is not of that type.</summary>
    /// <typeparam name="T">The expected data type.</typeparam>
    /// <returns>The shared instance, or null.</returns>
    public T? Load<T>() where T : ScriptableObject => Load() as T;

    /// <summary>Clones the shared asset instance for per-instance use.</summary>
    /// <returns>A clone, or null when the asset cannot be loaded.</returns>
    public ScriptableObject? Instantiate()
    {
        ScriptableObject? shared = Load();
        return shared is null ? null : ScriptableObject.Instantiate(shared);
    }

    /// <summary>Clones the shared asset instance as <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The expected data type.</typeparam>
    /// <returns>A clone, or null.</returns>
    public T? Instantiate<T>() where T : ScriptableObject
    {
        ScriptableObject? shared = Load();
        return shared is T typed ? ScriptableObject.Instantiate(typed) : null;
    }

    /// <summary>Forgets every cached shared instance. Tests and hot reloads use this.</summary>
    public static void ClearCache() => Cache.Clear();

    /// <summary>Removes one asset from the cache, so the next <see cref="Load"/> re-reads its file.</summary>
    /// <param name="assetGuid">The guid to forget.</param>
    /// <param name="assetPath">The path to forget.</param>
    public static void Invalidate(string? assetGuid, string? assetPath)
    {
        if (!string.IsNullOrWhiteSpace(assetGuid))
        {
            Cache.TryRemove(assetGuid, out _);
        }

        if (!string.IsNullOrWhiteSpace(assetPath))
        {
            Cache.TryRemove(assetPath, out _);
        }
    }

    internal string? ResolveExistingFilePath(string? projectRoot = null)
    {
        string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;

        if (!string.IsNullOrWhiteSpace(AssetGuid) && !string.IsNullOrWhiteSpace(root))
        {
            string? byGuid = AssetMeta.FindByGuid(root, AssetGuid);
            if (!string.IsNullOrWhiteSpace(byGuid) && File.Exists(byGuid))
            {
                return byGuid;
            }
        }

        string resolved = ResolveDiskPath(AssetPath, root);
        return !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved) ? resolved : null;
    }

    private string? ReadYaml()
    {
        string? diskPath = ResolveExistingFilePath();
        if (!string.IsNullOrWhiteSpace(diskPath))
        {
            return File.ReadAllText(diskPath);
        }

        if (!string.IsNullOrWhiteSpace(AssetPath))
        {
            using Stream? stream = ProjectFiles.Open(AssetPath);
            if (stream is not null)
            {
                using StreamReader reader = new(stream);
                return reader.ReadToEnd();
            }
        }

        return null;
    }

    private static string PeekTypeName(string resolvedPath, string relativePath, string? projectRoot)
    {
        string? diskPath = !string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath)
            ? resolvedPath
            : null;

        string? yaml = null;
        if (diskPath is not null)
        {
            try { yaml = File.ReadAllText(diskPath); } catch (IOException) { }
        }
        else if (!string.IsNullOrWhiteSpace(relativePath))
        {
            using Stream? stream = ProjectFiles.Open(relativePath);
            if (stream is not null)
            {
                using StreamReader reader = new(stream);
                yaml = reader.ReadToEnd();
            }
        }

        if (string.IsNullOrWhiteSpace(yaml))
        {
            return string.Empty;
        }

        foreach (string line in yaml.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("Type:", StringComparison.Ordinal))
            {
                return trimmed["Type:".Length..].Trim();
            }
        }

        return string.Empty;
    }

    private static string ResolveDiskPath(string path, string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        if (Path.IsPathRooted(path) && File.Exists(path))
        {
            return Path.GetFullPath(path);
        }

        string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;
        if (!string.IsNullOrWhiteSpace(root))
        {
            string candidate = Path.GetFullPath(Path.Combine(root, path));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return ProjectFiles.Find(path) ?? string.Empty;
    }

    private static string MakeRelativeIfUnderRoot(string originalPath, string resolvedPath, string? projectRoot)
    {
        string? root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : ProjectFiles.ProjectRoot;
        if (!string.IsNullOrWhiteSpace(root) && !string.IsNullOrWhiteSpace(resolvedPath))
        {
            string fullRoot = Path.GetFullPath(root);
            string fullResolved = Path.GetFullPath(resolvedPath);
            if (fullResolved.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return NormalizePath(Path.GetRelativePath(fullRoot, fullResolved));
            }
        }

        return NormalizePath(originalPath);
    }

    internal static string NormalizePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace('\\', '/');

    public bool Equals(ScriptableObjectAsset? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(AssetGuid) && !string.IsNullOrWhiteSpace(other.AssetGuid))
        {
            return string.Equals(AssetGuid, other.AssetGuid, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(AssetPath, other.AssetPath, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj) => obj is ScriptableObjectAsset other && Equals(other);

    public override int GetHashCode() =>
        !string.IsNullOrWhiteSpace(AssetGuid)
            ? StringComparer.OrdinalIgnoreCase.GetHashCode(AssetGuid)
            : StringComparer.OrdinalIgnoreCase.GetHashCode(AssetPath);

    public override string ToString() =>
        !string.IsNullOrWhiteSpace(AssetPath) ? $"{Name} ({AssetPath})" : Name;
}
