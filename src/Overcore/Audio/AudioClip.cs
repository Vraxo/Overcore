using OpenTK.Audio.OpenAL;
using Overcore.Audio;

namespace Overcore.Core;

/// <summary>
/// A container for decoded PCM or stream-backed audio sample data (Unity's <c>AudioClip</c>).
/// Works identically with or without an OpenAL context because playback mixes in pure C#.
/// </summary>
public class AudioClip : IDisposable
{
    private readonly float[]? _samples;
    private readonly Func<IAudioSampleStream>? _streamFactory;
    private bool _disposed;

    /// <summary>Legacy OpenAL buffer handle kept for backward compatibility; <c>0</c> for software-mixed clips.</summary>
    public int AlBufferHandle { get; }

    /// <summary>Human-readable clip name.</summary>
    public string Name { get; set; }

    /// <summary>Project-relative or absolute source asset path, when loaded from disk or <c>Assets.pak</c>.</summary>
    public string SourcePath { get; }

    /// <summary>Number of audio channels (1 = mono, 2 = stereo, up to 8).</summary>
    public int Channels { get; }

    /// <summary>Sample rate in Hz (e.g. 44100, 48000).</summary>
    public int Frequency { get; }

    /// <summary>Total clip length in frames (samples per channel — Unity's <c>AudioClip.samples</c>).</summary>
    public int Samples { get; }

    /// <summary>Total clip duration in seconds.</summary>
    public float Length => Frequency > 0 ? Samples / (float)Frequency : 0f;

    /// <summary>Whether the clip resides in memory or streams on demand.</summary>
    public AudioClipLoadType LoadType { get; }

    /// <summary>Short human-readable description of the source encoding (e.g. <c>WAV PCM 24-bit 2ch</c>).</summary>
    public string FormatDescription { get; }

    /// <summary>True when sample data is ready for software mixing.</summary>
    public bool HasSampleData => !_disposed && (_samples is not null || _streamFactory is not null);

    /// <summary>Legacy constructor wrapping a pre-uploaded OpenAL buffer handle.</summary>
    public AudioClip(int alBufferHandle)
    {
        AlBufferHandle = alBufferHandle;
        Name = string.Empty;
        SourcePath = string.Empty;
        FormatDescription = "OpenAL Buffer";
        LoadType = AudioClipLoadType.DecompressOnLoad;
    }

    private AudioClip(
        string name,
        string sourcePath,
        int channels,
        int frequency,
        int sampleFrames,
        AudioClipLoadType loadType,
        string formatDescription,
        float[]? samples,
        Func<IAudioSampleStream>? streamFactory)
    {
        Name = name;
        SourcePath = sourcePath;
        Channels = channels;
        Frequency = frequency;
        Samples = sampleFrames;
        LoadType = loadType;
        FormatDescription = formatDescription;
        _samples = samples;
        _streamFactory = streamFactory;
    }

    /// <summary>Creates an in-memory clip matching Unity's <c>AudioClip.Create</c>.</summary>
    public static AudioClip Create(
        string name,
        int lengthSamples,
        int channels,
        int frequency,
        float[]? interleavedData = null,
        string sourcePath = "",
        string formatDescription = "PCM Float32")
    {
        if (lengthSamples < 0) throw new ArgumentOutOfRangeException(nameof(lengthSamples));
        if (channels <= 0 || channels > 8) throw new ArgumentOutOfRangeException(nameof(channels));
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));

        int total = checked(lengthSamples * channels);
        float[] buffer;
        if (interleavedData is not null)
        {
            if (interleavedData.Length < total)
            {
                throw new ArgumentException(
                    $"Expected at least {total} interleaved samples, received {interleavedData.Length}.",
                    nameof(interleavedData));
            }

            buffer = new float[total];
            Array.Copy(interleavedData, buffer, total);
        }
        else
        {
            buffer = new float[total];
        }

        return new AudioClip(
            name ?? string.Empty,
            sourcePath ?? string.Empty,
            channels,
            frequency,
            lengthSamples,
            AudioClipLoadType.DecompressOnLoad,
            formatDescription,
            buffer,
            null);
    }

    /// <summary>Creates a streaming clip backed by an on-demand <see cref="IAudioSampleStream"/> factory.</summary>
    public static AudioClip CreateStreaming(
        string name,
        int lengthSamples,
        int channels,
        int frequency,
        Func<IAudioSampleStream> streamFactory,
        string sourcePath = "",
        string formatDescription = "Streaming PCM")
    {
        ArgumentNullException.ThrowIfNull(streamFactory);
        if (lengthSamples < 0) throw new ArgumentOutOfRangeException(nameof(lengthSamples));
        if (channels <= 0 || channels > 8) throw new ArgumentOutOfRangeException(nameof(channels));
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));

        return new AudioClip(
            name ?? string.Empty,
            sourcePath ?? string.Empty,
            channels,
            frequency,
            lengthSamples,
            AudioClipLoadType.Streaming,
            formatDescription,
            null,
            streamFactory);
    }

    /// <summary>Generates a pure sine-wave clip useful for procedural sound effects, auditioning, and tests.</summary>
    public static AudioClip CreateTone(
        string name,
        float frequencyHz,
        float durationSeconds,
        int sampleRate = AudioMath.DefaultSampleRate,
        float amplitude = 1f,
        int channels = 1)
    {
        int frames = Math.Max(1, (int)MathF.Round(MathF.Max(0f, durationSeconds) * sampleRate));
        float[] data = new float[frames * channels];
        double phaseStep = 2.0 * Math.PI * frequencyHz / sampleRate;
        for (int f = 0; f < frames; f++)
        {
            float s = (float)Math.Sin(f * phaseStep) * amplitude;
            for (int c = 0; c < channels; c++)
            {
                data[(f * channels) + c] = s;
            }
        }

        return Create(name, frames, channels, sampleRate, data, formatDescription: "Procedural Sine");
    }

    /// <summary>Copies interleaved float32 samples out of the clip starting at frame <paramref name="offsetSamples"/>.</summary>
    public bool GetData(float[] data, int offsetSamples)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (_disposed || Channels <= 0 || Samples <= 0 || data.Length == 0)
        {
            return false;
        }

        int frameOffset = Math.Clamp(offsetSamples, 0, Samples);
        if (_samples is not null)
        {
            int srcIndex = frameOffset * Channels;
            int remaining = _samples.Length - srcIndex;
            int copy = Math.Min(data.Length, remaining);
            if (copy > 0)
            {
                Array.Copy(_samples, srcIndex, data, 0, copy);
            }

            if (copy < data.Length)
            {
                Array.Clear(data, copy, data.Length - copy);
            }

            return true;
        }

        if (_streamFactory is not null)
        {
            using IAudioSampleStream stream = _streamFactory();
            stream.SeekFrame(frameOffset);
            int readFrames = stream.ReadFrames(data);
            int readSamples = readFrames * Channels;
            if (readSamples < data.Length)
            {
                Array.Clear(data, readSamples, data.Length - readSamples);
            }

            return true;
        }

        return false;
    }

    /// <summary>Writes interleaved float32 samples into an in-memory clip starting at frame <paramref name="offsetSamples"/>.</summary>
    public bool SetData(float[] data, int offsetSamples)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (_disposed || _samples is null || Channels <= 0 || offsetSamples < 0 || offsetSamples >= Samples)
        {
            return false;
        }

        int dstIndex = offsetSamples * Channels;
        int copy = Math.Min(data.Length, _samples.Length - dstIndex);
        Array.Copy(data, 0, _samples, dstIndex, copy);
        return true;
    }

    internal float[]? RawSamples => _disposed ? null : _samples;

    internal IAudioSampleStream? OpenStream()
    {
        if (_disposed) return null;
        if (_streamFactory is not null) return _streamFactory();
        if (_samples is not null) return new MemoryAudioSampleStream(_samples, Channels, Frequency);
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (AlBufferHandle != 0)
        {
            try
            {
                AL.DeleteBuffer(AlBufferHandle);
            }
            catch
            {
                // Ignore OpenAL teardown failures when disposed outside an active context.
            }
        }
    }
}
