using Overcore.Core.Logging;

namespace Overcore.Rendering;

/// <summary>
/// Writes a captured frame to disk, with the bookkeeping a capture needs and a renderer should not repeat: the
/// directory exists before the file is opened, the format matches the extension, and the image is a PNG whichever
/// backend produced it.
/// </summary>
/// <remarks>
/// Both backends save through here so that two snapshots of the same scene compare as files. The bytes differ,
/// since the encoders differ, but the format, the pixel order and the naming are the same, which is what makes a
/// folder of captures usable as a reference set.
/// </remarks>
public static class SnapshotWriter
{
    /// <summary>The extension every snapshot is written with, whatever the caller asked for.</summary>
    public const string Extension = ".png";

    /// <summary>
    /// Encodes <paramref name="rgba"/> as a PNG and writes it to <paramref name="path"/>, returning the path actually
    /// written.
    /// </summary>
    /// <param name="path">Where to write. The extension is replaced with <see cref="Extension"/>.</param>
    /// <param name="rgba">Four bytes per pixel, one row after another.</param>
    /// <param name="width">The image width in pixels. Positive.</param>
    /// <param name="height">The image height in pixels. Positive.</param>
    /// <param name="rowsBottomUp">Whether the first row of <paramref name="rgba"/> is the bottom of the image.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null, empty or whitespace.</exception>
    /// <exception cref="InvalidDataException">The buffer's length does not match the dimensions.</exception>
    /// <remarks>
    /// The extension is forced rather than trusted: the bytes are a PNG, and a PNG named <c>.bmp</c> is a file that
    /// opens in one viewer and not the next. The stem is kept, so a timestamp in the name survives.
    /// </remarks>
    public static string Save(string path, ReadOnlySpan<byte> rgba, int width, int height, bool rowsBottomUp = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string target = Path.ChangeExtension(path, Extension);
        string? directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(target, PngWriter.EncodeRgba8(rgba, width, height, flipVertically: rowsBottomUp));
        Logger.Info($"[Snapshot] Wrote {width}×{height} to '{target}'.");

        return target;
    }
}
