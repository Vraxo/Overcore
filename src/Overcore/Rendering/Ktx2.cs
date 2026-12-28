using Overcore.Core;
using System.Buffers.Binary;

namespace Overcore.Rendering;

/// <summary>
/// Reads a <c>.ktx2</c> file — the Khronos texture container — far enough to hand the engine RGBA8.
/// </summary>
/// <remarks>
/// <para>
/// A KTX2 file is a header, a level index and then the mip chain, each level either raw or block-compressed. This reader
/// takes the largest level and decodes it: RGBA8, BGRA8, RGB8, BGR8, R8G8 and R8 as they are, and BC1, BC2, BC3, BC4 and
/// BC5 through <see cref="BcTexture"/>. Everything else is refused with a message naming what is missing rather than
/// guessed at, because a wrong decode is worse than a load that fails and says so.
/// </para>
/// <para>
/// Not supported, and why: <b>Basis Universal</b> (supercompression schemes 1 and 2) needs the Basis transcoder, which is
/// a large piece of C++ this build does not carry; <b>BC6H and BC7</b> need subset-pattern tables that belong to the
/// specification; <b>ETC2 and ASTC</b> are mobile formats the engine never uploads. Cubemaps and texture arrays are
/// refused too — the engine's cubemap loader takes six files, and an array has no meaning to a material yet.
/// </para>
/// <para>
/// Only the largest level is decoded. The engine's texture path uploads one image and generates mips itself, so a file's
/// own mip chain would be recomputed rather than used; carrying it would mean teaching <see cref="ImageData"/> about
/// levels, which is a pipeline change rather than a container one.
/// </para>
/// </remarks>
public static class Ktx2
{
    /// <summary>The twelve bytes every KTX2 file starts with.</summary>
    public static ReadOnlySpan<byte> Identifier => [
        0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A,
    ];

    /// <summary>Bytes of header before the level index.</summary>
    public const int HeaderSize = 80;

    /// <summary>Bytes in one level index entry.</summary>
    public const int LevelIndexSize = 24;

    // The VkFormat values this reader understands, by their numeric value in the Vulkan enum.
    private const uint FormatUndefined = 0;
    private const uint FormatR8Unorm = 9;
    private const uint FormatR8Srgb = 15;
    private const uint FormatR8G8Unorm = 16;
    private const uint FormatR8G8Srgb = 22;
    private const uint FormatR8G8B8Unorm = 23;
    private const uint FormatR8G8B8Srgb = 29;
    private const uint FormatB8G8R8Unorm = 30;
    private const uint FormatB8G8R8Srgb = 36;
    private const uint FormatR8G8B8A8Unorm = 37;
    private const uint FormatR8G8B8A8Srgb = 43;
    private const uint FormatB8G8R8A8Unorm = 44;
    private const uint FormatB8G8R8A8Srgb = 50;
    private const uint FormatBc1RgbUnorm = 131;
    private const uint FormatBc1RgbSrgb = 132;
    private const uint FormatBc1RgbaUnorm = 133;
    private const uint FormatBc1RgbaSrgb = 134;
    private const uint FormatBc2Unorm = 135;
    private const uint FormatBc2Srgb = 136;
    private const uint FormatBc3Unorm = 137;
    private const uint FormatBc3Srgb = 138;
    private const uint FormatBc4Unorm = 139;
    private const uint FormatBc4Snorm = 140;
    private const uint FormatBc5Unorm = 141;
    private const uint FormatBc5Snorm = 142;
    private const uint FormatBc6hUfloat = 143;
    private const uint FormatBc6hSfloat = 144;
    private const uint FormatBc7Unorm = 145;
    private const uint FormatBc7Srgb = 146;
    private const uint FormatEtc2First = 147;
    private const uint FormatEtc2Last = 156;
    private const uint FormatAstcFirst = 157;
    private const uint FormatAstcLast = 184;

    /// <summary>Whether a file starts like a KTX2.</summary>
    /// <param name="head">At least <see cref="Identifier"/>'s length of the file, or less.</param>
    public static bool Is(ReadOnlySpan<byte> head) =>
        head.Length >= 12 && head[..12].SequenceEqual(Identifier);

    /// <summary>Decodes the largest level of a KTX2 file to RGBA8.</summary>
    /// <param name="file">The whole file.</param>
    /// <param name="flipVertical">
    /// Whether to turn the image over, as every other image this engine loads is turned — KTX2's first row is the top
    /// one, the same as a PNG's.
    /// </param>
    /// <returns>The pixels, four bytes each, top row first once flipped.</returns>
    /// <exception cref="InvalidDataException">
    /// The file is not a KTX2, or is truncated, or says something about itself that cannot be true.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The file is well formed but in a form this reader does not decode; the message says which.
    /// </exception>
    public static ImageData Decode(ReadOnlyMemory<byte> file, bool flipVertical = true)
    {
        ReadOnlySpan<byte> span = file.Span;
        if (span.Length < HeaderSize + LevelIndexSize)
        {
            throw new InvalidDataException($"A KTX2 file is at least {HeaderSize + LevelIndexSize} bytes; this is {span.Length}.");
        }

        if (!Is(span))
        {
            throw new InvalidDataException("Not a KTX2 file: the twelve-byte identifier is missing.");
        }

        uint vkFormat = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
        uint typeSize = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
        uint depth = BinaryPrimitives.ReadUInt32LittleEndian(span[28..]);
        uint layerCount = BinaryPrimitives.ReadUInt32LittleEndian(span[32..]);
        uint faceCount = BinaryPrimitives.ReadUInt32LittleEndian(span[36..]);
        uint levelCount = BinaryPrimitives.ReadUInt32LittleEndian(span[40..]);
        uint scheme = BinaryPrimitives.ReadUInt32LittleEndian(span[44..]);
        // The index is four uint32s (data-format descriptor, then key/value data) and two uint64s (supercompression
        // global data), which is what makes the header 80 bytes.
        uint dfdOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[48..]);
        uint dfdLength = BinaryPrimitives.ReadUInt32LittleEndian(span[52..]);
        ulong sgdOffset = BinaryPrimitives.ReadUInt64LittleEndian(span[64..]);

        _ = typeSize;

        if (scheme != 0)
        {
            throw new NotSupportedException(scheme switch
            {
                1 => "This KTX2 is BasisLZ-supercompressed. Decoding it needs the Basis Universal transcoder, which this " +
                     "build does not carry; re-export it as BCn or RGBA8, or as an uncompressed KTX2.",
                2 => "This KTX2 is Zstandard-supercompressed. This build has no zstd decoder; re-export it without " +
                     "supercompression.",
                _ => $"This KTX2 uses supercompression scheme {scheme}, which this build does not know.",
            });
        }

        if (width == 0 || height == 0)
        {
            throw new InvalidDataException($"A KTX2 texture must have a width and a height; this is {width}×{height}.");
        }

        if (depth > 1)
        {
            throw new NotSupportedException($"This KTX2 is a {depth}-deep volume texture; only 2D images load.");
        }

        if (faceCount > 1)
        {
            throw new NotSupportedException(
                $"This KTX2 holds {faceCount} faces. Cubemaps load from six files (see GenericCubemapLoader); a KTX2 " +
                "cubemap is not unpacked here.");
        }

        if (layerCount > 1)
        {
            throw new NotSupportedException($"This KTX2 holds {layerCount} layers, and materials do not take arrays.");
        }

        // A level count of zero means the file has exactly one level.
        int levels = (int)Math.Max(levelCount, 1u);
        if (span.Length < HeaderSize + (levels * LevelIndexSize))
        {
            throw new InvalidDataException($"A KTX2 with {levels} levels needs a level index of {levels * LevelIndexSize} bytes.");
        }

        ulong levelOffset = BinaryPrimitives.ReadUInt64LittleEndian(span[HeaderSize..]);
        ulong levelLength = BinaryPrimitives.ReadUInt64LittleEndian(span[(HeaderSize + 8)..]);
        ulong levelUncompressed = BinaryPrimitives.ReadUInt64LittleEndian(span[(HeaderSize + 16)..]);

        if (levelLength == 0)
        {
            throw new InvalidDataException("The KTX2's largest level is empty.");
        }

        if (levelOffset + levelLength > (ulong)span.Length)
        {
            // The KVD and SGD sections may sit between the index and the pixels, so offsets are believed only when
            // they land inside the file.
            throw new InvalidDataException(
                $"The KTX2's largest level claims bytes {levelOffset}..{levelOffset + levelLength} of a {span.Length}-byte file.");
        }

        if (dfdLength > 0 && dfdOffset + dfdLength > (ulong)span.Length)
        {
            throw new InvalidDataException("The KTX2's data-format descriptor points past the end of the file.");
        }

        if (sgdOffset > 0 && sgdOffset > (ulong)span.Length)
        {
            throw new InvalidDataException("The KTX2's supercompression global data points past the end of the file.");
        }

        if (levelUncompressed != 0 && levelUncompressed < levelLength)
        {
            throw new InvalidDataException("The KTX2 says its level decompresses to fewer bytes than it holds.");
        }

        ReadOnlySpan<byte> payload = span.Slice((int)levelOffset, (int)levelLength);
        byte[] rgba = DecodeLevel(vkFormat, payload, (int)width, (int)height);

        if (flipVertical)
        {
            Flip(rgba, (int)width, (int)height);
        }

        return new ImageData { Data = rgba, Width = (int)width, Height = (int)height };
    }

    /// <summary>A short description of what a file is, for a log line — format, size, levels and scheme.</summary>
    /// <param name="file">The whole file.</param>
    /// <returns>One line, or a description of why the file could not be read.</returns>
    public static string Describe(ReadOnlyMemory<byte> file)
    {
        ReadOnlySpan<byte> span = file.Span;
        if (span.Length < HeaderSize || !Is(span))
        {
            return "not a KTX2";
        }

        uint vkFormat = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
        uint faces = BinaryPrimitives.ReadUInt32LittleEndian(span[36..]);
        uint levelCount = BinaryPrimitives.ReadUInt32LittleEndian(span[40..]);
        uint scheme = BinaryPrimitives.ReadUInt32LittleEndian(span[44..]);

        return $"{NameOf(vkFormat)} {width}×{height}, {Math.Max(levelCount, 1u)} level(s), {faces} face(s), " +
            $"scheme {scheme}";
    }

    private static byte[] DecodeLevel(uint vkFormat, ReadOnlySpan<byte> payload, int width, int height)
    {
        if (BlockOf(vkFormat) is { } block)
        {
            int needed = BcTexture.EncodedSize(block, width, height);
            if (payload.Length < needed)
            {
                throw new InvalidDataException(
                    $"A {NameOf(vkFormat)} level of {width}×{height} needs {needed} bytes; the file holds {payload.Length}.");
            }

            // BC1_RGBA may use a transparent index; BC1_RGB may not (its fourth colour is opaque black), and BC2/BC3
            // always interpolate four colours whatever order their endpoints are in.
            BcAlpha alpha = vkFormat switch
            {
                FormatBc1RgbaUnorm or FormatBc1RgbaSrgb => BcAlpha.CutOut,
                FormatBc1RgbUnorm or FormatBc1RgbSrgb => BcAlpha.Opaque,
                _ => BcAlpha.FourColours,
            };

            return BcTexture.Decode(block, payload, width, height, IsSrgb(vkFormat), alpha);
        }

        (int red, int green, int blue, int alphaChannels) = Channels(vkFormat);
        int perPixel = red + green + blue + alphaChannels;
        long neededBytes = (long)width * height * perPixel;
        if (payload.Length < neededBytes)
        {
            throw new InvalidDataException(
                $"A {NameOf(vkFormat)} level of {width}×{height} needs {neededBytes} bytes; the file holds {payload.Length}.");
        }

        byte[] rgba = new byte[width * height * 4];
        bool blueFirst = vkFormat is FormatB8G8R8Unorm or FormatB8G8R8Srgb or FormatB8G8R8A8Unorm or FormatB8G8R8A8Srgb;
        bool grey = perPixel <= 2 && green == 0 && blue == 0;

        for (int pixel = 0; pixel < width * height; pixel++)
        {
            ReadOnlySpan<byte> source = payload.Slice(pixel * perPixel, perPixel);
            int at = pixel * 4;
            if (grey)
            {
                // One channel is a mask or a height: reading it as grey is what a material expects of it.
                rgba[at] = source[0];
                rgba[at + 1] = source[0];
                rgba[at + 2] = source[0];
                rgba[at + 3] = alphaChannels > 0 ? source[1] : (byte)255;
                continue;
            }

            if (perPixel == 2)
            {
                // Two channels are a normal's X and Y: red and green, with nothing invented for blue.
                rgba[at] = source[0];
                rgba[at + 1] = source[1];
                rgba[at + 2] = 0;
                rgba[at + 3] = 255;
                continue;
            }

            rgba[at] = blueFirst ? source[2] : source[0];
            rgba[at + 1] = source[1];
            rgba[at + 2] = blueFirst ? source[0] : source[2];
            rgba[at + 3] = alphaChannels > 0 ? source[3] : (byte)255;
        }

        return rgba;
    }

    private static BlockCompression? BlockOf(uint vkFormat) => vkFormat switch
    {
        FormatBc1RgbUnorm or FormatBc1RgbSrgb or FormatBc1RgbaUnorm or FormatBc1RgbaSrgb => BlockCompression.Bc1,
        FormatBc2Unorm or FormatBc2Srgb => BlockCompression.Bc2,
        FormatBc3Unorm or FormatBc3Srgb => BlockCompression.Bc3,
        FormatBc4Unorm => BlockCompression.Bc4,
        FormatBc5Unorm => BlockCompression.Bc5,
        FormatBc4Snorm or FormatBc5Snorm => throw new NotSupportedException(
            $"{NameOf(vkFormat)} is a signed block format, and this decoder writes unsigned channels; its negative " +
            "values would read as large positives. Re-export it as the UNORM variant."),
        FormatBc6hUfloat or FormatBc6hSfloat => throw new NotSupportedException(
            "This KTX2 is BC6H, an HDR format whose decode needs the specification's subset tables. Nothing in the " +
            "engine reads HDR texture data yet."),
        FormatBc7Unorm or FormatBc7Srgb => throw new NotSupportedException(
            "This KTX2 is BC7, whose decode needs the specification's subset-pattern tables — a decoder that guesses " +
            "at them produces plausible garbage. Re-export it as BC1/BC3 (opaque or alpha-cut-out art), BC5 (normals) " +
            "or RGBA8."),
        >= FormatEtc2First and <= FormatEtc2Last => throw new NotSupportedException(
            "This KTX2 is ETC2, which this build's renderers never upload. Transcode it to BCn or RGBA8."),
        >= FormatAstcFirst and <= FormatAstcLast => throw new NotSupportedException(
            "This KTX2 is ASTC, which this build's renderers never upload. Transcode it to BCn or RGBA8."),
        FormatUndefined => throw new NotSupportedException(
            "This KTX2 names no Vulkan format: its payload's format is only in the data-format descriptor, which is how " +
            "Basis-supercompressed files look. Decoding it needs the Basis transcoder."),
        _ => null,
    };

    private static (int Red, int Green, int Blue, int Alpha) Channels(uint vkFormat) => true switch
    {
        _ when vkFormat is FormatR8Unorm or FormatR8Srgb => (1, 0, 0, 0),
        _ when vkFormat is FormatR8G8Unorm or FormatR8G8Srgb => (1, 1, 0, 0),
        _ when vkFormat is FormatR8G8B8Unorm or FormatR8G8B8Srgb or FormatB8G8R8Unorm or FormatB8G8R8Srgb => (1, 1, 1, 0),
        _ when vkFormat is FormatR8G8B8A8Unorm or FormatR8G8B8A8Srgb or FormatB8G8R8A8Unorm or FormatB8G8R8A8Srgb
            => (1, 1, 1, 1),
        _ => throw new NotSupportedException(
            $"This KTX2 uses {NameOf(vkFormat)}, a format this build does not decode. It reads RGBA8, BGRA8, RGB8, BGR8, " +
            "R8G8, R8 and the BC1/BC2/BC3/BC4/BC5 block formats."),
    };

    private static bool IsSrgb(uint vkFormat) => vkFormat is FormatR8Srgb or FormatR8G8Srgb or FormatR8G8B8Srgb
        or FormatB8G8R8Srgb or FormatR8G8B8A8Srgb or FormatB8G8R8A8Srgb or FormatBc1RgbSrgb or FormatBc1RgbaSrgb
        or FormatBc2Srgb or FormatBc3Srgb;

    private static string NameOf(uint vkFormat) => vkFormat switch
    {
        FormatUndefined => "VK_FORMAT_UNDEFINED",
        FormatR8Unorm => "VK_FORMAT_R8_UNORM",
        FormatR8Srgb => "VK_FORMAT_R8_SRGB",
        FormatR8G8Unorm => "VK_FORMAT_R8G8_UNORM",
        FormatR8G8Srgb => "VK_FORMAT_R8G8_SRGB",
        FormatR8G8B8Unorm => "VK_FORMAT_R8G8B8_UNORM",
        FormatR8G8B8Srgb => "VK_FORMAT_R8G8B8_SRGB",
        FormatB8G8R8Unorm => "VK_FORMAT_B8G8R8_UNORM",
        FormatB8G8R8Srgb => "VK_FORMAT_B8G8R8_SRGB",
        FormatR8G8B8A8Unorm => "VK_FORMAT_R8G8B8A8_UNORM",
        FormatR8G8B8A8Srgb => "VK_FORMAT_R8G8B8A8_SRGB",
        FormatB8G8R8A8Unorm => "VK_FORMAT_B8G8R8A8_UNORM",
        FormatB8G8R8A8Srgb => "VK_FORMAT_B8G8R8A8_SRGB",
        FormatBc1RgbUnorm => "VK_FORMAT_BC1_RGB_UNORM",
        FormatBc1RgbSrgb => "VK_FORMAT_BC1_RGB_SRGB",
        FormatBc1RgbaUnorm => "VK_FORMAT_BC1_RGBA_UNORM",
        FormatBc1RgbaSrgb => "VK_FORMAT_BC1_RGBA_SRGB",
        FormatBc2Unorm => "VK_FORMAT_BC2_UNORM",
        FormatBc2Srgb => "VK_FORMAT_BC2_SRGB",
        FormatBc3Unorm => "VK_FORMAT_BC3_UNORM",
        FormatBc3Srgb => "VK_FORMAT_BC3_SRGB",
        FormatBc4Unorm => "VK_FORMAT_BC4_UNORM",
        FormatBc4Snorm => "VK_FORMAT_BC4_SNORM",
        FormatBc5Unorm => "VK_FORMAT_BC5_UNORM",
        FormatBc5Snorm => "VK_FORMAT_BC5_SNORM",
        FormatBc6hUfloat => "VK_FORMAT_BC6H_UFLOAT",
        FormatBc6hSfloat => "VK_FORMAT_BC6H_SFLOAT",
        FormatBc7Unorm => "VK_FORMAT_BC7_UNORM",
        FormatBc7Srgb => "VK_FORMAT_BC7_SRGB",
        >= FormatEtc2First and <= FormatEtc2Last => "an ETC2 format",
        >= FormatAstcFirst and <= FormatAstcLast => "an ASTC format",
        _ => $"Vulkan format {vkFormat}",
    };

    // Rows are swapped in place, one spare row at a time; the file's first row is the top one, which is the order PNG
    // decoding already produces on the far side of StbImage's flip.
    private static void Flip(byte[] rgba, int width, int height)
    {
        int stride = width * 4;
        byte[] scratch = new byte[stride];

        for (int y = 0; y < height / 2; y++)
        {
            Span<byte> top = rgba.AsSpan(y * stride, stride);
            Span<byte> bottom = rgba.AsSpan((height - 1 - y) * stride, stride);
            top.CopyTo(scratch);
            bottom.CopyTo(top);
            scratch.CopyTo(bottom);
        }
    }

    /// <summary>What this reader takes, for a message that has to tell somebody what to re-export as.</summary>
    public const string Supported =
        "RGBA8, BGRA8, RGB8, BGR8, R8G8, R8, BC1, BC2, BC3, BC4_UNORM and BC5_UNORM";
}
