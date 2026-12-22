using Overcore.Core.Logging;
using Overcore.Utils;

namespace Overcore.Rendering;

/// <summary>A shader file as last read: <see cref="Version"/> changes whenever the file does.</summary>
public sealed record LoadedShader(CustomShaderSource Source, int Version);

/// <summary>
/// Reads project shader files and notices when they change, so an editor picks up a save without a restart.
/// Paths are project-relative (<c>shaders/grass.glsl</c>) and resolve like any other project file, from the asset
/// bundle of a built game or from disk.
/// </summary>
public static class CustomShaderLibrary
{
    public const string Extension = ".glsl";

    /// <summary>How long a loaded file is trusted before its timestamp is looked at again, in milliseconds.</summary>
    private const long RecheckInterval = 250;

    private sealed class Entry
    {
        public required LoadedShader Shader { get; set; }
        public DateTime Stamp { get; set; }
        public long NextCheck { get; set; }
    }

    private static readonly Dictionary<(string? Root, string Path), Entry> s_entries = [];
    private static int s_version;

    /// <summary>
    /// Whether a material names a shader at all. A half-typed path in an inspector field does not yet end in
    /// <c>.glsl</c>, so it draws with the standard shading rather than as a missing file.
    /// </summary>
    public static bool IsShaderPath(string? path) =>
        path is not null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The shader at <paramref name="path"/>, or <see cref="CustomShaderSource.Error"/> when it cannot be read.</summary>
    public static LoadedShader Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        // Looked up per draw, so the key allocates nothing.
        (string?, string) key = (ProjectFiles.ProjectRoot, path);
        long now = Environment.TickCount64;

        if (s_entries.TryGetValue(key, out Entry? entry) && now < entry.NextCheck)
        {
            return entry.Shader;
        }

        DateTime stamp = TimeStamp(path);
        if (entry is not null && entry.Stamp == stamp)
        {
            entry.NextCheck = now + RecheckInterval;
            return entry.Shader;
        }

        LoadedShader shader = new(Read(path), ++s_version);
        s_entries[key] = new Entry { Shader = shader, Stamp = stamp, NextCheck = now + RecheckInterval };
        return shader;
    }

    /// <summary>Forgets every loaded file, so the next <see cref="Load"/> reads it again.</summary>
    public static void Clear() => s_entries.Clear();

    private static DateTime TimeStamp(string path)
    {
        // A file that lives only in the bundle has no timestamp, and never changes while the game runs.
        string? file = ProjectFiles.Find(path);
        return file is null ? DateTime.MinValue : File.GetLastWriteTimeUtc(file);
    }

    private static CustomShaderSource Read(string path)
    {
        try
        {
            using Stream? stream = ProjectFiles.Open(path);
            if (stream is null)
            {
                Logger.Error($"[Shader] '{path}' was not found.");
                return CustomShaderSource.Error;
            }

            using StreamReader reader = new(stream);
            return CustomShaderSource.Parse(reader.ReadToEnd());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Logger.Error($"[Shader] '{path}' could not be read: {exception.Message}");
            return CustomShaderSource.Error;
        }
    }
}
