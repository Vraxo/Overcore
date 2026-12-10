namespace Overcore.Audio;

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
