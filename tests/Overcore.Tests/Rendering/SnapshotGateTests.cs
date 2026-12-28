using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The rule that turns a capture comparison into a pass or a fail: the area allowance, the mean allowance, and the
/// measurements that one rule sees and the other cannot.
/// </summary>
public class SnapshotGateTests : IDisposable
{
    private const int Width = 64;
    private const int Height = 64;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"overcore-gate-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Solid(byte value) => Solid(Width, Height, value);

    private static byte[] Solid(int width, int height, byte value)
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

    /// <summary>Paints the first <paramref name="count"/> pixels white over a black frame.</summary>
    private static byte[] WithWhitePixels(int count)
    {
        byte[] pixels = Solid(0);
        for (int i = 0; i < count; i++)
        {
            pixels[(i * 4)] = 255;
            pixels[(i * 4) + 1] = 255;
            pixels[(i * 4) + 2] = 255;
        }

        return pixels;
    }

    [Fact]
    public void AnIdenticalCapturePasses()
    {
        SnapshotVerdict verdict = SnapshotGate.Judge(SnapshotDiff.Compare(Solid(40), Solid(40), Width, Height));

        verdict.Pass.Should().BeTrue();
        verdict.Reason.Should().Contain("64×64").And.Contain("0 of 4096 pixels", "the count is reported either way");
        verdict.ToString().Should().StartWith("pass: ");
    }

    [Fact]
    public void AStrayPixelIsBelowTheAreaAllowance()
    {
        // One pixel in 4096 is 0.02 %, a tenth of the tenth-of-a-percent allowance: a driver disagreeing about the last
        // bit of one corner is not a regression, and a rule that failed on it would be turned off within a week.
        ImageDiff diff = SnapshotDiff.Compare(Solid(0), WithWhitePixels(1), Width, Height);
        diff.Same.Should().BeFalse("the pixel did move");

        SnapshotGate.Judge(diff).Pass.Should().BeTrue();
    }

    [Fact]
    public void AMissingObjectFailsOnTheAreaRule()
    {
        // 1 % of the frame: ten times the allowance, the size of a culled object or a light that stopped drawing.
        ImageDiff diff = SnapshotDiff.Compare(Solid(0), WithWhitePixels(41), Width, Height);
        SnapshotVerdict verdict = SnapshotGate.Judge(diff);

        verdict.Pass.Should().BeFalse();
        verdict.Reason.Should().Contain("41 of 4096 pixels").And.Contain(
            "allowance", "the reason names the line it crossed, not only the number that crossed it");
        verdict.ToString().Should().StartWith("fail: ");
    }

    [Fact]
    public void AFrameOneCountBrighterEverywhereFailsOnTheMeanRule()
    {
        // No pixel moved past the tolerance, so the diff says the pictures are the same and the area rule sees nothing.
        // The mean moved a whole count, which is not quantisation — it is the same scene under a different tone curve.
        ImageDiff diff = SnapshotDiff.Compare(Solid(40), Solid(41), Width, Height);
        diff.Same.Should().BeTrue();
        diff.Differing.Should().Be(0);

        SnapshotVerdict verdict = SnapshotGate.Judge(diff);
        verdict.Pass.Should().BeFalse("a global shift is exactly what a per-pixel tolerance cannot see");
        verdict.Reason.Should().Contain("mean change is 1.00").And.Contain("shift everywhere");
    }

    [Fact]
    public void BothRulesAreReportedWhenBothTrip()
    {
        // A quarter of the frame gone and the rest a count brighter: two problems, and the reason names both rather
        // than the worse of the two, because fixing one would leave the build failing for the other.
        byte[] reference = Solid(40);
        byte[] moved = Solid(41);
        Array.Fill(moved, (byte)255, 0, Width * Height * 4 / 4);

        SnapshotVerdict verdict = SnapshotGate.Judge(SnapshotDiff.Compare(reference, moved, Width, Height));

        verdict.Pass.Should().BeFalse();
        verdict.Reason.Should().Contain("pixels moved").And.Contain("mean change is");
        verdict.Reason.Split(';').Should().HaveCount(2);
    }

    [Fact]
    public void AThresholdOfZeroToleratesNothingAndAWholeOneToleratesEverything()
    {
        ImageDiff diff = SnapshotDiff.Compare(Solid(0), WithWhitePixels(1), Width, Height);

        SnapshotGate.Judge(diff, SnapshotThresholds.Default with { MaxFraction = 0d }).Pass
            .Should().BeFalse("zero allowance means one pixel is one too many");

        SnapshotGate.Judge(diff, new SnapshotThresholds(MaxFraction: 1d, MaxMeanDelta: 255d)).Pass
            .Should().BeTrue("a caller may deliberately ask whether anything at all changed");
    }

    [Fact]
    public void TheToleranceIsPartOfTheThreshold()
    {
        // The same pair of captures, compared at two tolerances: a delta of 4 is a change at 2 and noise at 8. A rule
        // that let its tolerance come from somewhere else would be judging a different comparison.
        byte[] first = Solid(100);
        byte[] second = Solid(104);

        SnapshotThresholds strict = SnapshotThresholds.Default with { MaxFraction = 0d, MaxMeanDelta = 0d };
        SnapshotThresholds loose = strict with { Tolerance = 8, MaxMeanDelta = 4.5d };

        SnapshotGate.Judge(
                SnapshotDiff.Compare(first, second, Width, Height, strict.Tolerance), strict)
            .Pass.Should().BeFalse();
        SnapshotGate.Judge(
                SnapshotDiff.Compare(first, second, Width, Height, loose.Tolerance), loose)
            .Pass.Should().BeTrue();
    }

    [Fact]
    public void ThresholdsThatCannotMeanAnythingAreRefused()
    {
        ImageDiff diff = SnapshotDiff.Compare(Solid(0), Solid(0), Width, Height);

        ((Action)(() => SnapshotGate.Judge(diff, new SnapshotThresholds(MaxFraction: -0.1d))))
            .Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxFraction");
        ((Action)(() => SnapshotGate.Judge(diff, new SnapshotThresholds(MaxFraction: 1.5d))))
            .Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxFraction");
        ((Action)(() => SnapshotGate.Judge(diff, new SnapshotThresholds(MaxMeanDelta: -1d))))
            .Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxMeanDelta");
    }

    [Fact]
    public void TwoFilesAreJudgedInOneCall()
    {
        Directory.CreateDirectory(_root);
        string reference = SnapshotWriter.Save(
            Path.Combine(_root, "reference"), Solid(20), Width, Height, rowsBottomUp: false);
        string same = SnapshotWriter.Save(
            Path.Combine(_root, "same"), Solid(20), Width, Height, rowsBottomUp: false);
        string gone = SnapshotWriter.Save(
            Path.Combine(_root, "gone"), WithWhitePixels(400), Width, Height, rowsBottomUp: false);

        SnapshotVerdict passing = SnapshotGate.JudgeFiles(reference, same);
        passing.Pass.Should().BeTrue();
        passing.Diff.Width.Should().Be(Width);

        SnapshotGate.JudgeFiles(reference, gone).Pass.Should().BeFalse();
    }

    [Fact]
    public void AFileThatIsNotThereIsAnErrorRatherThanAVerdict()
    {
        Directory.CreateDirectory(_root);
        string reference = SnapshotWriter.Save(
            Path.Combine(_root, "reference"), Solid(20), Width, Height, rowsBottomUp: false);

        ((Action)(() => SnapshotGate.JudgeFiles(reference, Path.Combine(_root, "missing.png"))))
            .Should().Throw<FileNotFoundException>("a lost baseline must not read as a pass");
    }

    [Fact]
    public void TheDefaultsAreTheThresholdsTheDocsName()
    {
        SnapshotThresholds limits = SnapshotThresholds.Default;

        limits.MaxFraction.Should().Be(0.001d, "a tenth of a percent of the frame");
        limits.MaxMeanDelta.Should().Be(0.25d, "a quarter of a count");
        limits.Tolerance.Should().Be(SnapshotDiff.DefaultTolerance);
        default(SnapshotThresholds).MaxFraction.Should().Be(
            0d, "a zero value is an allowance of nothing, so callers pass Default rather than default");
    }
}
