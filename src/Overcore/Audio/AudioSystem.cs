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
    private IAudioOutputSink? _sink;
    private readonly bool _customSinkProvided;
    private bool _initialized;
    private bool _disposed;

    private AudioListener? _lastListener;
    private Vector3 _lastListenerPos;
    private bool _hasLastListenerPos;
    private AudioListenerState _currentListenerState = AudioListenerState.Default;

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
        if (sink is not null)
        {
            _sink = sink;
            _customSinkProvided = true;
        }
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
    public bool IsOutputRunning => _sink?.IsRunning ?? false;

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

        _sink ??= new OpenAlAudioOutputSink();
        if (_sink.Initialize(_engine.SampleRate, _engine.BlockSize))
        {
            _sink.Start((buffer, frames) => _engine.Render(buffer, frames));
        }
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
        bool wasRunning = _sink?.IsRunning ?? false;
        _sink?.Stop();
        _engine.Configure(config);

        if (wasRunning && _sink is not null)
        {
            if (!_customSinkProvided)
            {
                _sink.Dispose();
                _sink = new OpenAlAudioOutputSink();
            }

            if (_sink.Initialize(_engine.SampleRate, _engine.BlockSize))
            {
                _sink.Start((buffer, frames) => _engine.Render(buffer, frames));
                return true;
            }

            return false;
        }

        return true;
    }

    /// <summary>Synchronizes listener, reverb zones, occlusion, moving 3D sources, and auto-trigger containers.</summary>
    public void Update(Scene? scene) => Update(scene, Time.UnscaledDeltaTime);

    /// <summary>Synchronizes the audio scene using an explicit frame delta time in seconds.</summary>
    public void Update(Scene? scene, float deltaTime)
    {
        if (_disposed) return;

        float dt = float.IsFinite(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
        AudioListener? listener = FindActiveListener(scene);
        UpdateListenerState(listener, dt);
        UpdateReverbZones(scene, _currentListenerState.Position);

        if (scene is not null)
        {
            SyncSceneSources(scene, listener?.GameObject, dt);
        }

        SyncVoicesLocked(listener?.GameObject);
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
        ResolveRoutingAndContainer(audioSource);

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

        AudioVoice voice = CreateVoiceForSource(audioSource, clip, isOneShot: false, volumeScale, pitchScale, pickedContainer);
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
        ResolveRoutingAndContainer(audioSource);
        float scale = MathF.Max(0f, AudioMath.Sanitize(volumeScale, 1f));
        AudioVoice voice = CreateVoiceForSource(audioSource, clip, isOneShot: true, scale, 1f, container: null);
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
        ResolveRoutingAndContainer(audioSource);

        int active = _engine.CountActiveVoicesForContainer(container);
        if (!container.TryPick(DspTime, active, out AudioRandomPick pick, ClipResolver) ||
            pick.Clip is null ||
            !pick.Clip.HasSampleData)
        {
            return false;
        }

        float scale = MathF.Max(0f, AudioMath.Sanitize(volumeScale, 1f)) * pick.VolumeLinear;
        AudioVoice voice = CreateVoiceForSource(audioSource, pick.Clip, isOneShot: true, scale, pick.PitchRatio, container);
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
        voice.Spatial = ComputePointSpatial(position, clampedVol);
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
        _engine.CaptureDiagnostics(_sink?.DeviceName ?? "Software (Offline)", _sink?.IsRunning ?? false);

    private AudioListener? FindActiveListener(Scene? scene)
    {
        if (scene is null) return null;

        if (scene.MainCamera?.GameObject is { ActiveInHierarchy: true } mainCamGo &&
            mainCamGo.GetComponent<AudioListener>() is { Enabled: true, IsDestroyed: false } mainListener)
        {
            return mainListener;
        }

        foreach (GameObject go in scene.GameObjects)
        {
            if (!go.ActiveInHierarchy) continue;
            foreach (AudioListener candidate in go.GetComponents<AudioListener>())
            {
                if (candidate.Enabled && !candidate.IsDestroyed)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private void UpdateListenerState(AudioListener? listener, float deltaTime)
    {
        if (listener?.GameObject is null)
        {
            _lastListener = null;
            _hasLastListenerPos = false;
            _currentListenerState = AudioListenerState.Default with
            {
                Volume = AudioListener.Volume,
                Paused = AudioListener.Pause,
                Name = "None"
            };
            _engine.SetListenerState(_currentListenerState, []);
            return;
        }

        Transform tr = listener.GameObject.Transform;
        Vector3 worldPos = tr.WorldPosition;
        Vector3 velocity = Vector3.Zero;

        if (ReferenceEquals(_lastListener, listener) && _hasLastListenerPos && deltaTime > 1.0e-5f)
        {
            velocity = (worldPos - _lastListenerPos) / deltaTime;
        }

        _lastListener = listener;
        _lastListenerPos = worldPos;
        _hasLastListenerPos = true;

        _currentListenerState = new AudioListenerState(
            Position: worldPos,
            Velocity: velocity,
            Forward: tr.Forward,
            Up: tr.Up,
            Right: tr.Right,
            Volume: listener.EffectiveVolume,
            Paused: AudioListener.Pause,
            Name: listener.GameObject.Name);

        IReadOnlyList<IAudioDspEffect> effects = listener.Effects.Count == 0
            ? []
            : [.. listener.Effects];
        _engine.SetListenerState(_currentListenerState, effects);
    }

    private void UpdateReverbZones(Scene? scene, Vector3 listenerPosition)
    {
        if (scene is null)
        {
            _engine.SetReverbEnvironment(AudioReverbSettings.Off, 0f, []);
            return;
        }

        List<(AudioReverbSettings Settings, float Weight)> active = [];
        List<AudioReverbZoneTelemetry> telemetry = [];

        foreach (GameObject go in scene.GameObjects)
        {
            if (!go.ActiveInHierarchy) continue;
            foreach (AudioReverbZone zone in go.GetComponents<AudioReverbZone>())
            {
                if (!zone.Enabled || zone.IsDestroyed) continue;
                float weight = zone.EvaluateWeight(listenerPosition, out float dist);
                if (weight <= 1.0e-4f) continue;

                active.Add((zone.EffectiveSettings, weight));
                telemetry.Add(new AudioReverbZoneTelemetry(go.Name, zone.ReverbPreset, dist, weight));
            }
        }

        if (active.Count == 0)
        {
            _engine.SetReverbEnvironment(AudioReverbSettings.Off, 0f, []);
            return;
        }

        AudioReverbSettings blended = AudioReverbSettings.Blend(active.ToArray(), out float combinedWeight);
        _engine.SetReverbEnvironment(blended, combinedWeight, telemetry);
    }

    private void SyncSceneSources(Scene scene, GameObject? listenerObject, float deltaTime)
    {
        foreach (GameObject go in scene.GameObjects)
        {
            bool goActive = go.ActiveInHierarchy;
            foreach (AudioSource source in go.GetComponents<AudioSource>())
            {
                source.Initialize(this);

                if (source.IsDestroyed || !source.Enabled || !goActive)
                {
                    if (source.PrimaryVoice is { IsLive: true })
                    {
                        _engine.StopVoicesForSource(source, includeOneShots: false);
                        source.PrimaryVoice = null;
                    }

                    source.HasPreviousWorldPosition = false;
                    source.CurrentWorldVelocity = Vector3.Zero;
                    continue;
                }

                if (!source.HasStarted && scene.IsStarted)
                {
                    source.Start();
                }

                Vector3 worldPos = go.Transform.WorldPosition;
                if (source.HasPreviousWorldPosition && deltaTime > 1.0e-5f)
                {
                    source.CurrentWorldVelocity = (worldPos - source.PreviousWorldPosition) / deltaTime;
                }
                else
                {
                    source.CurrentWorldVelocity = Vector3.Zero;
                }

                source.PreviousWorldPosition = worldPos;
                source.HasPreviousWorldPosition = true;

                // Evaluate and smooth optional physics occlusion.
                float targetOcclusion = 0f;
                if (source.EnableOcclusion && source.SpatialBlend > 1.0e-4f)
                {
                    AudioOcclusionRequest req = new(
                        ListenerPosition: _currentListenerState.Position,
                        SourcePosition: worldPos,
                        LayerMask: source.OcclusionLayerMask,
                        ListenerObject: listenerObject,
                        SourceObject: go,
                        PerObstacleFactor: source.OcclusionPerObstacleFactor);
                    targetOcclusion = Math.Clamp(OcclusionProvider.EvaluateOcclusion(req), 0f, 1f);
                }

                if (deltaTime <= 0f || source.OcclusionSmoothingSeconds <= 1.0e-5f)
                {
                    source.SmoothedOcclusion = targetOcclusion;
                }
                else
                {
                    float alpha = AudioMath.SmoothingAlpha(deltaTime, source.OcclusionSmoothingSeconds);
                    source.SmoothedOcclusion += (targetOcclusion - source.SmoothedOcclusion) * alpha;
                }

                // Automatic ambient random-container triggering.
                if (scene.IsStarted &&
                    source.RandomContainer is { TriggerMode: AudioRandomTriggerMode.Automatic } container &&
                    deltaTime > 0f)
                {
                    if (source.AutoTriggerCountdown < 0f)
                    {
                        source.AutoTriggerCountdown = container.NextAutoTriggerDelay();
                    }

                    source.AutoTriggerCountdown -= deltaTime;
                    if (source.AutoTriggerCountdown <= 0f)
                    {
                        _ = PlayOneShot(source, container, 1f);
                        source.AutoTriggerCountdown = container.NextAutoTriggerDelay();
                    }
                }
            }
        }
    }

    private void SyncVoicesLocked(GameObject? listenerObject)
    {
        _ = listenerObject;
        _engine.WithLockedVoices(voices =>
        {
            for (int i = 0; i < voices.Count; i++)
            {
                AudioVoice v = voices[i];
                if (!v.IsLive) continue;

                if (v.Owner is { } src)
                {
                    if (src.IsDestroyed || (!v.IsOneShot && (!src.Enabled || src.GameObject is { ActiveInHierarchy: false })))
                    {
                        v.State = AudioVoiceState.Stopped;
                        continue;
                    }

                    v.OwnerName = src.GameObject?.Name ?? v.OwnerName;
                    v.Pitch = src.Pitch;
                    v.Mute = src.Mute;
                    v.Priority = src.Priority;
                    v.IgnoreListenerPause = src.IgnoreListenerPause;
                    v.BypassEffects = src.BypassEffects;
                    if (!v.IsOneShot) v.Loop = src.Loop;
                    v.TargetGroup = src.OutputAudioMixerGroup ?? _engine.DefaultMixer.MasterGroup;
                    v.OcclusionFactor = src.SmoothedOcclusion;
                    v.OcclusionLowPassHz = src.OcclusionLowPassHz;

                    AudioSpatialResult spatial = ComputeSourceSpatial(src);
                    v.Spatial = spatial;
                    if (!v.IsOneShot)
                    {
                        src.LastDistanceAttenuation = spatial.DistanceAttenuation;
                    }
                }
                else if (v.IsWorldPointVoice)
                {
                    v.Spatial = ComputePointSpatial(v.FixedWorldPosition, v.FixedWorldVolume);
                }
            }
        });
    }

    private AudioVoice CreateVoiceForSource(
        AudioSource source,
        AudioClip clip,
        bool isOneShot,
        float volumeScale,
        float pitchScale,
        AudioRandomContainer? container)
    {
        AudioMixerGroup group = source.OutputAudioMixerGroup ?? _engine.DefaultMixer.MasterGroup;
        AudioSpatialResult spatial = ComputeSourceSpatial(source);
        if (!isOneShot)
        {
            source.LastDistanceAttenuation = spatial.DistanceAttenuation;
        }

        return new AudioVoice(_engine.AllocateVoiceId(), clip, source, isOneShot, container)
        {
            OwnerName = source.GameObject?.Name ?? "AudioSource",
            Pitch = source.Pitch,
            PitchScale = pitchScale,
            VolumeScale = volumeScale,
            Loop = !isOneShot && source.Loop,
            Mute = source.Mute,
            Priority = source.Priority,
            IgnoreListenerPause = source.IgnoreListenerPause,
            BypassEffects = source.BypassEffects,
            TargetGroup = group,
            Spatial = spatial,
            OcclusionFactor = source.SmoothedOcclusion,
            OcclusionLowPassHz = source.OcclusionLowPassHz
        };
    }

    private AudioSpatialResult ComputeSourceSpatial(AudioSource source)
    {
        Vector3 pos = source.GameObject?.Transform.WorldPosition ?? Vector3.Zero;
        AudioSourceSpatialInput input = new(
            Position: pos,
            Velocity: source.CurrentWorldVelocity,
            Volume: source.Volume,
            SpatialBlend: source.SpatialBlend,
            PanStereo: source.PanStereo,
            SpreadDegrees: source.Spread,
            DopplerLevel: source.DopplerLevel,
            MinDistance: source.MinDistance,
            MaxDistance: source.MaxDistance,
            RolloffMode: source.RolloffMode,
            ReverbZoneMix: source.ReverbZoneMix,
            BypassReverbZones: source.BypassReverbZones,
            IgnoreListenerVolume: source.IgnoreListenerVolume,
            OcclusionFactor: source.SmoothedOcclusion,
            OcclusionVolumeFactor: source.OcclusionVolumeFactor,
            SpeedOfSound: _speedOfSound,
            CustomRolloffCurve: source.GetCustomCurveDirect(AudioSourceCurveType.CustomRolloff),
            SpatialBlendCurve: source.GetCustomCurveDirect(AudioSourceCurveType.SpatialBlend),
            SpreadCurve: source.GetCustomCurveDirect(AudioSourceCurveType.Spread),
            ReverbZoneMixCurve: source.GetCustomCurveDirect(AudioSourceCurveType.ReverbZoneMix));
        return AudioSpatializer.Compute(_currentListenerState, input);
    }

    private AudioSpatialResult ComputePointSpatial(Vector3 position, float volume)
    {
        AudioSourceSpatialInput input = new(
            Position: position,
            Velocity: Vector3.Zero,
            Volume: volume,
            SpatialBlend: 1f,
            PanStereo: 0f,
            SpreadDegrees: 0f,
            DopplerLevel: 1f,
            MinDistance: 1f,
            MaxDistance: 500f,
            RolloffMode: AudioRolloffMode.Logarithmic,
            ReverbZoneMix: 1f,
            BypassReverbZones: false,
            IgnoreListenerVolume: false,
            OcclusionFactor: 0f,
            OcclusionVolumeFactor: 1f,
            SpeedOfSound: _speedOfSound);
        return AudioSpatializer.Compute(_currentListenerState, input);
    }

    private void ResolveRoutingAndContainer(AudioSource source)
    {
        if (source.OutputAudioMixerGroup is null && !string.IsNullOrWhiteSpace(source.MixerPath))
        {
            AudioMixer? mixer = AudioMixerAsset.Load(source.MixerPath);
            if (mixer is not null)
            {
                _engine.RegisterMixer(mixer);
                source.OutputAudioMixerGroup = mixer.FindGroup(source.MixerGroupName) ?? mixer.MasterGroup;
            }
        }

        if (source.RandomContainer is null && !string.IsNullOrWhiteSpace(source.ContainerPath))
        {
            ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(source.ContainerPath);
            if (handle.Load() is AudioRandomContainer loaded)
            {
                source.RandomContainer = loaded;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _sink?.Stop();
        _sink?.Dispose();
        _sink = null;
        _engine.Dispose();

        if (ReferenceEquals(Active, this))
        {
            Active = null;
        }
    }
}
