using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The writer sits between a renderer's pixel buffer and the file a person opens, so its contract is what a capture
/// can rely on: the directory exists, the name says what the file is, the rows are the right way up, and the image
/// decodes back to the pixels that were handed in.
/// </summary>
public class SnapshotWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"overcore-snapshot-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Save_WritesAPngThatDecodesBackToTheSamePixels()
    {
        byte[] rgba =
        [
            255, 0, 0, 255,      0, 255, 0, 255,
            0, 0, 255, 255,      255, 255, 255, 255,
        ];

        string written = SnapshotWriter.Save(Path.Combine(_root, "frame.png"), rgba, 2, 2, rowsBottomUp: false);

        File.Exists(written).Should().BeTrue();
        byte[] bytes = File.ReadAllBytes(written);
        bytes.Take(4).ToArray().Should().Equal((byte)0x89, (byte)0x50, (byte)0x4E, (byte)0x47); // \x89 P N G

        ImageData? decoded = ImageLoader.LoadFromMemory(bytes, flipVertical: false);
        decoded.Should().NotBeNull();
        decoded!.Value.Width.Should().Be(2);
        decoded.Value.Height.Should().Be(2);
        decoded.Value.Data.Should().Equal(rgba);
    }

    [Fact]
    public void Save_NamesTheFileAfterWhatItIsRatherThanWhatWasAskedFor()
    {
        // A caller that has not been updated still asks for a .bmp; the bytes are a PNG either way.
        string asked = Path.Combine(_root, "snap_20240101_120000_000.bmp");

        string written = SnapshotWriter.Save(asked, Solid(1, 1, 10, 20, 30, 255), 1, 1, rowsBottomUp: false);

        written.Should().Be(Path.Combine(_root, "snap_20240101_120000_000.png"));
        File.Exists(written).Should().BeTrue();
        File.Exists(asked).Should().BeFalse("a PNG called .bmp is a file that opens in one viewer and not the next");
    }

    [Fact]
    public void Save_CreatesTheDirectoryItWasPointedAt()
    {
        // The engine writes to a Snapshots/ folder that need not exist yet on a fresh checkout.
        string path = Path.Combine(_root, "captures", "2024", "frame.png");

        string written = SnapshotWriter.Save(path, Solid(2, 1, 1, 2, 3, 255), 2, 1, rowsBottomUp: false);

        File.Exists(written).Should().BeTrue("the writer owns making its own directory");
    }

    [Fact]
    public void Save_RowsBottomUpPutsTheLastBufferRowAtTheTop()
    {
        // Two rows: red on top, blue underneath — but handed over bottom row first, as OpenGL reads them.
        byte[] bottomUp =
        [
            0, 0, 255, 255,      0, 0, 255, 255,
            255, 0, 0, 255,      255, 0, 0, 255,
        ];

        string written = SnapshotWriter.Save(Path.Combine(_root, "gl.png"), bottomUp, 2, 2, rowsBottomUp: true);

        ImageData? decoded = ImageLoader.LoadFromMemory(File.ReadAllBytes(written), flipVertical: false);
        decoded!.Value.Data.Take(8).Should().Equal(255, 0, 0, 255, 255, 0, 0, 255);
    }

    [Fact]
    public void Save_RefusesAPathThatIsNotAPath()
    {
        Action write = () => SnapshotWriter.Save("   ", Solid(1, 1, 0, 0, 0, 255), 1, 1);

        write.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Save_RefusesABufferThatDoesNotDescribeItsDimensions()
    {
        // Three pixels cannot be a 2×2 image; writing one anyway produces a corrupt file nobody notices until later.
        Action write = () => SnapshotWriter.Save(Path.Combine(_root, "bad.png"), Solid(3, 1, 0, 0, 0, 255), 2, 2);

        write.Should().Throw<InvalidDataException>();
    }

    private static byte[] Solid(int width, int height, byte r, byte g, byte b, byte a)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }

        return pixels;
    }
}
