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
