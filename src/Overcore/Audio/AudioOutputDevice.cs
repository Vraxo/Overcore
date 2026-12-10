namespace Overcore.Audio;

/// <summary>
/// Owns the audio sink: creates the OpenAL streaming device unless a custom one was supplied, restarts it when
/// the DSP configuration changes, and reports what the diagnostics call it.
/// </summary>
internal sealed class AudioOutputDevice : IDisposable
{
    private IAudioOutputSink? _sink;
    private readonly bool _customSinkProvided;

    public AudioOutputDevice(IAudioOutputSink? sink)
    {
        if (sink is not null)
        {
            _sink = sink;
            _customSinkProvided = true;
        }
    }

    public bool IsRunning => _sink?.IsRunning ?? false;

    public string DeviceName => _sink?.DeviceName ?? "Software (Offline)";

    /// <summary>Starts the sink, if there is one, against the engine's current block format.</summary>
    public void Initialize(AudioMixerEngine engine)
    {
        _sink ??= new OpenAlAudioOutputSink();
        if (_sink.Initialize(engine.SampleRate, engine.BlockSize))
        {
            _sink.Start((buffer, frames) => engine.Render(buffer, frames));
        }
    }

    public bool ApplyConfiguration(AudioMixerEngine engine, AudioConfiguration config)
    {
        bool wasRunning = _sink?.IsRunning ?? false;
        _sink?.Stop();
        engine.Configure(config);

        if (wasRunning && _sink is not null)
        {
            if (!_customSinkProvided)
            {
                _sink.Dispose();
                _sink = new OpenAlAudioOutputSink();
            }

            if (_sink.Initialize(engine.SampleRate, engine.BlockSize))
            {
                _sink.Start((buffer, frames) => engine.Render(buffer, frames));
                return true;
            }

            return false;
        }

        return true;
    }

    public void Dispose()
    {
        _sink?.Stop();
        _sink?.Dispose();
        _sink = null;
    }
}
