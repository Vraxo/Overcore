using Overcore.Audio;
using Overcore.Components;
using Overcore.Core.Logging;
using System.Numerics;

namespace Overcore.Core;

/// <summary>
/// Runtime audio engine managing spatialized playback, hierarchical <see cref="AudioMixer"/> routing,
/// voice virtualization, physics audio occlusion, <see cref="AudioReverbZone"/> blending, and either
/// OpenAL ring-buffer output or deterministic headless offline rendering.
/// </summary>
public class AudioSystem : IDisposable
{
    private readonly AudioMixerEngine _engine;
    private readonly AudioOutputDevice _output;
    private readonly AudioListenerTracker _listeners;
    private readonly AudioSourceSynchronizer _sources;
    private readonly AudioVoiceSynchronizer _voices;
    private readonly AudioAssetRouting _routing;
    private bool _initialized;
    private bool _disposed;

    private float _speedOfSound = AudioMath.SpeedOfSound;

    /// <summary>The currently active <see cref="AudioSystem"/> (mirrors <see cref="Physics.PhysicsSystem.Active"/>).</summary>
    public static AudioSystem? Active { get; internal set; }

    /// <summary>
    /// Creates a lightweight audio system with no background threads and no native OpenAL calls until
    /// <see cref="Initialize"/> is invoked. Offline rendering and playback work immediately in software mode.
    /// </summary>
    public AudioSystem()
        : this(sink: null, configuration: null)
    {
    }

    /// <summary>Creates an audio system backed by a custom <see cref="IAudioOutputSink"/> and optional <see cref="AudioConfiguration"/>.</summary>
    public AudioSystem(IAudioOutputSink? sink, AudioConfiguration? configuration = null)
    {
        AudioConfiguration config = configuration ?? AudioConfiguration.Default;
        _engine = new AudioMixerEngine(config);
        _output = new AudioOutputDevice(sink);
        _listeners = new AudioListenerTracker(_engine);
        _sources = new AudioSourceSynchronizer(_engine, this, PlayOneShot);
        _voices = new AudioVoiceSynchronizer(_engine);
        _routing = new AudioAssetRouting(_engine);
    }

    /// <summary>Built-in fallback mixer used by sources without an explicit <see cref="AudioSource.OutputAudioMixerGroup"/>.</summary>
    public AudioMixer DefaultMixer => _engine.DefaultMixer;

    /// <summary>Pluggable acoustic occlusion raycaster (defaults to <see cref="PhysicsAudioOcclusionProvider"/>).</summary>
    public IAudioOcclusionProvider OcclusionProvider { get; set; } = PhysicsAudioOcclusionProvider.Instance;

    /// <summary>Optional clip resolver used by <see cref="AudioRandomContainer"/> entries referencing clip paths.</summary>
    public Func<string, AudioClip?>? ClipResolver { get; set; } = path => AudioLoader.LoadFromFile(path);

    /// <summary>Sample-accurate engine DSP clock in seconds.</summary>
    public double DspTime => _engine.DspTime;

    /// <summary>Output sample rate in Hz.</summary>
    public int SampleRate => _engine.SampleRate;

    /// <summary>Streaming block size in stereo frames.</summary>
    public int BlockSize => _engine.BlockSize;

    /// <summary>Current speaker output layout.</summary>
    public AudioSpeakerMode SpeakerMode
    {
        get => _engine.SpeakerMode;
        set => _engine.SpeakerMode = value;
    }

    /// <summary>Maximum number of simultaneously rendered DSP voices (excess voices virtualize seamlessly).</summary>
    public int MaxRealVoices
    {
        get => _engine.MaxRealVoices;
        set => _engine.MaxRealVoices = Math.Clamp(value, 1, 256);
    }

    /// <summary>Maximum total live voices (real + virtual) before lowest-priority voices are evicted.</summary>
    public int MaxVirtualVoices
    {
        get => _engine.MaxVirtualVoices;
        set => _engine.MaxVirtualVoices = Math.Clamp(value, _engine.MaxRealVoices, 4096);
    }

    /// <summary>Enables the master brickwall safety limiter to prevent harsh digital clipping (default <c>true</c>).</summary>
    public bool EnableMasterLimiter
    {
        get => _engine.EnableMasterLimiter;
        set => _engine.EnableMasterLimiter = value;
    }

    /// <summary>World speed of sound in units/second used for Doppler calculations (default 343 m/s).</summary>
    public float SpeedOfSound
    {
        get => _speedOfSound;
        set => _speedOfSound = Math.Clamp(AudioMath.Sanitize(value, AudioMath.SpeedOfSound), 10f, 10000f);
    }

    /// <summary>True when a hardware/custom output sink is actively streaming audio.</summary>
    public bool IsOutputRunning => _output.IsRunning;

    /// <summary>Total voices evicted because <see cref="MaxVirtualVoices"/> was exceeded.</summary>
    public long StolenVoiceCount => _engine.StolenVoiceCount;

    /// <summary>Sets this instance as <see cref="Active"/>.</summary>
    public void MakeActive() => Active = this;

    /// <summary>Initializes the output sink (OpenAL streaming ring buffer by default) and starts playback thread if available.</summary>
    public void Initialize()
    {
        if (_disposed || _initialized) return;
        _initialized = true;
        MakeActive();
        _output.Initialize(_engine);
    }

    /// <summary>Registers an <see cref="AudioMixer"/> so its snapshots advance and meters update even while idle.</summary>
    public void RegisterMixer(AudioMixer mixer) => _engine.RegisterMixer(mixer);

    /// <summary>Returns the current <see cref="AudioConfiguration"/>.</summary>
    public AudioConfiguration GetConfiguration() => new(
        SampleRate: _engine.SampleRate,
        DspBufferSize: _engine.BlockSize,
        NumRealVoices: _engine.MaxRealVoices,
        NumVirtualVoices: _engine.MaxVirtualVoices,
        SpeakerMode: _engine.SpeakerMode);

    /// <summary>Updates DSP parameters and restarts the active hardware sink if running.</summary>
    public bool ApplyConfiguration(AudioConfiguration config)
    {
        if (_disposed) return false;
        return _output.ApplyConfiguration(_engine, config);
    }


    /// <summary>Synchronizes listener, reverb zones, occlusion, moving 3D sources, and auto-trigger containers.</summary>
    public void Update(Scene? scene) => Update(scene, Time.UnscaledDeltaTime);

    /// <summary>Synchronizes the audio scene using an explicit frame delta time in seconds.</summary>
    public void Update(Scene? scene, float deltaTime)
    {
        if (_disposed) return;

        float dt = float.IsFinite(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
        AudioListener? listener = _listeners.Find(scene);
        _listeners.Update(listener, dt);
        _listeners.UpdateReverbZones(scene, _listeners.Current.Position);

        if (scene is not null)
        {
            _sources.Sync(scene, listener?.GameObject, dt, _listeners.Current);
        }

        _voices.Sync(listener?.GameObject, _listeners.Current, _speedOfSound);
    }

    /// <summary>Plays <paramref name="audioSource"/> immediately (replacing its existing primary voice).</summary>
    public void Play(AudioSource audioSource) => PlayScheduled(audioSource, -1d);

    /// <summary>Plays <paramref name="audioSource"/> at <paramref name="dspTime"/> (<c>&lt;= 0</c> starts immediately).</summary>
    public void PlayScheduled(AudioSource audioSource, double dspTime)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        if (_disposed || !audioSource.Enabled) return;
        if (audioSource.GameObject is { ActiveInHierarchy: false }) return;

        audioSource.Initialize(this);
        _routing.Resolve(audioSource);

        AudioClip? clip = audioSource.Clip;
        float volumeScale = 1f;
        float pitchScale = 1f;
        AudioRandomContainer? pickedContainer = null;

        if (audioSource.RandomContainer is { } container)
        {
            int activeCount = _engine.CountActiveVoicesForContainer(container);
            if (!container.TryPick(DspTime, activeCount, out AudioRandomPick pick, ClipResolver))
            {
                return;
            }

            if (pick.Clip is null)
            {
                Logger.Warning($"[AudioSystem] RandomContainer '{container.Name}' picked unresolved clip '{pick.ClipPath}'.");
                return;
            }

            clip = pick.Clip;
            volumeScale = pick.VolumeLinear;
            pitchScale = pick.PitchRatio;
            pickedContainer = container;
        }

        if (clip is null || !clip.HasSampleData)
        {
            if (clip is not null)
            {
                Logger.Warning($"[AudioSystem] AudioClip '{clip.Name}' on '{audioSource.GameObject?.Name}' has no software PCM data.");
            }
            return;
        }

        // Replace previous primary voice cleanly without stopping overlapping PlayOneShot voices.
        _engine.StopVoicesForSource(audioSource, includeOneShots: false);

        AudioVoice voice = _voices.CreateVoiceForSource(
            audioSource, clip, isOneShot: false, volumeScale, pitchScale, pickedContainer, _listeners.Current, _speedOfSound);
        double pendingSample = audioSource.ConsumePendingStartSample();
        if (pendingSample > 0.0 && clip.Samples > 0)
        {
            voice.SamplePosition = Math.Clamp(pendingSample, 0.0, clip.Samples - 1);
        }

        voice.PrepareStart(dspTime);
        audioSource.PrimaryVoice = voice;
        _engine.AddVoice(voice);
    }

    /// <summary>Spawns a concurrent one-shot voice inheriting <paramref name="audioSource"/>'s spatial &amp; mixer settings.</summary>
    public void PlayOneShot(AudioSource audioSource, AudioClip clip, float volumeScale = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        ArgumentNullException.ThrowIfNull(clip);
        if (_disposed || !audioSource.Enabled || !clip.HasSampleData) return;
        if (audioSource.GameObject is { ActiveInHierarchy: false }) return;

        audioSource.Initialize(this);
        _routing.Resolve(audioSource);
        float scale = MathF.Max(0f, AudioMath.Sanitize(volumeScale, 1f));
        AudioVoice voice = _voices.CreateVoiceForSource(
            audioSource, clip, isOneShot: true, scale, 1f, container: null, _listeners.Current, _speedOfSound);
        voice.Loop = false;
        voice.PrepareStart(-1d);
        _engine.AddVoice(voice);
    }

    /// <summary>Picks and spawns a concurrent one-shot voice from an <see cref="AudioRandomContainer"/>.</summary>
    public bool PlayOneShot(AudioSource audioSource, AudioRandomContainer container, float volumeScale = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        ArgumentNullException.ThrowIfNull(container);
        if (_disposed || !audioSource.Enabled) return false;
        if (audioSource.GameObject is { ActiveInHierarchy: false }) return false;

        audioSource.Initialize(this);
        _routing.Resolve(audioSource);

        int active = _engine.CountActiveVoicesForContainer(container);
        if (!container.TryPick(DspTime, active, out AudioRandomPick pick, ClipResolver) ||
            pick.Clip is null ||
            !pick.Clip.HasSampleData)
        {
            return false;
        }

        float scale = MathF.Max(0f, AudioMath.Sanitize(volumeScale, 1f)) * pick.VolumeLinear;
        AudioVoice voice = _voices.CreateVoiceForSource(
            audioSource, pick.Clip, isOneShot: true, scale, pick.PitchRatio, container, _listeners.Current, _speedOfSound);
        voice.Loop = false;
        voice.PrepareStart(-1d);
        _engine.AddVoice(voice);
        return true;
    }

    /// <summary>Plays a transient 3D sound at <paramref name="position"/> routed to <paramref name="group"/> (or Master).</summary>
    public void PlayClipAtPoint(AudioClip clip, Vector3 position, float volume = 1.0f, AudioMixerGroup? group = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (_disposed || !clip.HasSampleData) return;

        float clampedVol = Math.Clamp(AudioMath.Sanitize(volume, 1f), 0f, 1f);
        AudioVoice voice = new(_engine.AllocateVoiceId(), clip, owner: null, isOneShot: true)
        {
            OwnerName = "PlayClipAtPoint",
            FixedWorldPosition = position,
            FixedWorldVolume = clampedVol,
            VolumeScale = 1f,
            Pitch = 1f,
            PitchScale = 1f,
            Loop = false,
            Priority = 128,
            TargetGroup = group ?? _engine.DefaultMixer.MasterGroup
        };
        voice.Spatial = _voices.ComputePointSpatial(position, clampedVol, _listeners.Current, _speedOfSound);
        voice.PrepareStart(-1d);
        _engine.AddVoice(voice);
    }

    public void Stop(AudioSource audioSource) => Stop(audioSource, includeOneShots: false);

    public void Stop(AudioSource audioSource, bool includeOneShots)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        if (_disposed) return;

        _engine.StopVoicesForSource(audioSource, includeOneShots);
        audioSource.PrimaryVoice = null;
    }

    public void StopAll()
    {
        if (_disposed) return;
        _engine.StopAllVoices();
    }

    public void Pause(AudioSource audioSource)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        if (_disposed) return;

        _engine.WithLockedVoices(_ =>
        {
            if (audioSource.PrimaryVoice is { State: AudioVoiceState.Playing or AudioVoiceState.Scheduled } v)
            {
                v.State = AudioVoiceState.Paused;
            }
        });
    }

    public void UnPause(AudioSource audioSource)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        if (_disposed) return;

        _engine.WithLockedVoices(_ =>
        {
            if (audioSource.PrimaryVoice is { State: AudioVoiceState.Paused } v)
            {
                v.State = v.ScheduledStartDspTime > DspTime ? AudioVoiceState.Scheduled : AudioVoiceState.Playing;
            }
        });
    }

    public void SetScheduledStartTime(AudioSource audioSource, double dspTime)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        if (_disposed) return;

        _engine.WithLockedVoices(_ =>
        {
            if (audioSource.PrimaryVoice is { State: AudioVoiceState.Scheduled } v)
            {
                v.ScheduledStartDspTime = dspTime;
            }
        });
    }

    public void SetScheduledEndTime(AudioSource audioSource, double dspTime)
    {
        ArgumentNullException.ThrowIfNull(audioSource);
        if (_disposed) return;

        _engine.WithLockedVoices(_ =>
        {
            if (audioSource.PrimaryVoice is { IsLive: true } v)
            {
                v.ScheduledEndDspTime = dspTime;
            }
        });
    }

    /// <summary>
    /// Deterministically renders interleaved stereo float32 frames into <paramref name="interleavedStereo"/>
    /// without needing an OpenAL device (for unit tests, headless validation, and offline mixdowns).
    /// </summary>
    public void RenderOffline(Span<float> interleavedStereo)
    {
        if (_disposed) return;
        int frames = interleavedStereo.Length / 2;
        if (frames <= 0) return;
        _engine.Render(interleavedStereo, frames);
    }

    /// <summary>Allocates and renders <paramref name="frames"/> interleaved stereo float32 frames offline.</summary>
    public float[] RenderOfflineFrames(int frames)
    {
        if (frames <= 0) return [];
        float[] buffer = new float[frames * 2];
        RenderOffline(buffer);
        return buffer;
    }

    /// <summary>Allocates and renders <paramref name="seconds"/> of interleaved stereo float32 audio offline.</summary>
    public float[] RenderOfflineSeconds(float seconds)
    {
        int frames = Math.Max(0, (int)MathF.Round(MathF.Max(0f, seconds) * _engine.SampleRate));
        return RenderOfflineFrames(frames);
    }

    /// <summary>Copies recent rendered master PCM samples into <paramref name="samples"/>.</summary>
    public void GetOutputData(float[] samples, int channel = 0) =>
        _engine.GetOutputData(samples, channel);
    /// <summary>Captures a detached telemetry snapshot covering DSP clock, buses, meters, reverb zones, and real/virtual voices.</summary>
    public AudioDiagnosticsSnapshot GetDiagnostics() =>
        _engine.CaptureDiagnostics(_output.DeviceName, _output.IsRunning);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _output.Dispose();
        _engine.Dispose();

        if (ReferenceEquals(Active, this))
        {
            Active = null;
        }
    }
}
