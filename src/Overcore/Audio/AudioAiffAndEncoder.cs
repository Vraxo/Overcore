using System.Buffers.Binary;
using System.Text;

namespace Overcore.Audio;

/// <summary>
/// Decoder for Apple AIFF and AIFF-C (<c>.aif</c>, <c>.aiff</c>, <c>.aifc</c>) files:
/// big-endian 8/16/24/32-bit PCM, little-endian <c>sowt</c> PCM, and IEEE <c>fl32</c>/<c>fl64</c>.
/// </summary>
public sealed class AiffAudioDecoder : IAudioFormatDecoder
{
    public string Name => "AIFF/AIFC";

    public bool CanDecode(string pathHint, ReadOnlySpan<byte> header)
    {
        if (header.Length >= 12)
        {
            bool isForm = header[0] == 'F' && header[1] == 'O' && header[2] == 'R' && header[3] == 'M';
            bool isAiff = header[8] == 'A' && header[9] == 'I' && header[10] == 'F' && (header[11] == 'F' || header[11] == 'C');
            if (isForm && isAiff) return true;
        }

        string ext = Path.GetExtension(pathHint ?? string.Empty);
        return ext.Equals(".aif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".aiff", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".aifc", StringComparison.OrdinalIgnoreCase);
    }

    public AudioDecodedData Decode(Stream stream, string pathHint)
    {
        Span<byte> header = stackalloc byte[12];
        if (stream.Read(header) < 12)
        {
            throw new InvalidDataException("Stream is too short to contain an AIFF header.");
        }

        string form = Encoding.ASCII.GetString(header[..4]);
        string kind = Encoding.ASCII.GetString(header.Slice(8, 4));
        if (form != "FORM" || kind is not ("AIFF" or "AIFC"))
        {
            throw new NotSupportedException($"Invalid AIFF signature '{form}/{kind}'.");
        }

        bool hasComm = false;
        bool hasSsnd = false;
        int channels = 0;
        int sampleRate = 0;
        int bitsPerSample = 0;
        uint numSampleFrames = 0;
        string compression = "NONE";
        long dataOffset = 0;
        long dataLength = 0;

        Span<byte> chunkHeader = stackalloc byte[8];
        while (stream.Position + 8 <= stream.Length)
        {
            if (stream.Read(chunkHeader) < 8) break;
            string id = Encoding.ASCII.GetString(chunkHeader[..4]);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader.Slice(4, 4));
            long start = stream.Position;

            if (id == "COMM" && size >= 18)
            {
                byte[] comm = WavAudioDecoder.ReadExactBytes(stream, (int)Math.Min(size, 64));
                channels = BinaryPrimitives.ReadInt16BigEndian(comm.AsSpan(0, 2));
                numSampleFrames = BinaryPrimitives.ReadUInt32BigEndian(comm.AsSpan(2, 4));
                bitsPerSample = BinaryPrimitives.ReadInt16BigEndian(comm.AsSpan(6, 2));
                sampleRate = (int)Math.Round(ReadExtended80(comm.AsSpan(8, 10)));
                if (kind == "AIFC" && comm.Length >= 22)
                {
                    compression = Encoding.ASCII.GetString(comm, 18, 4);
                }

                hasComm = true;
            }
            else if (id == "SSND" && size >= 8)
            {
                Span<byte> ssnd = stackalloc byte[8];
                _ = stream.Read(ssnd);
                uint offset = BinaryPrimitives.ReadUInt32BigEndian(ssnd[..4]);
                dataOffset = start + 8 + offset;
                dataLength = Math.Max(0, Math.Min((long)size - 8 - offset, stream.Length - dataOffset));
                hasSsnd = true;
            }

            long next = start + size + (size & 1L);
            if (next < start || next > stream.Length) break;
            stream.Position = next;
        }

        if (!hasComm || !hasSsnd)
        {
            throw new InvalidDataException("AIFF file is missing a required 'COMM' or 'SSND' chunk.");
        }

        if (channels <= 0 || channels > 8 || sampleRate <= 0)
        {
            throw new InvalidDataException($"Invalid AIFF format ({channels}ch @ {sampleRate} Hz).");
        }

        int bytesPerSample = (bitsPerSample + 7) / 8;
        int frameBytes = bytesPerSample * channels;
        long frames = Math.Min(numSampleFrames, dataLength / Math.Max(1, frameBytes));
        stream.Position = dataOffset;
        byte[] raw = WavAudioDecoder.ReadExactBytes(stream, checked((int)(frames * frameBytes)));
        float[] samples = new float[checked((int)(frames * channels))];

        if (compression is "fl32" or "FL32")
        {
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = AudioMath.Sanitize(BinaryPrimitives.ReadSingleBigEndian(raw.AsSpan(i * 4, 4)));
            }
        }
        else if (compression is "fl64" or "FL64")
        {
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = AudioMath.Sanitize((float)BinaryPrimitives.ReadDoubleBigEndian(raw.AsSpan(i * 8, 8)));
            }
        }
        else if (compression == "sowt")
        {
            WavAudioDecoder.DecodeSampleBlock(raw, samples, WavAudioDecoder.FormatPcm, bitsPerSample);
        }
        else if (compression is "NONE" or "twos")
        {
            DecodeBigEndianPcm(raw, samples, bitsPerSample);
        }
        else
        {
            throw new NotSupportedException($"Unsupported AIFC compression '{compression}'.");
        }

        return new AudioDecodedData(samples, channels, sampleRate, $"{kind} {compression} {bitsPerSample}-bit {channels}ch");
    }

    private static void DecodeBigEndianPcm(ReadOnlySpan<byte> raw, Span<float> dst, int bits)
    {
        switch (bits)
        {
            case 8:
                for (int i = 0; i < dst.Length; i++) dst[i] = (sbyte)raw[i] / 128f;
                break;
            case 16:
                for (int i = 0; i < dst.Length; i++) dst[i] = BinaryPrimitives.ReadInt16BigEndian(raw.Slice(i * 2, 2)) / 32768f;
                break;
            case 24:
                for (int i = 0; i < dst.Length; i++)
                {
                    int o = i * 3;
                    int v = (raw[o] << 16) | (raw[o + 1] << 8) | raw[o + 2];
                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                    dst[i] = v / 8388608f;
                }
                break;
            case 32:
                for (int i = 0; i < dst.Length; i++) dst[i] = (float)(BinaryPrimitives.ReadInt32BigEndian(raw.Slice(i * 4, 4)) / 2147483648.0);
                break;
            default:
                throw new NotSupportedException($"Unsupported AIFF PCM bit depth: {bits}.");
        }
    }

    internal static double ReadExtended80(ReadOnlySpan<byte> bytes)
    {
        int sign = (bytes[0] & 0x80) != 0 ? -1 : 1;
        int exponent = ((bytes[0] & 0x7F) << 8) | bytes[1];
        ulong mantissa = BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(2, 8));
        if (exponent == 0 && mantissa == 0) return 0d;
        if (exponent == 0x7FFF) return double.NaN;
        return sign * Math.ScaleB((double)mantissa, exponent - 16383 - 63);
    }
}

/// <summary>Utility for writing float32 audio buffers to standard RIFF/WAVE files (offline bounce & tests).</summary>
public static class WavEncoder
{
    public static byte[] EncodePcm16(ReadOnlySpan<float> interleavedSamples, int channels, int sampleRate)
    {
        using MemoryStream ms = new();
        WritePcm16(ms, interleavedSamples, channels, sampleRate);
        return ms.ToArray();
    }

    public static void WritePcm16(Stream stream, ReadOnlySpan<float> interleavedSamples, int channels, int sampleRate)
    {
        int dataBytes = interleavedSamples.Length * 2;
        WriteHeader(stream, WavAudioDecoder.FormatPcm, channels, sampleRate, 16, dataBytes);
        byte[] buf = new byte[dataBytes];
        for (int i = 0; i < interleavedSamples.Length; i++)
        {
            float clamped = Math.Clamp(AudioMath.Sanitize(interleavedSamples[i]), -1f, 1f);
            short sample = (short)Math.Clamp((int)MathF.Round(clamped * 32767f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(i * 2, 2), sample);
        }

        stream.Write(buf, 0, buf.Length);
    }

    public static byte[] EncodeFloat32(ReadOnlySpan<float> interleavedSamples, int channels, int sampleRate)
    {
        using MemoryStream ms = new();
        WriteFloat32(ms, interleavedSamples, channels, sampleRate);
        return ms.ToArray();
    }

    public static void WriteFloat32(Stream stream, ReadOnlySpan<float> interleavedSamples, int channels, int sampleRate)
    {
        int dataBytes = interleavedSamples.Length * 4;
        WriteHeader(stream, WavAudioDecoder.FormatIeeeFloat, channels, sampleRate, 32, dataBytes);
        byte[] buf = new byte[dataBytes];
        for (int i = 0; i < interleavedSamples.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4, 4), AudioMath.Sanitize(interleavedSamples[i]));
        }

        stream.Write(buf, 0, buf.Length);
    }

    private static void WriteHeader(Stream stream, ushort formatTag, int channels, int sampleRate, short bitsPerSample, int dataBytes)
    {
        using BinaryWriter writer = new(stream, Encoding.ASCII, leaveOpen: true);
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        int byteRate = sampleRate * blockAlign;
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write(formatTag);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataBytes);
    }
}
