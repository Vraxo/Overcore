using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// A run of captures compared against a store at once: which matched, which differs, which was never approved, and the
/// one line a log gets out of it.
/// </summary>
public class SnapshotSurveyTests : IDisposable
{
    private const int Width = 32;
    private const int Height = 32;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"overcore-survey-{Guid.NewGuid():N}");

    private string Store => Path.Combine(_root, "baseline");

    private string Captures => Path.Combine(_root, "captures");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Solid(byte value, int width = Width, int height = Height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            pixels[(i * 4)] = value;
            pixels[(i * 4) + 1] = value;
            pixels[(i * 4) + 2] = value;
            pixels[(i * 4) + 3] = 255;
        }

        return pixels;
    }

    private string Write(string directory, string name, byte[] pixels, int width = Width, int height = Height)
    {
        Directory.CreateDirectory(directory);
        return SnapshotWriter.Save(Path.Combine(directory, name), pixels, width, height, rowsBottomUp: false);
    }

    /// <summary>Stores a baseline for a name, by capturing it into the store's directory and approving it.</summary>
    private string Baseline(string name, byte[] pixels)
    {
        SnapshotBaseline store = new(Store);
        return store.Approve(name, Write(_root, $"{name}-reference", pixels));
    }

    [Fact]
    public void AVarietyOfCapturesComesBackWithAVarietyOfStatuses()
    {
        Baseline("harbour", Solid(10));
        Baseline("market", Solid(20));

        Write(Captures, "harbour", Solid(10));
        Write(Captures, "market", Solid(200));
        Write(Captures, "new-view", Solid(30));
        Write(Captures, "wrong-size", Solid(30, width: 8, height: 8), width: 8, height: 8);

        SnapshotBaseline store = new(Store);
        store.Approve("wrong-size", Write(_root, "wrong-size-reference", Solid(30)));

        IReadOnlyList<SnapshotCheck> checks = SnapshotSurvey.Check(store, Captures);

        checks.Select(check => check.Name).Should().Equal("harbour", "market", "new-view", "wrong-size");
        checks.Select(check => check.Status).Should().Equal(
            SnapshotStatus.Pass,
            SnapshotStatus.Fail,
            SnapshotStatus.Unapproved,
            SnapshotStatus.Error);

        checks[0].Diff.Should().NotBeNull();
        checks[0].Reason.Should().Contain("pixels moved");
        checks[1].Diff.GetValueOrDefault().Differing.Should().Be(Width * Height);
        checks[2].Diff.Should().BeNull();
        checks[2].Reason.Should().Contain("No baseline");
        checks[3].Reason.Should().Contain("different sizes", "the refusal to compare is reported, not thrown");
        checks.Count(check => check.Matched).Should().Be(1);
    }

    [Fact]
    public void CapturesAreReadInOrderAndHighlightsAreNotCaptures()
    {
        Baseline("alpha", Solid(5));
        Baseline("beta", Solid(6));

        Write(Captures, "beta", Solid(6));
        Write(Captures, "alpha", Solid(5));

        // A highlight that ended up in the capture directory is a picture of a disagreement, not a view.
        Write(Captures, "alpha.diff", Solid(99));

        SnapshotSurvey.Check(new SnapshotBaseline(Store), Captures)
            .Select(check => check.Name)
            .Should().Equal("alpha", "beta");
    }

    [Fact]
    public void ADirectoryThatIsNotThereIsAMistakeRatherThanASurveyOfNothing()
    {
        ((Action)(() => SnapshotSurvey.Check(new SnapshotBaseline(Store), Captures)))
            .Should().Throw<DirectoryNotFoundException>().WithMessage("*nothing to survey*");
    }

    [Fact]
    public void ApprovingASurveyTakesEveryCaptureAndProvesItself()
    {
        Write(Captures, "harbour", Solid(10));
        Write(Captures, "market", Solid(20));

        SnapshotBaseline store = new(Store);
        SnapshotSurvey.Approve(store, Captures).Should().HaveCount(2);
        store.IsApproved("harbour").Should().BeTrue();
        store.IsApproved("market").Should().BeTrue();

        SnapshotSurvey.Check(store, Captures).Should().OnlyContain(check => check.Matched);
    }

    [Fact]
    public void TheSummaryNamesOnlyWhatDidNotMatch()
    {
        Baseline("harbour", Solid(10));
        Baseline("market", Solid(20));
        Write(Captures, "harbour", Solid(10));
        Write(Captures, "market", Solid(200));
        Write(Captures, "new-view", Solid(30));
        Write(Captures, "broken", Solid(30, width: 8, height: 8), width: 8, height: 8);

        SnapshotBaseline store = new(Store);
        store.Approve("broken", Write(_root, "broken-reference", Solid(30)));

        string summary = SnapshotSurvey.Describe(SnapshotSurvey.Check(store, Captures));

        // Ordinal order, which puts "broken" first: the summary reads in the order the survey read the captures.
        summary.Should().Be(
            "1 of 4 captures match the baseline — broken (could not compare), market (differs), " +
            "new-view (no baseline)");
    }

    [Fact]
    public void ASurveyWhereEverythingMatchesSaysSo()
    {
        Baseline("harbour", Solid(10));
        Write(Captures, "harbour", Solid(10));

        SnapshotSurvey.Describe(SnapshotSurvey.Check(new SnapshotBaseline(Store), Captures))
            .Should().Be("All 1 captures match the baseline");
    }

    [Fact]
    public void AnEmptyDirectoryIsSaidInWordsRatherThanCounted()
    {
        Directory.CreateDirectory(Captures);

        SnapshotSurvey.Describe(SnapshotSurvey.Check(new SnapshotBaseline(Store), Captures))
            .Should().Be("No captures to compare");
    }
}
