using Overcore.Core;

namespace Overcore.Audio;

/// <summary>Output channel layout mode (Unity's <c>AudioSpeakerMode</c>).</summary>
public enum AudioSpeakerMode
{
    Mono = 1,
    Stereo = 2
}

/// <summary>Global DSP configuration snapshot (Unity's <c>AudioConfiguration</c>).</summary>
public record struct AudioConfiguration(
    int SampleRate,
    int DspBufferSize,
    int NumRealVoices,
    int NumVirtualVoices,
    AudioSpeakerMode SpeakerMode)
{
    public static AudioConfiguration Default { get; } = new(
        SampleRate: AudioMath.DefaultSampleRate,
        DspBufferSize: 1024,
        NumRealVoices: 32,
        NumVirtualVoices: 512,
        SpeakerMode: AudioSpeakerMode.Stereo);
}

/// <summary>
/// Global static audio configuration facade mirroring Unity's <c>AudioSettings</c>.
/// Reads from <see cref="AudioSystem.Active"/> when a scene/runtime is running.
/// </summary>
public static class AudioSettings
{
    private static AudioConfiguration _lastConfig = AudioConfiguration.Default;

    /// <summary>Raised when <see cref="Reset"/> applies a new <see cref="AudioConfiguration"/>.</summary>
    public static event Action<bool>? OnAudioConfigurationChanged;

    /// <summary>Current engine DSP clock in seconds, incremented sample-accurately per rendered frame.</summary>
    public static double DspTime => AudioSystem.Active?.DspTime ?? 0.0;

    /// <summary>Current engine output sample rate in Hz.</summary>
    public static int OutputSampleRate => AudioSystem.Active?.SampleRate ?? _lastConfig.SampleRate;

    /// <summary>Current speaker output mode.</summary>
    public static AudioSpeakerMode SpeakerMode => AudioSystem.Active?.SpeakerMode ?? _lastConfig.SpeakerMode;

    /// <summary>Returns a snapshot of the active audio configuration.</summary>
    public static AudioConfiguration GetConfiguration() =>
        AudioSystem.Active?.GetConfiguration() ?? _lastConfig;

    /// <summary>Applies a new global <see cref="AudioConfiguration"/> to the active <see cref="AudioSystem"/>.</summary>
    public static bool Reset(AudioConfiguration config)
    {
        AudioConfiguration clean = new(
            SampleRate: Math.Clamp(config.SampleRate <= 0 ? AudioMath.DefaultSampleRate : config.SampleRate, 8000, 192000),
            DspBufferSize: Math.Clamp(config.DspBufferSize <= 0 ? 1024 : config.DspBufferSize, 64, 4096),
            NumRealVoices: Math.Clamp(config.NumRealVoices <= 0 ? 32 : config.NumRealVoices, 1, 256),
            NumVirtualVoices: Math.Clamp(config.NumVirtualVoices <= 0 ? 512 : config.NumVirtualVoices, 1, 4096),
            SpeakerMode: config.SpeakerMode == AudioSpeakerMode.Mono ? AudioSpeakerMode.Mono : AudioSpeakerMode.Stereo);

        _lastConfig = clean;
        bool applied = AudioSystem.Active?.ApplyConfiguration(clean) ?? true;
        OnAudioConfigurationChanged?.Invoke(deviceWasChanged: false);
        return applied;
    }
}
