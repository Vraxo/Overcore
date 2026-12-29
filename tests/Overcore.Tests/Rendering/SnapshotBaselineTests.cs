using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The directory of reference captures: what a check does when there is no baseline, when there is one, and when a
/// person decides the new picture is the right one.
/// </summary>
public class SnapshotBaselineTests : IDisposable
{
    // 64×64 so that a single stray pixel is a fortieth of a percent of the frame — below the allowance, which is the
    // case the store has to pass rather than the one it has to fail.
    private const int Width = 64;
    private const int Height = 64;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"overcore-baseline-{Guid.NewGuid():N}");

    private string Store => Path.Combine(_root, "baseline");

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

    private string Capture(string name, byte[] pixels, int width = Width, int height = Height)
    {
        Directory.CreateDirectory(_root);
        return SnapshotWriter.Save(
            Path.Combine(_root, name), pixels, width, height, rowsBottomUp: false);
    }

    [Fact]
    public void ANameIsOneFileNameAndNotAPath()
    {
        SnapshotBaseline store = new(Store);

        store.Reference("main-view").Should().Be(Path.Combine(store.Directory, "main-view.png"));
        store.Reference("main-view").Should().NotBe(store.ReportPath("main-view"));

        ((Action)(() => store.Reference("../escape")))
            .Should().Throw<ArgumentException>().WithMessage("*one file name, not a path*");
        ((Action)(() => store.Reference(string.Empty))).Should().Throw<ArgumentException>();
        ((Action)(() => store.Reference(".hidden")))
            .Should().Throw<ArgumentException>("a name that starts with a dot is a path trick, not a view");
    }

    [Fact]
    public void WhereTheStoreIsDoesNotHaveToExistYet()
    {
        SnapshotBaseline store = new(Store);

        store.IsApproved("main-view").Should().BeFalse();
        Directory.Exists(store.Directory).Should().BeFalse("nothing has been approved, so nothing has been written");
        store.Thresholds.Should().Be(SnapshotThresholds.Default);
    }

    [Fact]
    public void ACheckWithNoBaselineRefusesRatherThanPassing()
    {
        SnapshotBaseline store = new(Store);
        string capture = Capture("frame.png", Solid(10));

        ((Action)(() => store.Check("main-view", capture)))
            .Should().Throw<FileNotFoundException>()
            .WithMessage("*nothing to compare against*")
            .Which.FileName.Should().Be(store.Reference("main-view"));
    }

    [Fact]
    public void ApprovingMakesTheCaptureTheBaseline()
    {
        SnapshotBaseline store = new(Store);
        string capture = Capture("frame.png", Solid(10));

        string baseline = store.Approve("main-view", capture);

        baseline.Should().Be(store.Reference("main-view"));
        File.ReadAllBytes(baseline).Should().Equal(File.ReadAllBytes(capture));
        store.IsApproved("main-view").Should().BeTrue();
        store.Check("main-view", capture).Pass.Should().BeTrue("a capture checked against itself is the same picture");
    }

    [Fact]
    public void AChangedCaptureFailsAndItsHighlightLandsBesideTheBaseline()
    {
        SnapshotBaseline store = new(Store);
        store.Approve("main-view", Capture("reference.png", Solid(10)));

        // Half the frame gone: past the tenth of a percent allowance by a wide margin.
        byte[] moved = Solid(10);
        Array.Fill(moved, (byte)250, 0, Width * Height * 4 / 2);
        string changed = Capture("changed.png", moved);

        SnapshotVerdict verdict = store.Check("main-view", changed);
        verdict.Pass.Should().BeFalse();
        verdict.Reason.Should().Contain("pixels moved");

        string report = store.Report("main-view", changed);
        report.Should().Be(store.ReportPath("main-view"), "the highlight sits beside its baseline");
        File.ReadAllBytes(report).Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void AStrayPixelPassesACheckAgainstABaseline()
    {
        SnapshotBaseline store = new(Store);
        store.Approve("main-view", Capture("reference.png", Solid(10)));

        byte[] one = Solid(10);
        one[0] = 255;

        store.Check("main-view", Capture("one.png", one)).Pass.Should().BeTrue();
    }

    [Fact]
    public void ApprovingRemovesTheHighlightItSettles()
    {
        SnapshotBaseline store = new(Store);
        store.Approve("main-view", Capture("reference.png", Solid(10)));

        byte[] moved = Solid(10);
        Array.Fill(moved, (byte)250, 0, Width * Height * 4 / 2);
        string changed = Capture("changed.png", moved);
        File.Exists(store.Report("main-view", changed)).Should().BeTrue();

        store.Approve("main-view", changed);

        File.Exists(store.ReportPath("main-view"))
            .Should().BeFalse("a highlight left beside a fresh baseline is a picture of a disagreement that is over");
        store.Check("main-view", changed).Pass.Should().BeTrue();
    }

    [Fact]
    public void ABaselineAtANewSizeIsADecisionRatherThanADiff()
    {
        SnapshotBaseline store = new(Store);
        store.Approve("main-view", Capture("reference.png", Solid(10)));

        string resized = Capture("resized.png", Solid(10, width: 4, height: 4), width: 4, height: 4);

        ((Action)(() => store.Approve("main-view", resized)))
            .Should().Throw<InvalidDataException>().WithMessage("*delete the old one*");
        ((Action)(() => store.Check("main-view", resized))).Should().Throw<InvalidDataException>();
        ((Action)(() => store.Report("main-view", resized))).Should().Throw<InvalidDataException>();

        store.Check("main-view", Capture("reference.png", Solid(10))).Pass.Should().BeTrue("the refusal changed nothing");
    }

    [Fact]
    public void ACaptureThatIsNotAnImageIsNotSilentlyApproved()
    {
        SnapshotBaseline store = new(Store);
        Directory.CreateDirectory(_root);
        string notAnImage = Path.Combine(_root, "notes.png");
        File.WriteAllText(notAnImage, "this is not a png");

        ((Action)(() => store.Approve("main-view", notAnImage))).Should().Throw<FileNotFoundException>();
        store.IsApproved("main-view").Should().BeFalse();
    }

    [Fact]
    public void TheThresholdsAreTheStoresOwn()
    {
        SnapshotBaseline store = new(Store, new SnapshotThresholds(MaxFraction: 0d, MaxMeanDelta: 0d));
        store.Approve("main-view", Capture("reference.png", Solid(10)));

        byte[] one = Solid(10);
        one[0] = 255;

        store.Check("main-view", Capture("one.png", one)).Pass
            .Should().BeFalse("this store allows nothing, so one moved pixel is one too many");
    }
}
