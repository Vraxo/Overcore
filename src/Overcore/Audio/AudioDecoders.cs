using System.Buffers.Binary;
using System.Text;

namespace Overcore.Audio;

/// <summary>
/// Readable, seekable source of interleaved float32 audio frames in <c>[-1, +1]</c>.
/// Used both for in-memory clips and disk/bundle-backed streaming music tracks.
/// </summary>
public interface IAudioSampleStream : IDisposable
{
    int Channels { get; }
    int SampleRate { get; }
    long TotalFrames { get; }
    long PositionFrames { get; }

    /// <summary>
    /// Reads up to <c>interleavedBuffer.Length / Channels</c> frames into <paramref name="interleavedBuffer"/>.
    /// Returns the number of frames read (<c>0</c> at end-of-stream).
    /// </summary>
    int ReadFrames(Span<float> interleavedBuffer);

    /// <summary>Repositions the read cursor to <paramref name="frame"/>, clamped to <c>[0, TotalFrames]</c>.</summary>
    void SeekFrame(long frame);
}

/// <summary>Zero-copy stream reader over an in-memory interleaved float32 array.</summary>
public sealed class MemoryAudioSampleStream : IAudioSampleStream
{
    private readonly float[] _samples;
    private long _positionFrames;

    public MemoryAudioSampleStream(float[] samples, int channels, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

        _samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
        TotalFrames = samples.Length / channels;
    }

    public int Channels { get; }
    public int SampleRate { get; }
    public long TotalFrames { get; }
    public long PositionFrames => _positionFrames;

    public int ReadFrames(Span<float> interleavedBuffer)
    {
        int requested = interleavedBuffer.Length / Channels;
        if (requested <= 0 || _positionFrames >= TotalFrames)
        {
            return 0;
        }

        int available = (int)Math.Min(requested, TotalFrames - _positionFrames);
        int srcOffset = (int)(_positionFrames * Channels);
        int sampleCount = available * Channels;
        _samples.AsSpan(srcOffset, sampleCount).CopyTo(interleavedBuffer);
        _positionFrames += available;
        return available;
    }

    public void SeekFrame(long frame) =>
        _positionFrames = Math.Clamp(frame, 0L, TotalFrames);

    public void Dispose()
    {
    }
}

/// <summary>Decoded PCM audio payload returned by an <see cref="IAudioFormatDecoder"/>.</summary>
public sealed record AudioDecodedData(
    float[] Samples,
    int Channels,
    int SampleRate,
    string FormatDescription)
{
    public int FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
}

/// <summary>
/// Pluggable audio codec contract. Built-in decoders cover WAV/RF64 and AIFF/AIFC; projects can register
/// additional decoders (such as Ogg Vorbis, MP3, or FLAC) via <see cref="AudioDecoderRegistry.Register"/>.
/// </summary>
public interface IAudioFormatDecoder
{
    string Name { get; }

    /// <summary>Returns true if this decoder handles the given path extension or leading header bytes.</summary>
    bool CanDecode(string pathHint, ReadOnlySpan<byte> header);

    /// <summary>Decodes the entire stream into interleaved float32 PCM.</summary>
    AudioDecodedData Decode(Stream stream, string pathHint);

    /// <summary>
    /// Opens a streaming reader owning <paramref name="stream"/>. Return <c>null</c> if the format requires full decode.
    /// </summary>
    IAudioSampleStream? TryOpenStream(Stream stream, string pathHint) => null;
}

/// <summary>
/// Global codec registry consulted by <see cref="Core.AudioLoader"/>.
/// Custom decoders registered later take precedence over built-ins.
/// </summary>
public static class AudioDecoderRegistry
{
    private static readonly object Gate = new();
    private static readonly List<IAudioFormatDecoder> CustomDecoders = [];
    private static readonly IAudioFormatDecoder[] BuiltInDecoders =
    [
        new WavAudioDecoder(),
        new AiffAudioDecoder()
    ];

    public static void Register(IAudioFormatDecoder decoder)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        lock (Gate)
        {
            CustomDecoders.RemoveAll(existing => ReferenceEquals(existing, decoder));
            CustomDecoders.Insert(0, decoder);
        }
    }

    public static bool Unregister(IAudioFormatDecoder decoder)
    {
        lock (Gate)
        {
            return CustomDecoders.Remove(decoder);
        }
    }

    public static IReadOnlyList<IAudioFormatDecoder> GetDecoders()
    {
        lock (Gate)
        {
            return [.. CustomDecoders, .. BuiltInDecoders];
        }
    }

    public static AudioDecodedData Decode(Stream stream, string pathHint = "")
    {
        ArgumentNullException.ThrowIfNull(stream);
        Stream seekable = EnsureSeekable(stream, out bool ownsCopy);
        try
        {
            Span<byte> header = stackalloc byte[16];
            long start = seekable.Position;
            int read = seekable.Read(header);
            seekable.Position = start;
            ReadOnlySpan<byte> headerSlice = header[..read];

            IAudioFormatDecoder decoder = FindDecoderOrThrow(pathHint, headerSlice);
            return decoder.Decode(seekable, pathHint);
        }
        finally
        {
            if (ownsCopy)
            {
                seekable.Dispose();
            }
        }
    }

    public static IAudioSampleStream? TryOpenStream(Stream stream, string pathHint = "")
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[16];
        long start = stream.Position;
        int read = stream.Read(header);
        stream.Position = start;

        IAudioFormatDecoder decoder = FindDecoderOrThrow(pathHint, header[..read]);
        return decoder.TryOpenStream(stream, pathHint);
    }

    private static IAudioFormatDecoder FindDecoderOrThrow(string pathHint, ReadOnlySpan<byte> header)
    {
        foreach (IAudioFormatDecoder decoder in GetDecoders())
        {
            if (decoder.CanDecode(pathHint, header))
            {
                return decoder;
            }
        }

        string ext = Path.GetExtension(pathHint ?? string.Empty).ToLowerInvariant();
        if (ext is ".ogg" or ".mp3" or ".flac" or ".opus")
        {
            throw new NotSupportedException(
                $"No decoder registered for compressed audio format '{ext}'. " +
                "Built-in decoders support WAV/RF64 (PCM, IEEE float, G.711 µ-law/A-law, IMA ADPCM) and AIFF/AIFC. " +
                "Register a plugin codec via AudioDecoderRegistry.Register(IAudioFormatDecoder).");
        }

        throw new NotSupportedException(
            $"Unsupported audio format for '{(string.IsNullOrEmpty(pathHint) ? "<stream>" : pathHint)}'.");
    }

    private static Stream EnsureSeekable(Stream source, out bool ownsCopy)
    {
        if (source.CanSeek)
        {
            ownsCopy = false;
            return source;
        }

        MemoryStream copy = new();
        source.CopyTo(copy);
        copy.Position = 0;
        ownsCopy = true;
        return copy;
    }
}

/// <summary>
/// Full RIFF/WAVE and RF64 decoder supporting arbitrary pre-format metadata chunks (<c>JUNK</c>, <c>bext</c>,
/// <c>LIST</c>, <c>fact</c>, etc.), odd-byte chunk padding, <c>WAVE_FORMAT_EXTENSIBLE</c>, 8/16/24/32-bit PCM,
/// 32/64-bit IEEE float, G.711 A-law/µ-law, IMA ADPCM, and seekable disk streaming.
/// </summary>
public sealed class WavAudioDecoder : IAudioFormatDecoder
{
    internal const ushort FormatPcm = 0x0001;
    internal const ushort FormatIeeeFloat = 0x0003;
    internal const ushort FormatALaw = 0x0006;
    internal const ushort FormatMuLaw = 0x0007;
    internal const ushort FormatImaAdpcm = 0x0011;
    internal const ushort FormatExtensible = 0xFFFE;

    private static readonly Guid SubFormatPcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubFormatIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubFormatALaw = new("00000006-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubFormatMuLaw = new("00000007-0000-0010-8000-00aa00389b71");

    private static readonly int[] ImaIndexTable = [-1, -1, -1, -1, 2, 4, 6, 8];
    private static readonly int[] ImaStepTable =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31,
        34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
        157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658,
        724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
        3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
        15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    ];

    public string Name => "WAV/RF64";

    public bool CanDecode(string pathHint, ReadOnlySpan<byte> header)
    {
        if (header.Length >= 12)
        {
            bool isRiff = header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F';
            bool isRf64 = header[0] == 'R' && header[1] == 'F' && header[2] == '6' && header[3] == '4';
            bool isWave = header[8] == 'W' && header[9] == 'A' && header[10] == 'V' && header[11] == 'E';
            if ((isRiff || isRf64) && isWave)
            {
                return true;
            }
        }

        string ext = Path.GetExtension(pathHint ?? string.Empty);
        return ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".wave", StringComparison.OrdinalIgnoreCase);
    }

    public AudioDecodedData Decode(Stream stream, string pathHint)
    {
        WavHeader info = ParseHeader(stream);
        stream.Position = info.DataOffset;

        if (info.FormatTag == FormatImaAdpcm)
        {
            byte[] raw = ReadExactBytes(stream, checked((int)info.DataLength));
            float[] decoded = DecodeImaAdpcm(raw, info);
            return new AudioDecodedData(decoded, info.Channels, info.SampleRate, $"WAV IMA-ADPCM {info.Channels}ch");
        }

        int bytesPerSample = info.BitsPerSample / 8;
        int frameBytes = bytesPerSample * info.Channels;
        if (frameBytes <= 0)
        {
            throw new InvalidDataException($"Invalid WAV bit depth ({info.BitsPerSample}) or channel count ({info.Channels}).");
        }

        long frameCount = info.DataLength / frameBytes;
        byte[] bytes = ReadExactBytes(stream, checked((int)(frameCount * frameBytes)));
        float[] samples = new float[checked((int)(frameCount * info.Channels))];
        DecodeSampleBlock(bytes, samples, info.FormatTag, info.BitsPerSample);

        string desc = $"WAV {DescribeFormat(info.FormatTag)} {info.BitsPerSample}-bit {info.Channels}ch";
        return new AudioDecodedData(samples, info.Channels, info.SampleRate, desc);
    }

    public IAudioSampleStream? TryOpenStream(Stream stream, string pathHint)
    {
        WavHeader info = ParseHeader(stream);
        if (info.FormatTag == FormatImaAdpcm)
        {
            return null;
        }

        return new WavSampleStream(stream, info);
    }

    internal readonly record struct WavHeader(
        ushort FormatTag,
        int Channels,
        int SampleRate,
        int BitsPerSample,
        int BlockAlign,
        int SamplesPerBlock,
        long DataOffset,
        long DataLength,
        long FactSampleLength);

    internal static WavHeader ParseHeader(Stream stream)
    {
        using BinaryReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
        if (stream.Length - stream.Position < 12)
        {
            throw new InvalidDataException("Stream is too short to contain a WAV header.");
        }

        string container = new(reader.ReadChars(4));
        if (container is not ("RIFF" or "RF64"))
        {
            throw new NotSupportedException($"Expected RIFF/RF64 header, found '{container}'.");
        }

        _ = reader.ReadUInt32();
        string wave = new(reader.ReadChars(4));
        if (wave != "WAVE")
        {
            throw new NotSupportedException($"Expected WAVE signature, found '{wave}'.");
        }

        bool hasFmt = false;
        bool hasData = false;
        ushort formatTag = 0;
        int channels = 0;
        int sampleRate = 0;
        int bitsPerSample = 0;
        int blockAlign = 0;
        int samplesPerBlock = 0;
        long dataOffset = 0;
        long dataLength = 0;
        long rf64DataSize = -1;
        long factSamples = -1;

        while (stream.Position + 8 <= stream.Length)
        {
            string chunkId = new(reader.ReadChars(4));
            uint rawSize = reader.ReadUInt32();
            long chunkStart = stream.Position;
            long chunkSize = rawSize;

            if (chunkId == "ds64" && rawSize >= 24)
            {
                _ = reader.ReadInt64(); // riffSize
                rf64DataSize = reader.ReadInt64();
                _ = reader.ReadInt64(); // sampleCount
            }
            else if (chunkId == "fmt ")
            {
                if (rawSize < 16)
                {
                    throw new InvalidDataException($"WAV 'fmt ' chunk is truncated ({rawSize} bytes).");
                }

                formatTag = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                sampleRate = reader.ReadInt32();
                _ = reader.ReadInt32(); // byteRate
                blockAlign = reader.ReadUInt16();
                bitsPerSample = reader.ReadUInt16();

                if (rawSize >= 18)
                {
                    ushort cbSize = reader.ReadUInt16();
                    if (formatTag == FormatImaAdpcm && cbSize >= 2 && rawSize >= 20)
                    {
                        samplesPerBlock = reader.ReadUInt16();
                    }
                    else if (formatTag == FormatExtensible && cbSize >= 22 && rawSize >= 40)
                    {
                        _ = reader.ReadUInt16(); // validBitsPerSample
                        _ = reader.ReadUInt32(); // channelMask
                        byte[] guidBytes = reader.ReadBytes(16);
                        Guid subFormat = new(guidBytes);
                        formatTag = subFormat == SubFormatPcm ? FormatPcm
                            : subFormat == SubFormatIeeeFloat ? FormatIeeeFloat
                            : subFormat == SubFormatALaw ? FormatALaw
                            : subFormat == SubFormatMuLaw ? FormatMuLaw
                            : throw new NotSupportedException($"Unsupported WAVE_FORMAT_EXTENSIBLE subformat '{subFormat}'.");
                    }
                }

                hasFmt = true;
            }
            else if (chunkId == "fact" && rawSize >= 4)
            {
                factSamples = reader.ReadUInt32();
            }
            else if (chunkId == "data")
            {
                if (container == "RF64" && rawSize == uint.MaxValue && rf64DataSize >= 0)
                {
                    chunkSize = rf64DataSize;
                }

                dataOffset = chunkStart;
                dataLength = Math.Min(chunkSize, stream.Length - chunkStart);
                hasData = true;
            }

            long next = chunkStart + chunkSize + (chunkSize & 1L);
            if (next < chunkStart || next > stream.Length)
            {
                break;
            }

            stream.Position = next;
        }

        if (!hasFmt || !hasData)
        {
            throw new InvalidDataException("WAV file is missing a required 'fmt ' or 'data' chunk.");
        }

        if (channels <= 0 || channels > 8)
        {
            throw new NotSupportedException($"Unsupported WAV channel count: {channels}.");
        }

        if (sampleRate <= 0)
        {
            throw new InvalidDataException($"Invalid WAV sample rate: {sampleRate}.");
        }

        ValidateFormat(formatTag, bitsPerSample);

        return new WavHeader(
            formatTag, channels, sampleRate, bitsPerSample, blockAlign,
            samplesPerBlock, dataOffset, dataLength, factSamples);
    }

    private static void ValidateFormat(ushort formatTag, int bitsPerSample)
    {
        bool supported = formatTag switch
        {
            FormatPcm => bitsPerSample is 8 or 16 or 24 or 32,
            FormatIeeeFloat => bitsPerSample is 32 or 64,
            FormatALaw or FormatMuLaw => bitsPerSample == 8,
            FormatImaAdpcm => bitsPerSample == 4,
            _ => false
        };

        if (!supported)
        {
            throw new NotSupportedException(
                $"Unsupported WAV format tag 0x{formatTag:X4} with {bitsPerSample} bits per sample.");
        }
    }

    internal static void DecodeSampleBlock(
        ReadOnlySpan<byte> source,
        Span<float> destination,
        ushort formatTag,
        int bitsPerSample)
    {
        switch (formatTag)
        {
            case FormatPcm when bitsPerSample == 8:
                for (int i = 0; i < destination.Length; i++)
                {
                    destination[i] = (source[i] - 128) / 128f;
                }
                break;

            case FormatPcm when bitsPerSample == 16:
                for (int i = 0; i < destination.Length; i++)
                {
                    short s = BinaryPrimitives.ReadInt16LittleEndian(source.Slice(i * 2, 2));
                    destination[i] = s / 32768f;
                }
                break;

            case FormatPcm when bitsPerSample == 24:
                for (int i = 0; i < destination.Length; i++)
                {
                    int o = i * 3;
                    int raw = source[o] | (source[o + 1] << 8) | (source[o + 2] << 16);
                    if ((raw & 0x800000) != 0) raw |= unchecked((int)0xFF000000);
                    destination[i] = raw / 8388608f;
                }
                break;

            case FormatPcm when bitsPerSample == 32:
                for (int i = 0; i < destination.Length; i++)
                {
                    int raw = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(i * 4, 4));
                    destination[i] = (float)(raw / 2147483648.0);
                }
                break;

            case FormatIeeeFloat when bitsPerSample == 32:
                for (int i = 0; i < destination.Length; i++)
                {
                    float f = BinaryPrimitives.ReadSingleLittleEndian(source.Slice(i * 4, 4));
                    destination[i] = AudioMath.Sanitize(f);
                }
                break;

            case FormatIeeeFloat when bitsPerSample == 64:
                for (int i = 0; i < destination.Length; i++)
                {
                    double d = BinaryPrimitives.ReadDoubleLittleEndian(source.Slice(i * 8, 8));
                    destination[i] = AudioMath.Sanitize((float)d);
                }
                break;

            case FormatMuLaw:
                for (int i = 0; i < destination.Length; i++)
                {
                    destination[i] = DecodeMuLaw(source[i]);
                }
                break;

            case FormatALaw:
                for (int i = 0; i < destination.Length; i++)
                {
                    destination[i] = DecodeALaw(source[i]);
                }
                break;

            default:
                throw new NotSupportedException($"Unsupported WAV format 0x{formatTag:X4}/{bitsPerSample}-bit.");
        }
    }

    private static float[] DecodeImaAdpcm(ReadOnlySpan<byte> data, WavHeader info)
    {
        int ch = info.Channels;
        int blockAlign = info.BlockAlign;
        if (blockAlign < ch * 4)
        {
            throw new InvalidDataException($"Invalid IMA ADPCM blockAlign {blockAlign} for {ch} channel(s).");
        }

        int blockCount = data.Length / blockAlign;
        int samplesPerBlock = info.SamplesPerBlock > 0
            ? info.SamplesPerBlock
            : 1 + ((blockAlign - (ch * 4)) * 2 / ch);
        int maxFrames = blockCount * samplesPerBlock;
        int targetFrames = info.FactSampleLength > 0
            ? (int)Math.Min(maxFrames, info.FactSampleLength)
            : maxFrames;

        float[] output = new float[targetFrames * ch];
        int[] predictors = new int[ch];
        int[] stepIndices = new int[ch];
        int outFrame = 0;

        for (int b = 0; b < blockCount && outFrame < targetFrames; b++)
        {
            ReadOnlySpan<byte> block = data.Slice(b * blockAlign, blockAlign);
            int offset = 0;

            for (int c = 0; c < ch; c++)
            {
                predictors[c] = BinaryPrimitives.ReadInt16LittleEndian(block.Slice(offset, 2));
                stepIndices[c] = Math.Clamp((int)block[offset + 2], 0, 88);
                offset += 4;
                output[(outFrame * ch) + c] = predictors[c] / 32768f;
            }

            outFrame++;
            int blockFramesWritten = 1;

            while (offset + (ch * 4) <= block.Length &&
                   blockFramesWritten < samplesPerBlock &&
                   outFrame < targetFrames)
            {
                int framesThisWord = Math.Min(8, Math.Min(samplesPerBlock - blockFramesWritten, targetFrames - outFrame));
                for (int c = 0; c < ch; c++)
                {
                    int p = predictors[c];
                    int s = stepIndices[c];
                    for (int n = 0; n < 8; n++)
                    {
                        byte packed = block[offset + (n >> 1)];
                        int nibble = (n & 1) == 0 ? (packed & 0x0F) : ((packed >> 4) & 0x0F);
                        p = StepIma(nibble, p, ref s);
                        if (n < framesThisWord)
                        {
                            output[((outFrame + n) * ch) + c] = p / 32768f;
                        }
                    }

                    predictors[c] = p;
                    stepIndices[c] = s;
                    offset += 4;
                }

                outFrame += framesThisWord;
                blockFramesWritten += framesThisWord;
            }
        }

        return output;
    }

    private static int StepIma(int nibble, int predictor, ref int stepIndex)
    {
        int step = ImaStepTable[stepIndex];
        int diff = step >> 3;
        if ((nibble & 1) != 0) diff += step >> 2;
        if ((nibble & 2) != 0) diff += step >> 1;
        if ((nibble & 4) != 0) diff += step;
        predictor = (nibble & 8) != 0 ? predictor - diff : predictor + diff;
        predictor = Math.Clamp(predictor, short.MinValue, short.MaxValue);
        stepIndex = Math.Clamp(stepIndex + ImaIndexTable[nibble & 7], 0, 88);
        return predictor;
    }

    internal static float DecodeMuLaw(byte value)
    {
        int u = ~value;
        int sign = (u & 0x80) != 0 ? -1 : 1;
        int exponent = (u >> 4) & 0x07;
        int mantissa = u & 0x0F;
        int magnitude = (((mantissa << 3) + 0x84) << exponent) - 0x84;
        return sign * (magnitude / 32768f);
    }

    internal static float DecodeALaw(byte value)
    {
        int a = value ^ 0x55;
        int sign = (a & 0x80) != 0 ? 1 : -1;
        int exponent = (a >> 4) & 0x07;
        int mantissa = a & 0x0F;
        int magnitude = exponent == 0
            ? (mantissa << 4) + 8
            : ((mantissa << 4) + 0x108) << (exponent - 1);
        return sign * (magnitude / 32768f);
    }

    internal static byte[] ReadExactBytes(Stream stream, int count)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = stream.Read(buffer, offset, count - offset);
            if (read <= 0) break;
            offset += read;
        }

        return offset == count ? buffer : buffer[..offset];
    }

    private static string DescribeFormat(ushort tag) => tag switch
    {
        FormatPcm => "PCM",
        FormatIeeeFloat => "IEEE Float",
        FormatALaw => "A-law",
        FormatMuLaw => "µ-law",
        FormatImaAdpcm => "IMA-ADPCM",
        _ => $"0x{tag:X4}"
    };
}

/// <summary>On-demand streaming reader over a WAV file's <c>data</c> chunk with sample-accurate seeking.</summary>
internal sealed class WavSampleStream : IAudioSampleStream
{
    private readonly Stream _stream;
    private readonly WavAudioDecoder.WavHeader _header;
    private readonly int _frameBytes;
    private byte[] _scratch;
    private long _positionFrames;
    private bool _disposed;

    public WavSampleStream(Stream stream, WavAudioDecoder.WavHeader header)
    {
        _stream = stream;
        _header = header;
        _frameBytes = (header.BitsPerSample / 8) * header.Channels;
        TotalFrames = _frameBytes > 0 ? header.DataLength / _frameBytes : 0;
        _scratch = new byte[Math.Max(4096, _frameBytes * 512)];
        _stream.Position = header.DataOffset;
    }

    public int Channels => _header.Channels;
    public int SampleRate => _header.SampleRate;
    public long TotalFrames { get; }
    public long PositionFrames => _positionFrames;

    public int ReadFrames(Span<float> interleavedBuffer)
    {
        if (_disposed) return 0;

        int requested = interleavedBuffer.Length / Channels;
        if (requested <= 0 || _positionFrames >= TotalFrames)
        {
            return 0;
        }

        int framesToRead = (int)Math.Min(requested, TotalFrames - _positionFrames);
        int byteCount = framesToRead * _frameBytes;
        if (_scratch.Length < byteCount)
        {
            _scratch = new byte[byteCount];
        }

        int totalBytes = 0;
        while (totalBytes < byteCount)
        {
            int read = _stream.Read(_scratch, totalBytes, byteCount - totalBytes);
            if (read <= 0) break;
            totalBytes += read;
        }

        int actualFrames = totalBytes / _frameBytes;
        if (actualFrames <= 0)
        {
            return 0;
        }

        WavAudioDecoder.DecodeSampleBlock(
            _scratch.AsSpan(0, actualFrames * _frameBytes),
            interleavedBuffer[..(actualFrames * Channels)],
            _header.FormatTag,
            _header.BitsPerSample);
        _positionFrames += actualFrames;
        return actualFrames;
    }

    public void SeekFrame(long frame)
    {
        if (_disposed) return;
        _positionFrames = Math.Clamp(frame, 0L, TotalFrames);
        _stream.Position = _header.DataOffset + (_positionFrames * _frameBytes);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Dispose();
    }
}
