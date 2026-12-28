namespace Overcore.Rendering;

/// <summary>
/// Where the line between "the same picture" and "a regression" is drawn.
/// </summary>
/// <remarks>
/// Two numbers rather than one, because a capture can regress in two ways that a single threshold misses. A missing
/// light, a culled object or a shader that stopped sampling its texture moves a <em>few</em> pixels a long way, and
/// <see cref="MaxFraction"/> is the allowance for that. An exposure or tone curve that shifted moves <em>every</em>
/// pixel a little, which no per-pixel tolerance can see, and <see cref="MaxMeanDelta"/> is the allowance for that.
/// </remarks>
/// <param name="MaxFraction">Share of the frame allowed to differ, from zero to one. A tenth of a percent is the
/// default, so a stray pixel or two does not fail a build while a missing object does.</param>
/// <param name="MaxMeanDelta">Mean per-pixel change allowed across the whole frame, in 0–255. A quarter of a count by
/// default: below that is quantisation, above it is a picture that got lighter or darker everywhere.</param>
/// <param name="Tolerance">How far a channel may move and still count as the same pixel; see
/// <see cref="SnapshotDiff.DefaultTolerance"/>. It is part of the threshold because a capture compared at a different
/// tolerance is a different comparison.</param>
public readonly record struct SnapshotThresholds(
    double MaxFraction = 0.001,
    double MaxMeanDelta = 0.25,
    byte Tolerance = SnapshotDiff.DefaultTolerance)
{
    /// <summary>The thresholds a build should use: a tenth of a percent of the frame, a quarter of a count of mean.</summary>
    /// <remarks>
    /// Written out rather than <c>new()</c>, because <c>new</c> on a struct takes the implicit parameterless constructor
    /// and zero-initialises every field — the optional defaults above only apply to a call that passes arguments. A
    /// <c>default(SnapshotThresholds)</c> is therefore an allowance of nothing: it fails on a single moved pixel, which
    /// is occasionally what a caller wants and never what one means by accident.
    /// </remarks>
    public static SnapshotThresholds Default { get; } = new(MaxFraction: 0.001d, MaxMeanDelta: 0.25d);

    /// <summary>Whether these thresholds are usable, so a caller can tell which one it got wrong.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A threshold is negative or a fraction is past one.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxFraction, 1d);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxMeanDelta);
    }
}

/// <summary>What a comparison came to, and the one sentence saying why.</summary>
/// <param name="Pass">Whether the capture is the same picture as its reference, within the thresholds.</param>
/// <param name="Reason">Every rule that tripped, or what the pass was measured against. Never empty.</param>
/// <param name="Diff">The comparison the verdict was reached from, for a log that wants the numbers.</param>
public readonly record struct SnapshotVerdict(bool Pass, string Reason, ImageDiff Diff)
{
    public override string ToString() => $"{(Pass ? "pass" : "fail")}: {Reason}";
}

/// <summary>
/// Turns a <see cref="SnapshotDiff"/> into the yes-or-no a job can fail on.
/// </summary>
/// <remarks>
/// <para>
/// A comparison answers a measurement — how many pixels moved and by how much — and a build needs a decision. This is
/// that decision, in one place and with the thresholds named, so the rule is a thing a reader can argue with instead of
/// a magic number inside a workflow file. Two rules are checked and both are reported when both trip, because a capture
/// that moved its area <em>and</em> shifted its exposure is two problems rather than the worse of the two.
/// </para>
/// <para>
/// The mean rule is the interesting one. A per-pixel tolerance is blind to a capture that got one count brighter
/// everywhere: no pixel moved past the tolerance, so <see cref="ImageDiff.Same"/> is true and the area rule sees zero.
/// The mean still moved by a count, which is not quantisation — it is the same picture under a different tone curve —
/// and that is a regression worth failing on.
/// </para>
/// </remarks>
public static class SnapshotGate
{
    /// <summary>Judges a comparison against the default thresholds.</summary>
    /// <param name="diff">What the comparison found.</param>
    public static SnapshotVerdict Judge(in ImageDiff diff) => Judge(diff, SnapshotThresholds.Default);

    /// <summary>Judges a comparison against thresholds of the caller's choosing.</summary>
    /// <param name="diff">What the comparison found.</param>
    /// <param name="thresholds">Where the line is drawn.</param>
    /// <exception cref="ArgumentOutOfRangeException">The thresholds are not usable.</exception>
    public static SnapshotVerdict Judge(in ImageDiff diff, SnapshotThresholds thresholds)
    {
        thresholds.Validate();

        List<string> failures = [];
        if (diff.Fraction > thresholds.MaxFraction)
        {
            failures.Add(
                $"{diff.Differing} of {diff.Pixels} pixels moved ({diff.Fraction:P1}), over the " +
                $"{thresholds.MaxFraction:P1} allowance");
        }

        if (diff.MeanDelta > thresholds.MaxMeanDelta)
        {
            failures.Add(
                $"the mean change is {diff.MeanDelta:F2} over the whole frame, past the {thresholds.MaxMeanDelta:F2} " +
                "allowance — a shift everywhere rather than a corner");
        }

        return failures.Count > 0
            ? new SnapshotVerdict(false, string.Join("; ", failures), diff)
            : new SnapshotVerdict(
                true,
                $"{diff.Width}×{diff.Height} within tolerance: {diff.Differing} of {diff.Pixels} pixels moved " +
                $"({diff.Fraction:P1}), mean {diff.MeanDelta:F2}",
                diff);
    }

    /// <summary>Compares two PNG captures and judges the answer in one call — what a job does with a baseline.</summary>
    /// <param name="referencePath">The capture kept as the reference.</param>
    /// <param name="candidatePath">The capture this build drew.</param>
    /// <param name="thresholds">Where the line is drawn; <see cref="SnapshotThresholds.Default"/> when null.</param>
    /// <exception cref="FileNotFoundException">Either capture could not be read as an image.</exception>
    /// <exception cref="InvalidDataException">The two captures are not the same size.</exception>
    public static SnapshotVerdict JudgeFiles(
        string referencePath, string candidatePath, SnapshotThresholds? thresholds = null)
    {
        SnapshotThresholds limits = thresholds ?? SnapshotThresholds.Default;
        limits.Validate();

        ImageDiff diff = SnapshotDiff.CompareFiles(referencePath, candidatePath, limits.Tolerance);
        return Judge(diff, limits);
    }
}
