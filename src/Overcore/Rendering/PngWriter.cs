using System.Buffers.Binary;
using System.IO.Compression;

namespace Overcore.Rendering;

/// <summary>
/// Writes an RGBA8 buffer as a non-interlaced PNG: the encoder the engine needs to author a texture it generated
/// rather than loaded — a baked lightmap, a procedural surface set — without a codec dependency.
/// </summary>
/// <remarks>
/// <para>
/// PNG is a signature, three chunks and a checksum: <c>IHDR</c> (size, depth 8, colour type 6 = RGBA, no
/// interlace), <c>IDAT</c> (the scanlines, zlib-compressed) and <c>IEND</c>. Each chunk carries a CRC-32 over its
/// type and payload, and the scanlines are stored unfiltered — filter type 0 on every row — because the filter
/// exists to help the compressor and a runtime-generated texture is not usually where the bytes are spent.
/// </para>
/// <para>
/// The compression level is a parameter rather than a constant: a lightmap is baked once and worth
/// <see cref="CompressionLevel.Optimal"/>, a probe-adjacent texture generated at scene start is worth
/// <see cref="CompressionLevel.Fastest"/> because it is decoded once and its bytes are not seen again.
/// </para>
/// <para>
/// Rows are written top-first, as PNG defines them. <paramref name="flipVertically"/> exists for callers whose own
/// row zero is the bottom — the lightmap baker's is, and the engine's loader flips again on upload, so the two
/// flips cancel and the image arrives the way it was baked.
/// </para>
/// </remarks>
public static class PngWriter
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>
    /// Encodes <paramref name="rgba"/> (four bytes per pixel, row-major, top row first) as a PNG.
    /// </summary>
    /// <param name="rgba">The pixels: <c>width * height * 4</c> bytes.</param>
    /// <param name="width">The image width in pixels. Positive.</param>
    /// <param name="height">The image height in pixels. Positive.</param>
    /// <param name="flipVertically">Whether row zero of <paramref name="rgba"/> is the bottom of the image.</param>
    /// <param name="compression">The deflate effort to spend. Fastest for generated textures, Optimal for bakes.</param>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is not positive.</exception>
    /// <exception cref="InvalidDataException">The buffer's length does not match the dimensions.</exception>
    public static byte[] EncodeRgba8(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        bool flipVertically = false,
        CompressionLevel compression = CompressionLevel.Fastest)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgba.Length != checked(width * height * 4))
        {
            throw new InvalidDataException(
                $"An RGBA buffer of {rgba.Length} bytes does not describe a {width}×{height} image.");
        }

        using MemoryStream png = new();
        png.Write(Signature);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8; // bit depth
        header[9] = 6; // colour type: RGBA
        header[10] = 0; // deflate
        header[11] = 0; // adaptive filtering
        header[12] = 0; // no interlace
        WriteChunk(png, "IHDR", header);

        using MemoryStream raw = new(checked((width * 4 + 1) * height));
        for (int row = 0; row < height; row++)
        {
            raw.WriteByte(0); // filter type 0: none
            int sourceRow = flipVertically ? height - 1 - row : row;
            raw.Write(rgba[(sourceRow * width * 4)..][..(width * 4)]);
        }

        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, compression, leaveOpen: true))
        {
            zlib.Write(raw.GetBuffer(), 0, (int)raw.Length);
        }

        WriteChunk(png, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string name, ReadOnlySpan<byte> payload)
    {
        Span<byte> field = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(field, (uint)payload.Length);
        stream.Write(field);

        Span<byte> type = stackalloc byte[4];
        System.Text.Encoding.ASCII.GetBytes(name, type);
        stream.Write(type);
        stream.Write(payload);

        uint crc = 0xffffffff;
        foreach (byte value in type)
        {
            crc = UpdateCrc(crc, value);
        }

        foreach (byte value in payload)
        {
            crc = UpdateCrc(crc, value);
        }

        BinaryPrimitives.WriteUInt32BigEndian(field, ~crc);
        stream.Write(field);
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++)
        {
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
        }

        return crc;
    }
}
