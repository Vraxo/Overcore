using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>
/// A directory of reference captures, and the three things a reference-image loop does with one: check a capture
/// against it, look at what moved, and accept the new picture.
/// </summary>
/// <remarks>
/// <para>
/// The convention is a directory of PNGs named after the view they capture — <c>baseline/main-view.png</c> — plus, when a
/// comparison fails, a <c>.diff.png</c> beside it painted by <see cref="SnapshotDiff.Highlight"/>. That is all of it:
/// no database, no hashes, no metadata. A reference image is a file a person can open, diff in review and replace with
/// <see cref="Approve"/>, and a store that needs a tool to read is a store whose baselines nobody looks at.
/// </para>
/// <para>
/// <see cref="Check"/> on a missing baseline throws rather than passing, because a job whose first run is green because
/// nothing was ever recorded is worse than no job. Approving is a deliberate act with a name attached to it, and the
/// failure path is deliberate too: <see cref="Report"/> writes the highlight beside the baseline, so the picture that
/// explains a red build is in the same place as the picture it disagreed with.
/// </para>
/// <para>
/// A baseline is fixed in size. Approving a capture of a different resolution is refused — that is a camera or a window
/// change, and a reference that quietly resized itself compares nothing. Deleting the old baseline is how a resolution
/// change is agreed to, which is why the message says so.
/// </para>
/// </remarks>
public sealed class SnapshotBaseline
{
    /// <summary>The extension a baseline is kept in.</summary>
    public const string Extension = SnapshotWriter.Extension;

    /// <summary>What is appended to a baseline's name for the picture of what moved.</summary>
    public const string ReportSuffix = ".diff";

    /// <summary>Makes a store out of a directory, which does not have to exist yet.</summary>
    /// <param name="directory">Where the baselines live, relative to the working directory or absolute.</param>
    /// <param name="thresholds">Where the line is drawn; <see cref="SnapshotThresholds.Default"/> when null.</param>
    /// <exception cref="ArgumentException">The directory is empty or whitespace.</exception>
    public SnapshotBaseline(string directory, SnapshotThresholds? thresholds = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = Path.GetFullPath(directory);
        Thresholds = thresholds ?? SnapshotThresholds.Default;
        Thresholds.Validate();
    }

    /// <summary>Where the baselines are, as an absolute path.</summary>
    public string Directory { get; }

    /// <summary>The thresholds a check is judged against.</summary>
    public SnapshotThresholds Thresholds { get; }

    /// <summary>The path a view's baseline lives at, whether or not it is there.</summary>
    /// <param name="name">One file name, without the extension: <c>main-view</c>, not <c>views/main-view.png</c>.</param>
    /// <exception cref="ArgumentException">The name is empty, a path, or not a usable file name.</exception>
    public string Reference(string name) => Path.Combine(Directory, $"{FileName(name)}{Extension}");

    /// <summary>The path the highlight of a failed check is written to.</summary>
    /// <param name="name">The same name <see cref="Reference"/> takes.</param>
    public string ReportPath(string name) =>
        Path.Combine(Directory, $"{FileName(name)}{ReportSuffix}{Extension}");

    /// <summary>Whether a view has a baseline to be checked against.</summary>
    /// <param name="name">The view's name.</param>
    public bool IsApproved(string name) => File.Exists(Reference(name));

    /// <summary>Compares a capture against its baseline and judges it.</summary>
    /// <param name="name">The view's name.</param>
    /// <param name="candidatePath">The capture this build drew.</param>
    /// <exception cref="FileNotFoundException">There is no baseline for that name, or the capture is not an image.</exception>
    /// <exception cref="InvalidDataException">The capture and the baseline are not the same size.</exception>
    public SnapshotVerdict Check(string name, string candidatePath)
    {
        string reference = Reference(name);
        if (!File.Exists(reference))
        {
            throw new FileNotFoundException(Missing(name, reference), reference);
        }

        return SnapshotGate.JudgeFiles(reference, candidatePath, Thresholds);
    }

    /// <summary>Writes the picture of what moved beside the baseline, for a person looking at a red build.</summary>
    /// <param name="name">The view's name.</param>
    /// <param name="candidatePath">The capture this build drew.</param>
    /// <returns>The path of the highlight, which <see cref="SnapshotWriter.Save"/> gives the extension it forces.</returns>
    /// <exception cref="FileNotFoundException">There is no baseline for that name, or a file is not an image.</exception>
    /// <exception cref="InvalidDataException">The capture and the baseline are not the same size.</exception>
    public string Report(string name, string candidatePath)
    {
        string reference = Reference(name);
        if (!File.Exists(reference))
        {
            throw new FileNotFoundException(Missing(name, reference), reference);
        }

        ImageData expected = Read(reference);
        ImageData actual = Read(candidatePath);
        Guard(expected, reference, actual, candidatePath);

        byte[] highlight = SnapshotDiff.Highlight(expected.Data, actual.Data, expected.Width, expected.Height);
        return SnapshotWriter.Save(
            ReportPath(name), highlight, expected.Width, expected.Height, rowsBottomUp: false);
    }

    /// <summary>Accepts a capture as the new baseline, and removes any highlight of the disagreement it settles.</summary>
    /// <param name="name">The view's name.</param>
    /// <param name="candidatePath">The capture being accepted.</param>
    /// <returns>The path of the new baseline.</returns>
    /// <exception cref="FileNotFoundException">The capture is not an image.</exception>
    /// <exception cref="InvalidDataException">The capture is a different size from the baseline it would replace.</exception>
    public string Approve(string name, string candidatePath)
    {
        string reference = Reference(name);
        ImageData candidate = Read(candidatePath);

        if (File.Exists(reference))
        {
            ImageData existing = Read(reference);
            Guard(existing, reference, candidate, candidatePath);
        }

        System.IO.Directory.CreateDirectory(Directory);
        File.Copy(candidatePath, reference, overwrite: true);

        // A highlight left beside a freshly approved baseline is a picture of a disagreement that no longer exists.
        string report = ReportPath(name);
        if (File.Exists(report))
        {
            File.Delete(report);
        }

        return reference;
    }

    private static void Guard(in ImageData expected, string expectedPath, in ImageData actual, string actualPath)
    {
        if (expected.Width != actual.Width || expected.Height != actual.Height)
        {
            throw new InvalidDataException(
                $"'{expectedPath}' is {expected.Width}×{expected.Height} and '{actualPath}' is {actual.Width}×" +
                $"{actual.Height}. A baseline at a new size is a decision rather than a diff: delete the old one to " +
                "take a capture at a new resolution.");
        }
    }

    private static string Missing(string name, string reference) =>
        $"There is no baseline for '{name}' at '{reference}', so there is nothing to compare against. If this capture " +
        "is right, approve it — a check that passed because nothing was ever recorded is worse than no check.";

    private static ImageData Read(string path)
    {
        ImageData? image = ImageLoader.LoadFromFile(path, flipVertical: false);
        if (image is null || image.Value.Data is null)
        {
            throw new FileNotFoundException($"'{path}' is not an image this engine can read.", path);
        }

        return image.Value;
    }

    private static string FileName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        bool path =
            name.StartsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains(Path.DirectorySeparatorChar) ||
            name.Contains(Path.AltDirectorySeparatorChar);

        return path
            ? throw new ArgumentException(
                $"A baseline name is one file name, not a path: '{name}'.", name)
            : name;
    }
}
