using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Comparing captures: the number a reference-image job fails on, and the picture a person looks at. Two renders are
/// never byte-identical, so the tests are about where the line between noise and a change was drawn.
/// </summary>
public class SnapshotDiffTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"overcore-diff-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Solid(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            pixels[(i * 4)] = r;
            pixels[(i * 4) + 1] = g;
            pixels[(i * 4) + 2] = b;
            pixels[(i * 4) + 3] = a;
        }

        return pixels;
    }

    [Fact]
    public void IdenticalCapturesAreTheSamePicture()
    {
        byte[] pixels = Solid(4, 3, 10, 20, 30);

        ImageDiff diff = SnapshotDiff.Compare(pixels, pixels, 4, 3);

        diff.Same.Should().BeTrue();
        diff.Differing.Should().Be(0);
        diff.WorstDelta.Should().Be(0f);
        diff.MeanDelta.Should().Be(0f);
        diff.Pixels.Should().Be(12);
        SnapshotDiff.Describe(diff).Should().Contain("identical within tolerance");
    }

    [Fact]
    public void AChannelThatMovedWithinTheToleranceIsNoise()
    {
        byte[] reference = Solid(2, 2, 100, 100, 100);
        byte[] candidate = Solid(2, 2, 102, 100, 98);

        ImageDiff diff = SnapshotDiff.Compare(reference, candidate, 2, 2);

        diff.Same.Should().BeTrue("two counts of dither and a driver's last bit are the noise floor");
        diff.WorstDelta.Should().Be(2f);
        diff.MeanDelta.Should().Be(2f);
    }

    [Fact]
    public void OnePixelPastTheToleranceIsAChangeAndSaysWhere()
    {
        byte[] reference = Solid(4, 4, 0, 0, 0);
        byte[] candidate = Solid(4, 4, 0, 0, 0);

        // Pixel (2, 1) turns white; everything else is untouched.
        int at = (((1 * 4) + 2) * 4);
        candidate[at] = candidate[at + 1] = candidate[at + 2] = 255;

        ImageDiff diff = SnapshotDiff.Compare(reference, candidate, 4, 4);

        diff.Same.Should().BeFalse();
        diff.Differing.Should().Be(1);
        diff.WorstDelta.Should().Be(255f);
        diff.WorstX.Should().Be(2);
        diff.WorstY.Should().Be(1);
        diff.Fraction.Should().BeApproximately(1f / 16f, 1e-6f);
        diff.MeanDelta.Should().BeApproximately(255f / 16f, 1e-4f, "one pixel out of sixteen moved");
    }

    [Fact]
    public void TheToleranceIsPartOfTheComparison()
    {
        byte[] reference = Solid(1, 1, 0, 0, 0);
        byte[] candidate = Solid(1, 1, 8, 0, 0);

        SnapshotDiff.Compare(reference, candidate, 1, 1).Same.Should().BeFalse();
        SnapshotDiff.Compare(reference, candidate, 1, 1, tolerance: 8).Same.Should().BeTrue("eight is the line here");
        SnapshotDiff.Compare(reference, candidate, 1, 1, tolerance: 7).Same.Should().BeFalse();
    }

    [Fact]
    public void AlphaCounts()
    {
        byte[] reference = Solid(1, 1, 10, 10, 10, a: 255);
        byte[] candidate = Solid(1, 1, 10, 10, 10, a: 0);

        SnapshotDiff.Compare(reference, candidate, 1, 1).Differing.Should().Be(1, "a capture that lost its alpha changed");
    }

    [Fact]
    public void BuffersOfTheWrongSizeAreRefused()
    {
        ((Action)(() => SnapshotDiff.Compare(new byte[8], new byte[8], 2, 2)))
            .Should().Throw<InvalidDataException>().WithMessage("*16-byte images*");
        ((Action)(() => SnapshotDiff.Compare(new byte[16], new byte[16], 0, 2)))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void TwoFilesAreComparedThroughTheirPixels()
    {
        Directory.CreateDirectory(_root);
        string reference = SnapshotWriter.Save(
            Path.Combine(_root, "reference"), Solid(3, 2, 40, 50, 60), 3, 2, rowsBottomUp: false);
        string same = SnapshotWriter.Save(
            Path.Combine(_root, "same"), Solid(3, 2, 40, 50, 60), 3, 2, rowsBottomUp: false);

        SnapshotDiff.CompareFiles(reference, same).Same.Should().BeTrue();

        byte[] moved = Solid(3, 2, 40, 50, 60);
        moved[0] = 255;
        string changed = SnapshotWriter.Save(Path.Combine(_root, "changed"), moved, 3, 2, rowsBottomUp: false);

        ImageDiff diff = SnapshotDiff.CompareFiles(reference, changed);
        diff.Differing.Should().Be(1);
        diff.WorstY.Should().Be(0, "the first row of the file is the top of the image");
    }

    [Fact]
    public void CapturesOfDifferentSizesAreNotCompared()
    {
        Directory.CreateDirectory(_root);
        string small = SnapshotWriter.Save(Path.Combine(_root, "small"), Solid(2, 2, 1, 2, 3), 2, 2);
        string large = SnapshotWriter.Save(Path.Combine(_root, "large"), Solid(3, 2, 1, 2, 3), 3, 2);

        ((Action)(() => SnapshotDiff.CompareFiles(small, large)))
            .Should().Throw<InvalidDataException>().WithMessage("*different sizes*");
    }

    [Fact]
    public void AMissingFileIsNotSilentlyZeroDifference()
    {
        ((Action)(() => SnapshotDiff.CompareFiles(
                Path.Combine(_root, "nothing.png"), Path.Combine(_root, "nothing.png"))))
            .Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void TheHighlightPaintsChangedPixelsRedOverADimReference()
    {
        byte[] reference = Solid(2, 1, 200, 200, 200);
        byte[] candidate = Solid(2, 1, 200, 200, 200);
        candidate[4] = 0;
        candidate[5] = 0;
        candidate[6] = 0;

        byte[] highlight = SnapshotDiff.Highlight(reference, candidate, 2, 1);

        highlight[..4].Should().Equal(new byte[] { 50, 50, 50, 255 }, "the unchanged pixel keeps the frame's shape");
        highlight[4..8].Should().Equal(new byte[] { 255, 0, 0, 255 }, "the changed one is painted, and opaque");
    }

    [Fact]
    public void DescribeSaysWhatMovedInOneLine()
    {
        byte[] reference = Solid(2, 2, 0, 0, 0);
        byte[] candidate = Solid(2, 2, 0, 0, 0);
        candidate[0] = 255;

        string line = SnapshotDiff.Describe(SnapshotDiff.Compare(reference, candidate, 2, 2));

        line.Should().Contain("1 of 4 pixels differ");
        line.Should().Contain("worst 255 at 0,0");
    }
}
