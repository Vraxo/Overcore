using System.Buffers.Binary;

namespace Overcore.Rendering;

/// <summary>The block-compressed formats this build can unpack itself.</summary>
public enum BlockCompression
{
    /// <summary>BC1 (DXT1): 8 bytes a block, four colours, one of them possibly transparent.</summary>
    Bc1,

    /// <summary>BC2 (DXT3): 16 bytes a block, BC1 colour with explicit 4-bit alpha.</summary>
    Bc2,

    /// <summary>BC3 (DXT5): 16 bytes a block, BC1 colour (always opaque) with interpolated 8-value alpha.</summary>
    Bc3,

    /// <summary>BC4: 8 bytes a block, one interpolated channel, used for greyscale and height.</summary>
    Bc4,

    /// <summary>BC5: 16 bytes a block, two interpolated channels — the usual normal map.</summary>
    Bc5,
}

/// <summary>How a colour block decides its fourth colour, which is the one place BC1 and BC2/BC3 differ.</summary>
public enum BcAlpha
{
    /// <summary>BC1_RGB: with the endpoints the wrong way round, the three colours and opaque black.</summary>
    Opaque,

    /// <summary>BC1_RGBA: with the endpoints the wrong way round, the three colours and transparent black.</summary>
    CutOut,

    /// <summary>BC2 and BC3: four interpolated colours, whatever order the endpoints are in.</summary>
    FourColours,
}

/// <summary>
/// Unpacks BC1/BC2/BC3/BC4/BC5 blocks to RGBA8, which is the only thing the engine's texture path uploads.
/// </summary>
/// <remarks>
/// <para>
/// These four formats are decoded here rather than left to the driver because the engine keeps one upload path: every
/// texture becomes RGBA8 bytes and the renderers never see a compressed format. That costs memory a GPU-compressed
/// texture would have saved, and buys the fact that a block-compressed asset behaves exactly like a PNG from the moment
/// it is decoded — mips, wrap modes, the lightmap baker and the UI all take the same data.
/// </para>
/// <para>
/// BC6H and BC7 are not here. Both need tables of subset patterns that belong to the specification rather than to
/// arithmetic, and a decoder that guesses at them produces plausible garbage instead of an error. They are refused by
/// <see cref="Ktx2"/> with a message saying so, which is the honest end of a pipeline that has no compressed texture
/// support below it.
/// </para>
/// </remarks>
public static class BcTexture
{
    /// <summary>Bytes in one block of <paramref name="format"/>.</summary>
    /// <param name="format">The block format.</param>
    public static int BlockSize(BlockCompression format) =>
        format is BlockCompression.Bc1 or BlockCompression.Bc4 ? 8 : 16;

    /// <summary>How many bytes a texture of this size takes, blocks and all.</summary>
    /// <param name="format">The block format.</param>
    /// <param name="width">Pixels across.</param>
    /// <param name="height">Pixels down.</param>
    public static int DecodedSize(BlockCompression format, int width, int height) =>
        width * height * 4;

    /// <summary>How many bytes the compressed form of a texture this size takes.</summary>
    /// <param name="format">The block format.</param>
    /// <param name="width">Pixels across.</param>
    /// <param name="height">Pixels down.</param>
    public static int EncodedSize(BlockCompression format, int width, int height) =>
        ((width + 3) / 4) * ((height + 3) / 4) * BlockSize(format);

    /// <summary>Unpacks blocks to RGBA8.</summary>
    /// <param name="format">The block format.</param>
    /// <param name="blocks">The compressed bytes; exactly <see cref="EncodedSize"/> of them.</param>
    /// <param name="width">Pixels across, not necessarily a multiple of four.</param>
    /// <param name="height">Pixels down, not necessarily a multiple of four.</param>
    /// <param name="srgb">
    /// Unused: the bytes are written as they decode. Kept so that a caller holding the container's colour space has
    /// somewhere to say so when the pipeline learns to care.
    /// </param>
    /// <param name="alpha">How a BC1 colour block treats its fourth colour; ignored by every other format.</param>
    /// <returns>Width × height × 4 bytes, top row first.</returns>
    /// <exception cref="ArgumentException">The block data is the wrong size for the texture.</exception>
    public static byte[] Decode(
        BlockCompression format, ReadOnlySpan<byte> blocks, int width, int height, bool srgb = false,
        BcAlpha alpha = BcAlpha.FourColours)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);

        int expected = EncodedSize(format, width, height);
        if (blocks.Length < expected)
        {
            throw new ArgumentException(
                $"BC data is {blocks.Length} bytes, and {format} needs {expected} for {width}×{height}.", nameof(blocks));
        }

        _ = srgb;
        byte[] rgba = new byte[DecodedSize(format, width, height)];
        int stride = BlockSize(format);
        int blocksWide = (width + 3) / 4;

        for (int by = 0; by * 4 < height; by++)
        {
            for (int bx = 0; bx * 4 < width; bx++)
            {
                ReadOnlySpan<byte> block = blocks.Slice(((by * blocksWide) + bx) * stride, stride);
                int x = bx * 4;
                int y = by * 4;

                switch (format)
                {
                    case BlockCompression.Bc1:
                        Colour(rgba, block, width, height, x, y, alpha, writeAlpha: true);
                        break;

                    // BC2 and BC3 carry their own alpha, so the colour pass must leave it alone.
                    case BlockCompression.Bc2:
                        ExplicitAlpha(rgba, block, width, height, x, y);
                        Colour(rgba, block[8..], width, height, x, y, BcAlpha.FourColours, writeAlpha: false);
                        break;

                    case BlockCompression.Bc3:
                        InterpolatedAlpha(rgba, block, width, height, x, y, channel: 3);
                        Colour(rgba, block[8..], width, height, x, y, BcAlpha.FourColours, writeAlpha: false);
                        break;

                    case BlockCompression.Bc4:
                        InterpolatedAlpha(rgba, block, width, height, x, y, channel: 0);
                        Solid(rgba, width, height, x, y, channel: 1, value: 0);
                        Solid(rgba, width, height, x, y, channel: 2, value: 0);
                        Solid(rgba, width, height, x, y, channel: 3, value: 255);
                        break;

                    default:
                        // BC5: two interpolated channels in R and G, which is what a tangent-space normal wants.
                        InterpolatedAlpha(rgba, block, width, height, x, y, channel: 0);
                        InterpolatedAlpha(rgba, block[8..], width, height, x, y, channel: 1);
                        Solid(rgba, width, height, x, y, channel: 2, value: 255);
                        Solid(rgba, width, height, x, y, channel: 3, value: 255);
                        break;
                }
            }
        }

        return rgba;
    }

    // BC1's colour half: two RGB565 endpoints and sixteen 2-bit indices. With c0 > c1 there are four opaque colours;
    // otherwise the fourth is transparent black, which only BC1_RGBA is allowed to use.
    private static void Colour(
        Span<byte> rgba, ReadOnlySpan<byte> block, int width, int height, int x0, int y0, BcAlpha alpha,
        bool writeAlpha)
    {
        int c0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
        int c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
        uint indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);

        Span<byte> palette = stackalloc byte[16];
        Span<byte> alphas = stackalloc byte[4];
        FourColours(c0, c1, palette, alphas, alpha);

        int limit = Math.Min(4, width - x0);
        int rows = Math.Min(4, height - y0);
        for (int py = 0; py < rows; py++)
        {
            for (int px = 0; px < limit; px++)
            {
                int index = (int)((indices >> (2 * ((py * 4) + px))) & 3u);
                int at = (((y0 + py) * width) + x0 + px) * 4;
                rgba[at] = palette[index * 4];
                rgba[at + 1] = palette[(index * 4) + 1];
                rgba[at + 2] = palette[(index * 4) + 2];
                if (writeAlpha)
                {
                    rgba[at + 3] = alphas[index];
                }
            }
        }
    }

    private static void FourColours(int c0, int c1, Span<byte> palette, Span<byte> alphas, BcAlpha alpha)
    {
        (byte r0, byte g0, byte b0) = Rgb565(c0);
        (byte r1, byte g1, byte b1) = Rgb565(c1);

        palette[0] = r0;
        palette[1] = g0;
        palette[2] = b0;
        palette[4] = r1;
        palette[5] = g1;
        palette[6] = b1;

        if (alpha == BcAlpha.FourColours || c0 > c1)
        {
            palette[8] = (byte)(((2 * r0) + r1) / 3);
            palette[9] = (byte)(((2 * g0) + g1) / 3);
            palette[10] = (byte)(((2 * b0) + b1) / 3);
            palette[12] = (byte)((r0 + (2 * r1)) / 3);
            palette[13] = (byte)((g0 + (2 * g1)) / 3);
            palette[14] = (byte)((b0 + (2 * b1)) / 3);
            alphas[0] = 255;
            alphas[1] = 255;
            alphas[2] = 255;
            alphas[3] = 255;
            return;
        }

        palette[8] = (byte)((r0 + r1) / 2);
        palette[9] = (byte)((g0 + g1) / 2);
        palette[10] = (byte)((b0 + b1) / 2);
        // The fourth colour is transparent black. A three-colour block inside an opaque format decodes it as black.
        palette[12] = 0;
        palette[13] = 0;
        palette[14] = 0;
        alphas[0] = 255;
        alphas[1] = 255;
        alphas[2] = 255;
        alphas[3] = alpha == BcAlpha.CutOut ? (byte)0 : (byte)255;
    }

    // BC2: sixteen 4-bit alphas, four bits each, before the colour block.
    private static void ExplicitAlpha(Span<byte> rgba, ReadOnlySpan<byte> block, int width, int height, int x0, int y0)
    {
        int limit = Math.Min(4, width - x0);
        int rows = Math.Min(4, height - y0);
        for (int py = 0; py < rows; py++)
        {
            for (int px = 0; px < limit; px++)
            {
                int pixel = (py * 4) + px;
                int nibble = block[pixel / 2];
                int value = (pixel % 2 == 0) ? nibble & 0x0F : nibble >> 4;
                rgba[(((y0 + py) * width) + x0 + px) * 4 + 3] = (byte)(value * 17);
            }
        }
    }

    // BC3/BC4/BC5's alpha half: two endpoints and sixteen 3-bit indices, with two interpolation modes.
    private static void InterpolatedAlpha(
        Span<byte> rgba, ReadOnlySpan<byte> block, int width, int height, int x0, int y0, int channel)
    {
        int a0 = block[0];
        int a1 = block[1];
        Span<byte> palette = stackalloc byte[8];
        palette[0] = (byte)a0;
        palette[1] = (byte)a1;

        if (a0 > a1)
        {
            for (int i = 1; i <= 6; i++)
            {
                palette[i + 1] = (byte)((((7 - i) * a0) + (i * a1)) / 7);
            }
        }
        else
        {
            for (int i = 1; i <= 4; i++)
            {
                palette[i + 1] = (byte)((((5 - i) * a0) + (i * a1)) / 5);
            }

            palette[6] = 0;
            palette[7] = 255;
        }

        // Six bytes carry sixteen 3-bit indices: pixel n owns bits 3n..3n+2 of the little-endian stream.
        ulong bits = 0;
        for (int i = 0; i < 6; i++)
        {
            bits |= (ulong)block[2 + i] << (8 * i);
        }

        int limit = Math.Min(4, width - x0);
        int rows = Math.Min(4, height - y0);
        for (int py = 0; py < rows; py++)
        {
            for (int px = 0; px < limit; px++)
            {
                int pixel = (py * 4) + px;
                int index = (int)((bits >> (3 * pixel)) & 7ul);
                rgba[(((y0 + py) * width) + x0 + px) * 4 + channel] = palette[index];
            }
        }
    }

    private static void Solid(Span<byte> rgba, int width, int height, int x0, int y0, int channel, byte value)
    {
        int limit = Math.Min(4, width - x0);
        int rows = Math.Min(4, height - y0);
        for (int py = 0; py < rows; py++)
        {
            for (int px = 0; px < limit; px++)
            {
                rgba[(((y0 + py) * width) + x0 + px) * 4 + channel] = value;
            }
        }
    }

    private static (byte R, byte G, byte B) Rgb565(int value) => (
        (byte)(((value >> 11) & 0x1F) * 255 / 31),
        (byte)(((value >> 5) & 0x3F) * 255 / 63),
        (byte)((value & 0x1F) * 255 / 31));
}
