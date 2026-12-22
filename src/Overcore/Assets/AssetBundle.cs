using Overcore.Core.Logging;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Overcore.Core;

/// <summary>
/// A <c>CHPK</c> asset archive. Version 1 is a flat path→offset index kept for existing builds;
/// version 2 adds a bundle name, dependency list, per-entry content hashes and optional Deflate
/// compression, which is what the Addressables bundle builder emits.
/// </summary>
public class AssetBundle : IDisposable
{
    private const string Magic = "CHPK";
    private const int Version1 = 1;
    private const int Version2 = 2;

    private const byte CompressionNone = 0;
    private const byte CompressionDeflate = 1;

    private sealed record Entry(long Offset, long Size, string Hash, byte Compression);

    private FileStream? _stream;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bundle name (version 2 only; empty for legacy archives).</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Names of bundles this bundle depends on (version 2 only).</summary>
    public IReadOnlyList<string> Dependencies { get; private set; } = Array.Empty<string>();

    public IReadOnlyCollection<string> Paths => _entries.Keys;

    public static AssetBundle? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var bundle = new AssetBundle();
        try
        {
            bundle._stream = File.OpenRead(path);
            using var reader = new BinaryReader(bundle._stream, Encoding.UTF8, true);

            string magic = new(reader.ReadChars(4));
            if (magic != Magic)
            {
                throw new Exception("Invalid bundle signature");
            }

            int version = reader.ReadInt32();
            if (version == Version1)
            {
                bundle.ReadV1(reader);
            }
            else if (version == Version2)
            {
                bundle.ReadV2(reader);
            }
            else
            {
                throw new Exception($"Unsupported version {version}");
            }

            return bundle;
        }
        catch (Exception ex)
        {
            Logger.Error($"[AssetBundle] Failed to load bundle '{path}': {ex.Message}");
            bundle.Dispose();
            return null;
        }
    }

    private void ReadV1(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > 1_000_000)
        {
            throw new Exception($"Invalid file count: {count}");
        }

        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadString();
            long offset = reader.ReadInt64();
            long size = reader.ReadInt64();

            if (size < 0)
            {
                throw new Exception($"Invalid size for asset '{key}'");
            }

            _entries[key] = new Entry(offset, size, string.Empty, CompressionNone);
        }
    }

    private void ReadV2(BinaryReader reader)
    {
        Name = reader.ReadString();

        int dependencyCount = reader.ReadInt32();
        if (dependencyCount is < 0 or > 1_000_000)
        {
            throw new Exception($"Invalid dependency count: {dependencyCount}");
        }

        string[] dependencies = new string[dependencyCount];
        for (int i = 0; i < dependencyCount; i++)
        {
            dependencies[i] = reader.ReadString();
        }

        Dependencies = dependencies;
        long indexStart = reader.ReadInt64();
        if (indexStart < 0 || indexStart > _stream!.Length)
        {
            throw new Exception($"Invalid index position: {indexStart}");
        }

        _stream.Seek(indexStart, SeekOrigin.Begin);

        int count = reader.ReadInt32();
        if (count is < 0 or > 1_000_000)
        {
            throw new Exception($"Invalid file count: {count}");
        }

        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadString();
            long offset = reader.ReadInt64();
            long size = reader.ReadInt64();
            string hash = reader.ReadString();
            byte compression = reader.ReadByte();

            if (size < 0 || offset < 0)
            {
                throw new Exception($"Invalid entry for asset '{key}'");
            }

            if (compression is not (CompressionNone or CompressionDeflate))
            {
                throw new Exception($"Unknown compression for asset '{key}': {compression}");
            }

            _entries[key] = new Entry(offset, size, hash, compression);
        }
    }

    /// <summary>Writes a legacy version 1 archive holding every file under <paramref name="rootDirectory"/>.</summary>
    public static void Create(string outputPath, string rootDirectory)
    {
        string absoluteOutputPath = Path.GetFullPath(outputPath);

        using var stream = File.Create(outputPath);
        using var writer = new BinaryWriter(stream, Encoding.UTF8);

        List<string> files = Directory.GetFiles(rootDirectory, "*", SearchOption.AllDirectories)
            .Where(f =>
            {
                string absPath = Path.GetFullPath(f);
                string fileName = Path.GetFileName(f);

                if (string.Equals(absPath, absoluteOutputPath, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (fileName.Equals("project.yaml", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                    f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                    f.Contains(".git"))
                {
                    return false;
                }

                return fileName != Path.GetFileName(outputPath);
            })
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        writer.Write(Magic.ToCharArray());
        writer.Write(Version1);
        writer.Write(files.Count);

        long indexStart = stream.Position;

        foreach (string file in files)
        {
            string relPath = Path.GetRelativePath(rootDirectory, file).Replace('\\', '/');
            writer.Write(relPath);
            writer.Write((long)0);
            writer.Write((long)0);
        }

        List<(long Offset, long Size)> entries = [];

        foreach (string file in files)
        {
            long offset = stream.Position;
            try
            {
                using var fs = File.OpenRead(file);
                fs.CopyTo(stream);
                entries.Add((offset, fs.Length));
            }
            catch (Exception ex)
            {
                Logger.Warning($"[AssetBundle] Failed to pack '{file}': {ex.Message}");
                entries.Add((offset, 0));
            }
        }

        long finalPosition = stream.Position;
        stream.Position = indexStart;

        for (int i = 0; i < files.Count; i++)
        {
            string relPath = Path.GetRelativePath(rootDirectory, files[i]).Replace('\\', '/');
            writer.Write(relPath);
            writer.Write(entries[i].Offset);
            writer.Write(entries[i].Size);
        }

        stream.Position = finalPosition;
    }

    /// <summary>
    /// Writes a version 2 content-addressable bundle with dependency metadata, per-entry hashes and
    /// Deflate compression for entries where it saves space.
    /// </summary>
    public static void CreateBundle(
        string outputPath,
        string name,
        IReadOnlyList<string> dependencies,
        IReadOnlyDictionary<string, string> files)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(outputPath);
        using var writer = new BinaryWriter(stream, Encoding.UTF8);

        writer.Write(Magic.ToCharArray());
        writer.Write(Version2);
        writer.Write(name);
        writer.Write(dependencies.Count);

        foreach (string dependency in dependencies)
        {
            writer.Write(dependency);
        }

        long indexOffsetPosition = stream.Position;
        writer.Write(0L); // patched to indexStart below

        List<(string Key, long Offset, long Size, string Hash, byte Compression)> entries = [];

        foreach ((string key, string fullPath) in files.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            byte[] raw = File.ReadAllBytes(fullPath);
            string hash = Convert.ToHexString(SHA256.HashData(raw))[..16].ToLowerInvariant();

            byte[] payload = raw;
            byte compression = CompressionNone;
            if (raw.Length >= 256)
            {
                using var compressed = new MemoryStream();
                using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }

                byte[] candidate = compressed.ToArray();
                if (candidate.Length + 16 < raw.Length)
                {
                    payload = candidate;
                    compression = CompressionDeflate;
                }
            }

            long offset = stream.Position;
            stream.Write(payload, 0, payload.Length);
            entries.Add((key.Replace('\\', '/'), offset, payload.Length, hash, compression));
        }

        long indexStart = stream.Position;
        stream.Position = indexOffsetPosition;
        writer.Write(indexStart);
        stream.Position = indexStart;

        writer.Write(entries.Count);
        foreach ((string key, long offset, long size, string hash, byte compression) in entries)
        {
            writer.Write(key);
            writer.Write(offset);
            writer.Write(size);
            writer.Write(hash);
            writer.Write(compression);
        }
    }

    public bool HasFile(string path)
    {
        return _entries.ContainsKey(Normalize(path));
    }

    /// <summary>Finds the first entry whose path matches an extensionless <paramref name="path"/>.</summary>
    public string? FindPath(string path)
    {
        string normalized = Normalize(path) + ".";
        foreach (string key in _entries.Keys)
        {
            if (key.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }

    /// <summary>The content hash of an entry, or empty for legacy archives.</summary>
    public string GetEntryHash(string path)
    {
        return _entries.TryGetValue(Normalize(path), out Entry? entry) ? entry.Hash : string.Empty;
    }

    public Stream? Open(string path)
    {
        if (!_entries.TryGetValue(Normalize(path), out Entry? entry))
        {
            return null;
        }

        if (entry.Size > int.MaxValue)
        {
            Logger.Error($"[AssetBundle] Asset '{path}' is too large ({entry.Size} bytes) to load into memory.");
            return null;
        }

        byte[] data = new byte[(int)entry.Size];
        lock (_stream!)
        {
            _stream.Seek(entry.Offset, SeekOrigin.Begin);
            _stream.ReadExactly(data, 0, data.Length);
        }

        if (entry.Compression == CompressionNone)
        {
            return new MemoryStream(data, writable: false);
        }

        using var compressed = new MemoryStream(data, writable: false);
        using var deflate = new DeflateStream(compressed, CompressionMode.Decompress);
        using var output = new MemoryStream();
        deflate.CopyTo(output);
        return new MemoryStream(output.ToArray(), writable: false);
    }

    private static string Normalize(string path) => path.Replace('\\', '/');

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
        _entries.Clear();
        GC.SuppressFinalize(this);
    }
}
