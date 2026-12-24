using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The encoder's contract: what goes in comes out, rows are top-first, the flip is the flip, and a buffer that does
/// not describe its dimensions is refused rather than written as a corrupt file.
/// </summary>
public class PngWriterTests
{
    [Fact]
    public void EncodeRgba8_RoundTripsPixelsThroughTheEngineDecoder()
    {
        // A 2×2 with four distinguishable pixels, in the order the image should arrive.
        byte[] rgba =
        [
            255, 0, 0, 255,      0, 255, 0, 255,      0, 0, 255, 255,      255, 255, 255, 255,
        ];

        ImageData? decoded = ImageLoader.LoadFromMemory(PngWriter.EncodeRgba8(rgba, 2, 2), flipVertical: false);

        decoded.Should().NotBeNull();
        decoded!.Value.Width.Should().Be(2);
        decoded.Value.Height.Should().Be(2);
        decoded.Value.Data.Should().Equal(rgba);
    }

    [Fact]
    public void EncodeRgba8_FlipVerticallySwapsTheRows()
    {
        // Row zero is red-red, row one is blue-blue; flipped, the decoder should read blue first.
        byte[] rgba =
        [
            255, 0, 0, 255,      255, 0, 0, 255,
            0, 0, 255, 255,      0, 0, 255, 255,
        ];

        ImageData flipped = ImageLoader
            .LoadFromMemory(PngWriter.EncodeRgba8(rgba, 2, 2, flipVertically: true), flipVertical: false)!.Value;

        flipped.Data[0].Should().Be(0, "the first row of the file is the last row of the buffer");
        flipped.Data[2].Should().Be(255);
        flipped.Data[8].Should().Be(255, "and the second row of the file is the first row of the buffer");
    }

    [Fact]
    public void EncodeRgba8_RefusesABufferThatDoesNotMatchItsDimensions()
    {
        Action encode = () => PngWriter.EncodeRgba8(new byte[15], 2, 2);
        encode.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(-1, 2)]
    public void EncodeRgba8_RefusesAnEmptyDimension(int width, int height)
    {
        Action encode = () => PngWriter.EncodeRgba8([], width, height);
        encode.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void EncodeRgba8_StartsWithThePngSignature()
    {
        byte[] png = PngWriter.EncodeRgba8([0, 0, 0, 255], 1, 1);
        png[..8].Should().Equal([137, 80, 78, 71, 13, 10, 26, 10]);
    }
}
