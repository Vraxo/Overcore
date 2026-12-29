namespace Overcore.Rendering;

/// <summary>What a survey found out about one capture.</summary>
public enum SnapshotStatus
{
    /// <summary>It is the same picture as its baseline, within the thresholds.</summary>
    Pass,

    /// <summary>It differs past the thresholds; <see cref="SnapshotCheck.Diff"/> says by how much.</summary>
    Fail,

    /// <summary>The store has no baseline under that name, so there is nothing to compare against.</summary>
    Unapproved,

    /// <summary>It could not be compared at all — a different size, or a file that is not an image.</summary>
    Error
}

/// <summary>One capture's place in a survey: what it was compared against, and how it came out.</summary>
/// <param name="Name">The view's name, which is its baseline's name and its file's name without the extension.</param>
/// <param name="CapturePath">The capture this build drew.</param>
/// <param name="Status">Whether it matched, failed, had no baseline, or could not be read.</param>
/// <param name="Diff">What the comparison found, when there was one to make.</param>
/// <param name="Reason">One line for a log: the verdict's reason, the missing name, or why it could not be compared.</param>
public readonly record struct SnapshotCheck(
    string Name, string CapturePath, SnapshotStatus Status, ImageDiff? Diff, string Reason)
{
    /// <summary>Whether this capture matched its baseline.</summary>
    public bool Matched => Status == SnapshotStatus.Pass;
}

/// <summary>
/// Compares a whole directory of captures against a <see cref="SnapshotBaseline"/> at once — what a run of a template's
/// views produces, and what a person reads once rather than five times.
/// </summary>
/// <remarks>
/// <para>
/// A survey is a report, not a decision procedure: it does not throw on a capture with no baseline, because a new view
/// is an ordinary thing and a survey of five views that aborts on the sixth is a survey nobody finishes. Each name comes
/// back with a status instead, and a capture that could not be compared at all — a different size, a file that is not an
/// image — is one <see cref="SnapshotStatus.Error"/> rather than the end of the run.
/// </para>
/// <para>
/// Captures are read in ordinal order by name so two surveys of one directory read the same way, and the store's own
/// <c>.diff.png</c> highlights are skipped: they are pictures of disagreements, not captures of views.
/// </para>
/// </remarks>
public static class SnapshotSurvey
{
    /// <summary>Compares every capture in a directory against the store.</summary>
    /// <param name="store">Where the baselines are.</param>
    /// <param name="captureDirectory">Where this run's captures were written.</param>
    /// <exception cref="DirectoryNotFoundException">There is no such capture directory, which is a mistake rather than a
    /// survey of nothing.</exception>
    public static IReadOnlyList<SnapshotCheck> Check(SnapshotBaseline store, string captureDirectory)
    {
        ArgumentNullException.ThrowIfNull(store);

        return [.. Captures(captureDirectory).Select(path => One(store, path))];
    }

    /// <summary>Accepts every capture in a directory as the new baseline for its name.</summary>
    /// <param name="store">Where the baselines live.</param>
    /// <param name="captureDirectory">Where this run's captures were written.</param>
    /// <returns>The names approved, in the order they were approved.</returns>
    /// <exception cref="DirectoryNotFoundException">There is no such capture directory.</exception>
    public static IReadOnlyList<string> Approve(SnapshotBaseline store, string captureDirectory)
    {
        ArgumentNullException.ThrowIfNull(store);

        List<string> approved = [];
        foreach (string path in Captures(captureDirectory))
        {
            approved.Add(store.Approve(Name(path), path));
        }

        return approved;
    }

    /// <summary>One line for a log: how many matched, and which did not.</summary>
    /// <param name="checks">What a survey found.</param>
    public static string Describe(IEnumerable<SnapshotCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);

        SnapshotCheck[] all = [.. checks];
        if (all.Length == 0)
        {
            return "No captures to compare";
        }

        int matched = all.Count(check => check.Matched);
        if (matched == all.Length)
        {
            return $"All {all.Length} captures match the baseline";
        }

        // Only the names, because the reason for a failure is worth a line of its own and a summary that repeated five
        // of them would be the log nobody reads twice.
        string missed = string.Join(
            ", ", all.Where(check => !check.Matched).Select(check => $"{check.Name} ({Word(check.Status)})"));

        return $"{matched} of {all.Length} captures match the baseline — {missed}";
    }

    private static SnapshotCheck One(SnapshotBaseline store, string path)
    {
        string name = Name(path);
        if (!store.IsApproved(name))
        {
            return new SnapshotCheck(name, path, SnapshotStatus.Unapproved, null, "No baseline under this name");
        }

        try
        {
            SnapshotVerdict verdict = store.Check(name, path);
            return new SnapshotCheck(
                name,
                path,
                verdict.Pass ? SnapshotStatus.Pass : SnapshotStatus.Fail,
                verdict.Diff,
                verdict.Reason);
        }
        catch (Exception exception) when (exception is InvalidDataException or FileNotFoundException)
        {
            return new SnapshotCheck(name, path, SnapshotStatus.Error, null, exception.Message);
        }
    }

    private static IEnumerable<string> Captures(string captureDirectory)
    {
        if (!Directory.Exists(captureDirectory))
        {
            throw new DirectoryNotFoundException(
                $"There is no capture directory at '{captureDirectory}', so there is nothing to survey.");
        }

        return Directory.EnumerateFiles(captureDirectory, $"*{SnapshotWriter.Extension}")
            .Where(path => !Path.GetFileNameWithoutExtension(path).EndsWith(
                SnapshotBaseline.ReportSuffix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal);
    }

    private static string Name(string path) => Path.GetFileNameWithoutExtension(path);

    private static string Word(SnapshotStatus status) => status switch
    {
        SnapshotStatus.Fail => "differs",
        SnapshotStatus.Unapproved => "no baseline",
        SnapshotStatus.Error => "could not compare",
        _ => "matches"
    };
}
