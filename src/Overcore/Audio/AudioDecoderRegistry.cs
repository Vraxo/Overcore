namespace Overcore.Audio;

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
