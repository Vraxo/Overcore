using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering;
using System.Buffers.Binary;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The KTX2 container and the block formats behind it. The files here are written by <see cref="Ktx2Writer"/> rather
/// than taken from a toolchain, so the tests are about the reader's arithmetic and its refusals — a file from `toktx`
/// with the same fields would take the same path.
/// </summary>
public class Ktx2Tests
{
    // VkFormat values, spelled out so the tests read like the specification rather than like magic numbers.
    private const uint Rgba8 = 37;
    private const uint Rgba8Srgb = 43;
    private const uint Bgra8 = 44;
    private const uint R8 = 9;
    private const uint R8G8 = 16;
    private const uint Rgb8 = 23;
    private const uint Bc1Rgb = 131;
    private const uint Bc1Rgba = 133;
    private const uint Bc2 = 135;
    private const uint Bc3 = 137;
    private const uint Bc4 = 139;
    private const uint Bc4Snorm = 140;
    private const uint Bc5 = 141;
    private const uint Bc6h = 143;
    private const uint Bc7 = 145;
    private const uint Etc2 = 147;
    private const uint Astc = 157;

    [Fact]
    public void ReadsAnUncompressedRgba8Image()
    {
        // Two pixels, top row red then green, bottom row blue then white.
        byte[] pixels = [
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 255, 255, 255, 255, 255,
        ];

        ImageData image = Ktx2.Decode(Ktx2Writer.Write(Rgba8, 2, 2, pixels), flipVertical: false);

        image.Width.Should().Be(2);
        image.Height.Should().Be(2);
        image.Data.Should().Equal(pixels);
    }

    [Fact]
    public void TurnsTheImageOverLikeEveryOtherOne()
    {
        byte[] pixels = [
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 255, 255, 255, 255, 255,
        ];

        ImageData image = Ktx2.Decode(Ktx2Writer.Write(Rgba8, 2, 2, pixels));

        // Flipped: the blue-and-white row is now the first one.
        image.Data.Should().Equal(
            0, 0, 255, 255, 255, 255, 255, 255,
            255, 0, 0, 255, 0, 255, 0, 255);
    }

    [Fact]
    public void ReadsSrgbAndBgraByTheirChannelOrder()
    {
        byte[] bgra = [10, 20, 30, 40];

        ImageData image = Ktx2.Decode(Ktx2Writer.Write(Bgra8, 1, 1, bgra), flipVertical: false);

        image.Data.Should().Equal(new byte[] { 30, 20, 10, 40 }, "BGRA becomes RGBA and the alpha stays put");
    }

    [Fact]
    public void ReadsRgbAndSingleChannelData()
    {
        Ktx2.Decode(Ktx2Writer.Write(Rgb8, 1, 1, [1, 2, 3]), flipVertical: false)
            .Data.Should().Equal(1, 2, 3, 255);

        // One channel is a mask or a height: it reads as grey, which is what a material expects of it.
        Ktx2.Decode(Ktx2Writer.Write(R8, 1, 1, [77]), flipVertical: false)
            .Data.Should().Equal(77, 77, 77, 255);

        // Two channels are a normal's X and Y, with nothing invented for blue.
        Ktx2.Decode(Ktx2Writer.Write(R8G8, 1, 1, [40, 200]), flipVertical: false)
            .Data.Should().Equal(40, 200, 0, 255);
    }

    [Fact]
    public void TakesTheLargestLevelOfAMipChain()
    {
        // A tiny level after level 0 must not be mistaken for the image.
        byte[] file = Ktx2Writer.Write(Rgba8, 2, 2, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16],
            extraLevel: [99, 99, 99, 99]);

        ImageData image = Ktx2.Decode(file, flipVertical: false);

        image.Width.Should().Be(2);
        image.Data[0].Should().Be(1);
        image.Data[15].Should().Be(16);
        Ktx2.Describe(file).Should().Be("VK_FORMAT_R8G8B8A8_UNORM 2×2, 2 level(s), 1 face(s), scheme 0");
    }

    [Fact]
    public void ReadsBc1Blocks()
    {
        // Red endpoint, blue endpoint, index 0 everywhere but the last pixel, whose two bits (30 and 31) are 0b01.
        byte[] blocks = [0x00, 0xF8, 0x1F, 0x00, 0x00, 0x00, 0x00, 0x40];

        ImageData image = Ktx2.Decode(Ktx2Writer.Write(Bc1Rgb, 4, 4, blocks), flipVertical: false);

        image.Data[..4].Should().Equal(new byte[] { 255, 0, 0, 255 }, "index 0 is the first endpoint");
        image.Data[60..64].Should().Equal(new byte[] { 0, 0, 255, 255 }, "the bottom right pixel is index 1");
    }

    [Fact]
    public void Bc1RgbaMayUseTheTransparentIndexAndBc1RgbMayNot()
    {
        // Equal endpoints put the block in three-colour mode, where index 3 is the special one.
        byte[] blocks = [0x00, 0xF8, 0x00, 0xF8, 0xFF, 0xFF, 0xFF, 0xFF];

        Ktx2.Decode(Ktx2Writer.Write(Bc1Rgba, 4, 4, blocks), flipVertical: false)
            .Data[3].Should().Be(0, "BC1_RGBA's fourth colour is transparent");

        Ktx2.Decode(Ktx2Writer.Write(Bc1Rgb, 4, 4, blocks), flipVertical: false)
            .Data[3].Should().Be(255, "BC1_RGB's fourth colour is opaque black");
    }

    [Fact]
    public void Bc2AndBc3AlwaysInterpolateFourColours()
    {
        // Endpoints the "wrong" way round (black then white) interpolate at 1/3 and 2/3 in BC2 and BC3; BC1 would
        // average them instead and make the fourth colour transparent.
        byte[] colour = [0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        byte[] blocks = [.. new byte[8], .. colour];

        // Index 2 is 0b10 for every pixel.
        blocks[12] = 0xAA;
        blocks[13] = 0xAA;
        blocks[14] = 0xAA;
        blocks[15] = 0xAA;

        Ktx2.Decode(Ktx2Writer.Write(Bc3, 4, 4, blocks), flipVertical: false)
            .Data[0].Should().Be(85, "two thirds of the way from black to white");

        Ktx2.Decode(Ktx2Writer.Write(Bc2, 4, 4, blocks), flipVertical: false)
            .Data[0].Should().Be(85);
    }

    [Fact]
    public void ReadsBc3AlphaAndBc4AndBc5Channels()
    {
        // Alpha endpoints 255 and 0, every index 0 (so the first pixel is 255 and the rest follow the palette).
        byte[] alpha = [255, 0, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88];
        byte[] white = [0xFF, 0x07, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00];
        byte[] bc3 = [.. alpha, .. white];

        ImageData image = Ktx2.Decode(Ktx2Writer.Write(Bc3, 4, 4, bc3), flipVertical: false);
        image.Data[3].Should().Be(255, "pixel 0 is alpha index 0");
        image.Data[7].Should().Be(0, "pixel 1 is index 1, the second endpoint");

        ImageData height = Ktx2.Decode(Ktx2Writer.Write(Bc4, 4, 4, alpha), flipVertical: false);
        height.Data[0].Should().Be(255, "BC4 puts its channel in red");
        height.Data[3].Should().Be(255, "and leaves alpha alone");

        // BC5 is two of those blocks: red then green, which is a tangent-space normal.
        ImageData normal = Ktx2.Decode(Ktx2Writer.Write(Bc5, 4, 4, [.. alpha, 0, 255, 0, 0, 0, 0, 0, 0]),
            flipVertical: false);
        normal.Data[0].Should().Be(255, "red from the first block");
        normal.Data[1].Should().Be(0, "green from the second block's first endpoint");
        normal.Data[2].Should().Be(255);
    }

    [Theory]
    [InlineData(Bc7, "BC7")]
    [InlineData(Bc6h, "BC6H")]
    [InlineData(Etc2, "ETC2")]
    [InlineData(Astc, "ASTC")]
    [InlineData(Bc4Snorm, "SNORM")]
    public void RefusesFormatsItCannotDecodeHonestly(uint vkFormat, string expected)
    {
        Action decode = () => Ktx2.Decode(Ktx2Writer.Write(vkFormat, 4, 4, new byte[64]), flipVertical: false);

        decode.Should().Throw<NotSupportedException>().WithMessage($"*{expected}*");
    }

    [Fact]
    public void RefusesSupercompressedFilesByTheirScheme()
    {
        byte[] basis = Ktx2Writer.Write(Rgba8, 1, 1, [1, 2, 3, 4], scheme: 1);
        byte[] zstd = Ktx2Writer.Write(Rgba8, 1, 1, [1, 2, 3, 4], scheme: 2);

        ((Action)(() => Ktx2.Decode(basis))).Should().Throw<NotSupportedException>().WithMessage("*BasisLZ*");
        ((Action)(() => Ktx2.Decode(zstd))).Should().Throw<NotSupportedException>().WithMessage("*Zstandard*");
    }

    [Fact]
    public void RefusesShapesAMaterialCannotUse()
    {
        ((Action)(() => Ktx2.Decode(Ktx2Writer.Write(Rgba8, 1, 1, new byte[4], faces: 6))))
            .Should().Throw<NotSupportedException>().WithMessage("*Cubemaps*");

        ((Action)(() => Ktx2.Decode(Ktx2Writer.Write(Rgba8, 1, 1, new byte[4], layers: 3))))
            .Should().Throw<NotSupportedException>().WithMessage("*layers*");

        ((Action)(() => Ktx2.Decode(Ktx2Writer.Write(Rgba8, 1, 1, new byte[4], depth: 4))))
            .Should().Throw<NotSupportedException>().WithMessage("*volume*");

        ((Action)(() => Ktx2.Decode(Ktx2Writer.Write(0, 1, 1, new byte[4]))))
            .Should().Throw<NotSupportedException>().WithMessage("*Basis*");
    }

    [Fact]
    public void RefusesFilesThatLieAboutThemselves()
    {
        ((Action)(() => Ktx2.Decode(new byte[8]))).Should().Throw<InvalidDataException>();
        ((Action)(() => Ktx2.Decode(new byte[128]))).Should().Throw<InvalidDataException>().WithMessage("*identifier*");

        // A level whose bytes run off the end of the file.
        byte[] truncated = Ktx2Writer.Write(Rgba8, 4, 4, new byte[64]);
        ((Action)(() => Ktx2.Decode(truncated[..^8]))).Should().Throw<InvalidDataException>().WithMessage("*bytes*");

        // A zero-sized image.
        ((Action)(() => Ktx2.Decode(Ktx2Writer.Write(Rgba8, 0, 4, []))))
            .Should().Throw<InvalidDataException>().WithMessage("*width*");
    }

    [Fact]
    public void SaysWhatItTakesAndWhatAFileIs()
    {
        Ktx2.Is(Ktx2Writer.Write(Rgba8, 1, 1, new byte[4])).Should().BeTrue();
        Ktx2.Is([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]).Should().BeFalse();
        Ktx2.Supported.Should().Contain("BC5_UNORM");
        Ktx2.Describe(new byte[4]).Should().Be("not a KTX2");
    }

    [Fact]
    public void TheImageLoaderTakesAKtx2FromMemoryAndFromDisk()
    {
        byte[] file = Ktx2Writer.Write(Rgba8Srgb, 2, 1, [9, 8, 7, 255, 6, 5, 4, 128]);

        ImageData fromMemory = ImageLoader.LoadFromMemory(file, flipVertical: false)!.Value;
        fromMemory.Width.Should().Be(2);
        fromMemory.Data.Should().Equal(9, 8, 7, 255, 6, 5, 4, 128);

        string path = Path.Combine(Path.GetTempPath(), $"overcore-ktx2-{Guid.NewGuid():N}.ktx2");
        File.WriteAllBytes(path, file);
        try
        {
            ImageLoader.LoadFromFile(path, flipVertical: false)!.Value.Data.Should().Equal(9, 8, 7, 255, 6, 5, 4, 128);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Writes the smallest KTX2 that carries one level, so the tests can hand the reader real files.</summary>
    private static class Ktx2Writer
    {
        public static byte[] Write(
            uint vkFormat, int width, int height, byte[] payload, uint scheme = 0, uint faces = 1, uint layers = 1,
            byte[]? extraLevel = null, uint depth = 0)
        {
            uint levels = extraLevel is null ? 1u : 2u;
            int indexSize = (int)(levels * 24);
            int offset = 80 + indexSize;
            int total = offset + payload.Length + (extraLevel?.Length ?? 0);
            byte[] file = new byte[total];

            Ktx2.Identifier.CopyTo(file);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), vkFormat);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), (uint)width);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), (uint)height);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), depth);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), layers);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), faces);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40), levels);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(44), scheme);

            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(80), (ulong)offset);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(88), (ulong)payload.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(96), 0);

            if (extraLevel is not null)
            {
                int second = offset + payload.Length;
                BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(104), (ulong)second);
                BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(112), (ulong)extraLevel.Length);
                BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(120), 0);
                extraLevel.CopyTo(file.AsSpan(second));
            }

            payload.CopyTo(file.AsSpan(offset));
            return file;
        }
    }
}
