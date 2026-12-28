using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The block decoders themselves, with the palette arithmetic spelled out. These are the numbers a driver would produce,
/// which is the only thing that makes swapping driver-side decompression for our own safe.
/// </summary>
public class BcTextureTests
{
    private const int Red565 = 0xF800;
    private const int Blue565 = 0x001F;
    private const int White565 = 0xFFFF;
    private const int Black565 = 0x0000;

    private static byte[] ColourBlock(int c0, int c1, uint indices) =>
    [
        (byte)(c0 & 0xFF), (byte)(c0 >> 8),
        (byte)(c1 & 0xFF), (byte)(c1 >> 8),
        (byte)(indices & 0xFF), (byte)((indices >> 8) & 0xFF), (byte)((indices >> 16) & 0xFF), (byte)(indices >> 24),
    ];

    [Fact]
    public void Bc1_LaysTheFourColoursOutBetweenItsEndpoints()
    {
        // Pixels 0..3 carry indices 0, 1, 2, 3 — two bits each, least significant first.
        byte[] blocks = ColourBlock(Red565, Blue565, 0b11100100);

        byte[] rgba = BcTexture.Decode(BlockCompression.Bc1, blocks, 4, 4, alpha: BcAlpha.Opaque);

        rgba[..4].Should().Equal(255, 0, 0, 255);
        rgba[4..8].Should().Equal(0, 0, 255, 255);
        rgba[8..12].Should().Equal(new byte[] { 170, 0, 85, 255 }, "a third of the way to the second endpoint");
        rgba[12..16].Should().Equal(new byte[] { 85, 0, 170, 255 }, "one third toward blue");
    }

    [Fact]
    public void Bc1_AveragesWhenTheEndpointsAreTheWrongWayRound()
    {
        // c0 < c1 puts the block in three-colour mode: the third colour is a plain average, and the fourth is either
        // transparent (BC1_RGBA) or black (BC1_RGB).
        byte[] blocks = ColourBlock(Black565, White565, 0b11100100);

        byte[] opaque = BcTexture.Decode(BlockCompression.Bc1, blocks, 4, 4, alpha: BcAlpha.Opaque);
        opaque[8..12].Should().Equal(127, 127, 127, 255);
        opaque[12..16].Should().Equal(0, 0, 0, 255);

        byte[] cutOut = BcTexture.Decode(BlockCompression.Bc1, blocks, 4, 4, alpha: BcAlpha.CutOut);
        cutOut[12..16].Should().Equal(0, 0, 0, 0);
    }

    [Fact]
    public void Bc2_TakesItsAlphaFromFourBitNibbles()
    {
        // Nibbles 0, 1, 2, 3 in the first byte and then 4, 5, 6, 7, before a white colour block.
        byte[] blocks = [0x10, 0x32, 0x54, 0x76, 0x00, 0x00, 0x00, 0x00, .. ColourBlock(White565, White565, 0)];

        byte[] rgba = BcTexture.Decode(BlockCompression.Bc2, blocks, 4, 4);

        rgba[3].Should().Be(0);
        rgba[7].Should().Be(17);
        rgba[11].Should().Be(34);
        rgba[15].Should().Be(51);
        rgba[17].Should().Be(255, "the colour block is white");
    }

    [Fact]
    public void Bc3_InterpolatesEightValuesUpwardAndSixDownward()
    {
        // a0 > a1: six interpolations between the endpoints. The index stream says 0, 1, 2 — three bits each.
        byte[] eight = [255, 0, 0x88, 0, 0, 0, 0, 0, .. ColourBlock(White565, White565, 0)];
        byte[] upward = BcTexture.Decode(BlockCompression.Bc3, eight, 4, 4);
        upward[3].Should().Be(255);
        upward[7].Should().Be(0);
        upward[11].Should().Be(218, "six sevenths of the way from 255 to 0");

        // a0 < a1: four interpolations, then a hard 0 and a hard 255 at indices 6 and 7.
        byte[] six = [0, 255, 0xBE, 0, 0, 0, 0, 0, .. ColourBlock(White565, White565, 0)];
        byte[] downward = BcTexture.Decode(BlockCompression.Bc3, six, 4, 4);
        downward[3].Should().Be(0, "index 6 is always zero");
        downward[7].Should().Be(255, "and index 7 is always opaque");
        downward[11].Should().Be(51, "one fifth of the way from 0 to 255");
    }

    [Fact]
    public void Bc4AndBc5_PutTheirChannelsWhereAMaterialLooks()
    {
        byte[] channel = [255, 0, 0, 0, 0, 0, 0, 0];

        byte[] height = BcTexture.Decode(BlockCompression.Bc4, channel, 4, 4);
        height[..4].Should().Equal(255, 0, 0, 255);

        byte[] normal = BcTexture.Decode(BlockCompression.Bc5, [.. channel, .. new byte[] { 0, 255, 0, 0, 0, 0, 0, 0 }],
            4, 4);
        normal[..4].Should().Equal(255, 0, 255, 255);
    }

    [Fact]
    public void TexturesThatAreNotWholeBlocksStillDecodeToTheirOwnSize()
    {
        // 6×3 is two blocks across and one down, and the second column of blocks is mostly outside the image.
        byte[] blocks = [.. ColourBlock(White565, White565, 0), .. ColourBlock(White565, White565, 0)];

        byte[] rgba = BcTexture.Decode(BlockCompression.Bc1, blocks, 6, 3, alpha: BcAlpha.Opaque);

        rgba.Should().HaveCount(6 * 3 * 4);
        rgba[^4..].Should().Equal(new byte[] { 255, 255, 255, 255 }, "the last pixel is inside the second block");
        BcTexture.EncodedSize(BlockCompression.Bc1, 6, 3).Should().Be(16);
        BcTexture.EncodedSize(BlockCompression.Bc3, 9, 9).Should().Be(144);
    }

    [Fact]
    public void ShortBlockDataIsRefusedRatherThanReadPastTheEnd()
    {
        Action decode = () => BcTexture.Decode(BlockCompression.Bc3, new byte[8], 4, 4);

        decode.Should().Throw<ArgumentException>().WithMessage("*needs 16*");
    }
}
