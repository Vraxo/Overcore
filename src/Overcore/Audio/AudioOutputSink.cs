using OpenTK.Audio.OpenAL;
using Overcore.Core.Logging;
using System.Buffers.Binary;

namespace Overcore.Audio;

/// <summary>Delegate invoked by an <see cref="IAudioOutputSink"/> to pull interleaved stereo float32 frames.</summary>
public delegate void AudioRenderCallback(Span<float> interleavedStereo, int frames);

/// <summary>Backend hardware sink driven by <see cref="AudioMixerEngine"/>.</summary>
public interface IAudioOutputSink : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    int BlockFrames { get; }
    bool IsRunning { get; }
    string DeviceName { get; }

    /// <summary>Opens the audio device; returns <c>false</c> when unavailable so the engine falls back to offline mode.</summary>
    bool Initialize(int sampleRate, int blockFrames);

    /// <summary>Begins pulling audio blocks from <paramref name="renderCallback"/>.</summary>
    void Start(AudioRenderCallback renderCallback);

    /// <summary>Stops pulling audio blocks without destroying the device.</summary>
    void Stop();
}

/// <summary>Inert zero-thread sink for headless hosts, servers, and deterministic unit tests.</summary>
public sealed class NullAudioOutputSink : IAudioOutputSink
{
    public int SampleRate { get; private set; } = AudioMath.DefaultSampleRate;
    public int Channels => 2;
    public int BlockFrames { get; private set; } = AudioMath.DefaultBlockSize;
    public bool IsRunning => false;
    public string DeviceName => "Null (Headless)";

    public bool Initialize(int sampleRate, int blockFrames)
    {
        SampleRate = Math.Max(8000, sampleRate);
        BlockFrames = Math.Clamp(blockFrames, 64, 4096);
        return true;
    }

    public void Start(AudioRenderCallback renderCallback)
    {
    }

    public void Stop()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Thin OpenAL streaming sink that queues 4 interleaved 16-bit stereo ring buffers fed by
/// <see cref="AudioMixerEngine"/> on a dedicated background pump thread.
/// Works on any standard OpenAL 1.1 runtime without requiring <c>AL_EXT_float32</c>.
/// </summary>
public sealed class OpenAlAudioOutputSink : IAudioOutputSink
{
    private const int RingBufferCount = 4;

    private ALDevice _device;
    private ALContext _context;
    private int _alSource;
    private readonly int[] _alBuffers = new int[RingBufferCount];
    private bool _initialized;
    private volatile bool _running;
    private Thread? _pumpThread;
    private AudioRenderCallback? _callback;
    private bool _disposed;

    public int SampleRate { get; private set; } = AudioMath.DefaultSampleRate;
    public int Channels => 2;
    public int BlockFrames { get; private set; } = 1024;
    public bool IsRunning => _running;
    public string DeviceName { get; private set; } = "OpenAL (Uninitialized)";

    public bool Initialize(int sampleRate, int blockFrames)
    {
        if (_disposed) return false;
        if (_initialized) return true;

        SampleRate = Math.Clamp(sampleRate, 8000, 192000);
        // Keep streaming chunks large enough to prevent underruns across OS thread scheduling jitter.
        BlockFrames = Math.Clamp(blockFrames, 256, 4096);

        try
        {
            _device = ALC.OpenDevice(null);
            if (_device.Handle == IntPtr.Zero)
            {
                Logger.Warning("[AudioSystem] OpenAL could not open a default playback device. Running in software/offline mode.");
                DeviceName = "OpenAL (Unavailable)";
                return false;
            }

            _context = ALC.CreateContext(_device, null as int[]);
            if (_context.Handle == IntPtr.Zero || !ALC.MakeContextCurrent(_context))
            {
                Logger.Warning("[AudioSystem] OpenAL could not activate context. Running in software/offline mode.");
                CleanupContext();
                DeviceName = "OpenAL (Unavailable)";
                return false;
            }

            _alSource = AL.GenSource();
            AL.GenBuffers(_alBuffers);
            AL.Source(_alSource, ALSourceb.SourceRelative, true);
            AL.Source(_alSource, ALSource3f.Position, 0f, 0f, 0f);
            AL.Source(_alSource, ALSourcef.Gain, 1f);

            string version = AL.Get(ALGetString.Version) ?? "unknown";
            string renderer = AL.Get(ALGetString.Renderer) ?? "OpenAL";
            DeviceName = $"{renderer} ({version})";
            _initialized = true;
            Logger.Info($"[AudioSystem] Initialized OpenAL streaming sink: {DeviceName} @ {SampleRate} Hz ({BlockFrames} frames x {RingBufferCount}).");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning($"[AudioSystem] Could not initialize OpenAL ({ex.Message}). Running in software/offline mode.");
            CleanupContext();
            DeviceName = "OpenAL (Unavailable)";
            return false;
        }
    }

    public void Start(AudioRenderCallback renderCallback)
    {
        ArgumentNullException.ThrowIfNull(renderCallback);
        if (!_initialized || _running || _disposed) return;

        _callback = renderCallback;
        _running = true;

        // Release context from caller thread so the pump thread can own it exclusively.
        _ = ALC.MakeContextCurrent(ALContext.Null);

        _pumpThread = new Thread(PumpLoop)
        {
            Name = "Overcore.AudioMixer",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _pumpThread.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _pumpThread?.Join(TimeSpan.FromSeconds(2));
        _pumpThread = null;
    }

    private void PumpLoop()
    {
        if (!ALC.MakeContextCurrent(_context))
        {
            _running = false;
            return;
        }

        float[] floatScratch = new float[BlockFrames * 2];
        byte[] pcmScratch = new byte[BlockFrames * 2 * sizeof(short)];

        try
        {
            // Prime ring buffers with initial rendered audio before starting playback.
            for (int i = 0; i < RingBufferCount; i++)
            {
                FillAndQueueBuffer(_alBuffers[i], floatScratch, pcmScratch);
            }

            AL.SourcePlay(_alSource);

            int sleepMs = Math.Clamp((int)((BlockFrames * 1000.0) / SampleRate * 0.35), 2, 12);
            while (_running)
            {
                AL.GetSource(_alSource, ALGetSourcei.BuffersProcessed, out int processed);
                while (processed > 0 && _running)
                {
                    int bufferId = AL.SourceUnqueueBuffer(_alSource);
                    if (bufferId != 0)
                    {
                        FillAndQueueBuffer(bufferId, floatScratch, pcmScratch);
                    }

                    processed--;
                }

                AL.GetSource(_alSource, ALGetSourcei.SourceState, out int state);
                if (state != (int)ALSourceState.Playing && _running)
                {
                    AL.GetSource(_alSource, ALGetSourcei.BuffersQueued, out int queued);
                    if (queued > 0)
                    {
                        AL.SourcePlay(_alSource);
                    }
                }

                Thread.Sleep(sleepMs);
            }

            AL.SourceStop(_alSource);
            AL.GetSource(_alSource, ALGetSourcei.BuffersQueued, out int remaining);
            while (remaining-- > 0)
            {
                _ = AL.SourceUnqueueBuffer(_alSource);
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"[AudioSystem] OpenAL pump stopped unexpectedly: {ex.Message}");
        }
        finally
        {
            _running = false;
            _ = ALC.MakeContextCurrent(ALContext.Null);
        }
    }

    private void FillAndQueueBuffer(int bufferId, float[] floatScratch, byte[] pcmScratch)
    {
        Array.Clear(floatScratch);
        _callback?.Invoke(floatScratch, BlockFrames);
        ConvertFloatToPcm16(floatScratch, pcmScratch);
        AL.BufferData(bufferId, ALFormat.Stereo16, pcmScratch, SampleRate);
        AL.SourceQueueBuffer(_alSource, bufferId);
    }

    internal static void ConvertFloatToPcm16(ReadOnlySpan<float> source, Span<byte> destination)
    {
        for (int i = 0; i < source.Length; i++)
        {
            float sample = Math.Clamp(AudioMath.Sanitize(source[i]), -1f, 1f);
            short pcm = (short)Math.Clamp((int)MathF.Round(sample * 32767f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), pcm);
        }
    }

    private void CleanupContext()
    {
        try
        {
            if (_context.Handle != IntPtr.Zero)
            {
                _ = ALC.MakeContextCurrent(_context);
                if (_alSource != 0)
                {
                    AL.DeleteSource(_alSource);
                    _alSource = 0;
                }

                if (_alBuffers[0] != 0)
                {
                    AL.DeleteBuffers(_alBuffers);
                    Array.Clear(_alBuffers);
                }

                _ = ALC.MakeContextCurrent(ALContext.Null);
                ALC.DestroyContext(_context);
                _context = ALContext.Null;
            }

            if (_device.Handle != IntPtr.Zero)
            {
                _ = ALC.CloseDevice(_device);
                _device = ALDevice.Null;
            }
        }
        catch
        {
            // Swallow teardown errors when OpenAL native runtime unloads early.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        if (_initialized)
        {
            CleanupContext();
            _initialized = false;
            Logger.Info("[AudioSystem] Disposed.");
        }
    }
}
