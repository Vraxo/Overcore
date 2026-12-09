using Overcore.Attributes;
using Overcore.Audio;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Plays back an <see cref="AudioClip"/> or <see cref="AudioRandomContainer"/> in 2D or 3D space
/// (Unity's <c>AudioSource</c>), routed through an optional <see cref="AudioMixerGroup"/> with full
/// rolloff curves, Doppler, stereo spread, reverb-zone sends, voice virtualization, sample-accurate
/// scheduling, concurrent <c>PlayOneShot</c> polyphony, and built-in physics wall occlusion.
/// </summary>
public class AudioSource : Component
{
    private readonly Dictionary<AudioSourceCurveType, AudioCurve> _customCurves = [];

    private float _volume = 1.0f;
    private float _pitch = 1.0f;
    private int _priority = 128;
    private float _spatialBlend = 1.0f;
    private float _panStereo;
    private float _spread;
    private float _dopplerLevel = 1.0f;
    private float _minDistance = 1.0f;
    private float _maxDistance = 500.0f;
    private float _reverbZoneMix = 1.0f;
    private float _occlusionVolumeFactor = 0.35f;
    private float _occlusionLowPassHz = 900f;
    private float _occlusionSmoothingSeconds = 0.08f;
    private float _occlusionPerObstacleFactor = 1.0f;

    private AudioSystem? _audioSystem;
    private AudioVoice? _primaryVoice;
    private bool _hasStarted;
    private double _pendingStartSample;

    // Velocity & occlusion smoothing state maintained by AudioSystem.Update.
    internal bool HasPreviousWorldPosition;
    internal Vector3 PreviousWorldPosition;
    internal Vector3 CurrentWorldVelocity;
    internal float SmoothedOcclusion;
    internal float LastDistanceAttenuation = 1f;
    internal float AutoTriggerCountdown = -1f;

    [DragDropTarget("ASSET_PATH_AUDIO")]
    public string ClipName { get; set; } = string.Empty;

    [HideInInspector]
    public AudioClip? Clip { get; set; }

    /// <summary>Optional path to an <see cref="AudioMixer"/> (<c>.mixer</c> or <c>.asset</c>).</summary>
    [DragDropTarget(AudioMixerAsset.DragDropPayload)]
    public string MixerPath { get; set; } = string.Empty;

    /// <summary>Target group name or path inside the assigned mixer (defaults to <c>"Master"</c>).</summary>
    public string MixerGroupName { get; set; } = AudioMixer.MasterGroupName;

    /// <summary>Optional path to an <see cref="AudioRandomContainer"/> <c>.asset</c>.</summary>
    public string ContainerPath { get; set; } = string.Empty;

    [HideInInspector]
    public AudioMixerGroup? OutputAudioMixerGroup { get; set; }

    [HideInInspector]
    public AudioRandomContainer? RandomContainer { get; set; }

    [Range(0f, 1f, 0.01f)]
    public float Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 1f);
    }

    /// <summary>
    /// Playback speed multiplier. The inspector slider clamps to <c>[0.1, 3]</c>; scripts may assign
    /// negative values down to <c>-3</c> for reverse playback.
    /// </summary>
    [Range(0.1f, 3f, 0.01f)]
    public float Pitch
    {
        get => _pitch;
        set => _pitch = Math.Clamp(AudioMath.Sanitize(value, 1f), -3f, 3f);
    }

    public bool Loop { get; set; }
    public bool PlayOnAwake { get; set; } = true;
    public bool Mute { get; set; }

    /// <summary>Voice virtualization priority: <c>0</c> = highest (music/hero), <c>128</c> = default, <c>256</c> = lowest.</summary>
    [Range(0, 256, 1)]
    public int Priority
    {
        get => _priority;
        set => _priority = Math.Clamp(value, 0, 256);
    }

    /// <summary><c>0</c> = pure 2D (UI/music), <c>1</c> = full 3D spatialized sound.</summary>
    [Range(0f, 1f, 0.01f)]
    public float SpatialBlend
    {
        get => _spatialBlend;
        set => _spatialBlend = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 1f);
    }

    /// <summary>2D stereo pan balance (<c>-1</c> = hard left, <c>0</c> = center, <c>+1</c> = hard right).</summary>
    [Range(-1f, 1f, 0.01f)]
    public float PanStereo
    {
        get => _panStereo;
        set => _panStereo = Math.Clamp(AudioMath.Sanitize(value), -1f, 1f);
    }

    /// <summary>3D stereo spread angle in degrees (<c>0</c> = point source, <c>180</c> = full stereo width, <c>360</c> = surround wrap).</summary>
    [Range(0f, 360f, 1f)]
    public float Spread
    {
        get => _spread;
        set => _spread = Math.Clamp(AudioMath.Sanitize(value), 0f, 360f);
    }

    /// <summary>Doppler pitch shift strength (<c>0</c> = disabled, <c>1</c> = physically accurate).</summary>
    [Range(0f, 5f, 0.01f)]
    public float DopplerLevel
    {
        get => _dopplerLevel;
        set => _dopplerLevel = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 5f);
    }

    /// <summary>Distance inside which the sound stays at full volume.</summary>
    [Range(0.01f, 10000f, 0.1f)]
    public float MinDistance
    {
        get => _minDistance;
        set
        {
            float v = MathF.Max(0.01f, AudioMath.Sanitize(value, 1f));
            _minDistance = v;
            if (_maxDistance < _minDistance + 0.01f)
            {
                _maxDistance = _minDistance + 0.01f;
            }
        }
    }

    /// <summary>Outer rolloff distance (silence boundary for Linear rolloff, clamp distance for Logarithmic, range for Custom curves).</summary>
    [Range(0.02f, 100000f, 1f)]
    public float MaxDistance
    {
        get => _maxDistance;
        set => _maxDistance = MathF.Max(_minDistance + 0.01f, AudioMath.Sanitize(value, 500f));
    }

    /// <summary>Distance attenuation curve model.</summary>
    public AudioRolloffMode RolloffMode { get; set; } = AudioRolloffMode.Logarithmic;

    /// <summary>Wet send scalar feeding active <see cref="AudioReverbZone"/>s (<c>0..1.1</c>).</summary>
    [Range(0f, 1.1f, 0.01f)]
    public float ReverbZoneMix
    {
        get => _reverbZoneMix;
        set => _reverbZoneMix = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 1.1f);
    }

    public bool BypassEffects { get; set; }
    public bool BypassListenerEffects { get; set; }
    public bool BypassReverbZones { get; set; }
    public bool IgnoreListenerVolume { get; set; }
    public bool IgnoreListenerPause { get; set; }
    public AudioVelocityUpdateMode VelocityUpdateMode { get; set; } = AudioVelocityUpdateMode.Auto;

    // ---- Built-in Physics Audio Occlusion (extends Unity's AudioSource) ----

    /// <summary>Enables automatic raycast-based wall occlusion (volume attenuation + low-pass muffle).</summary>
    public bool EnableOcclusion { get; set; }

    /// <summary>Physics layers that block sound when <see cref="EnableOcclusion"/> is enabled.</summary>
    public LayerMask OcclusionLayerMask { get; set; } = LayerMask.Everything;

    /// <summary>Residual linear volume multiplier at full occlusion (<c>0</c> = silent behind wall, <c>1</c> = filter only).</summary>
    [Range(0f, 1f, 0.01f)]
    public float OcclusionVolumeFactor
    {
        get => _occlusionVolumeFactor;
        set => _occlusionVolumeFactor = Math.Clamp(AudioMath.Sanitize(value, 0.35f), 0f, 1f);
    }

    /// <summary>Low-pass filter cutoff frequency in Hz at full occlusion.</summary>
    [Range(100f, 20000f, 25f)]
    public float OcclusionLowPassHz
    {
        get => _occlusionLowPassHz;
        set => _occlusionLowPassHz = Math.Clamp(AudioMath.Sanitize(value, 900f), 100f, 20000f);
    }

    /// <summary>Exponential smoothing time constant in seconds so occlusion transitions never click.</summary>
    [Range(0f, 2f, 0.01f)]
    public float OcclusionSmoothingSeconds
    {
        get => _occlusionSmoothingSeconds;
        set => _occlusionSmoothingSeconds = Math.Clamp(AudioMath.Sanitize(value, 0.08f), 0f, 2f);
    }

    /// <summary>Occlusion amount contributed by each obstructing collider (<c>1</c> = single wall fully occludes).</summary>
    [Range(0.05f, 1f, 0.05f)]
    public float OcclusionPerObstacleFactor
    {
        get => _occlusionPerObstacleFactor;
        set => _occlusionPerObstacleFactor = Math.Clamp(AudioMath.Sanitize(value, 1f), 0.05f, 1f);
    }

    /// <summary>Flat <c>[time0, value0, ...]</c> pairs serialized when a custom rolloff curve is authored.</summary>
    public float[]? CustomRolloffPoints
    {
        get => _customCurves.TryGetValue(AudioSourceCurveType.CustomRolloff, out AudioCurve? c) && c.Length > 0
            ? c.ToPairArray()
            : null;
        set
        {
            if (value is null || value.Length < 2)
            {
                _customCurves.Remove(AudioSourceCurveType.CustomRolloff);
            }
            else
            {
                _customCurves[AudioSourceCurveType.CustomRolloff] = AudioCurve.FromPairArray(value);
            }
        }
    }

    // ---- Runtime Playback Inspection ----

    [HideInInspector]
    public bool IsPlaying => _primaryVoice is { State: AudioVoiceState.Playing or AudioVoiceState.Scheduled };

    [HideInInspector]
    public bool IsPaused => _primaryVoice is { State: AudioVoiceState.Paused };

    [HideInInspector]
    public bool IsVirtual => _primaryVoice is { IsVirtual: true, State: AudioVoiceState.Playing or AudioVoiceState.Scheduled };

    /// <summary>Current playhead position in seconds (Unity's <c>AudioSource.time</c>).</summary>
    [HideInInspector]
    public float Time
    {
        get
        {
            if (_primaryVoice is { IsLive: true } v && v.Clip.Frequency > 0)
            {
                return (float)(v.SamplePosition / v.Clip.Frequency);
            }

            if (Clip is { Frequency: > 0 } c)
            {
                return (float)(_pendingStartSample / c.Frequency);
            }

            return 0f;
        }
        set
        {
            float seconds = MathF.Max(0f, AudioMath.Sanitize(value));
            AudioClip? target = _primaryVoice?.Clip ?? Clip;
            if (target is { Frequency: > 0, Samples: > 0 })
            {
                double sample = Math.Clamp(seconds * target.Frequency, 0.0, Math.Max(0, target.Samples - 1));
                _pendingStartSample = sample;
                if (_primaryVoice is { IsLive: true } v)
                {
                    v.SamplePosition = sample;
                }
            }
            else
            {
                _pendingStartSample = 0.0;
            }
        }
    }

    /// <summary>Current playhead position in frames per channel (Unity's <c>AudioSource.timeSamples</c>).</summary>
    [HideInInspector]
    public int TimeSamples
    {
        get
        {
            if (_primaryVoice is { IsLive: true } v)
            {
                return (int)Math.Floor(v.SamplePosition);
            }

            return (int)Math.Floor(_pendingStartSample);
        }
        set
        {
            AudioClip? target = _primaryVoice?.Clip ?? Clip;
            double clamped = target is { Samples: > 0 }
                ? Math.Clamp(value, 0, target.Samples - 1)
                : Math.Max(0, value);
            _pendingStartSample = clamped;
            if (_primaryVoice is { IsLive: true } v)
            {
                v.SamplePosition = clamped;
            }
        }
    }

    /// <summary>Current smoothed occlusion strength (<c>0</c> = unobstructed, <c>1</c> = fully occluded).</summary>
    [HideInInspector]
    public float CurrentOcclusion => SmoothedOcclusion;

    /// <summary>Most recently evaluated 3D distance attenuation factor.</summary>
    [HideInInspector]
    public float CurrentDistanceAttenuation => LastDistanceAttenuation;

    internal AudioVoice? PrimaryVoice
    {
        get => _primaryVoice;
        set => _primaryVoice = value;
    }

    internal double ConsumePendingStartSample()
    {
        double s = _pendingStartSample;
        _pendingStartSample = 0.0;
        return s;
    }

    internal bool HasStarted => _hasStarted;

    /// <summary>Assigns a custom distance curve matching Unity's <c>AudioSource.SetCustomCurve</c>.</summary>
    public void SetCustomCurve(AudioSourceCurveType type, AudioCurve? curve)
    {
        if (curve is null || curve.Length == 0)
        {
            _customCurves.Remove(type);
            return;
        }

        _customCurves[type] = curve.Clone();
    }

    /// <summary>Returns a copy of a previously assigned custom curve, or <c>null</c> if none is set.</summary>
    public AudioCurve? GetCustomCurve(AudioSourceCurveType type) =>
        _customCurves.TryGetValue(type, out AudioCurve? curve) ? curve.Clone() : null;

    internal AudioCurve? GetCustomCurveDirect(AudioSourceCurveType type) =>
        _customCurves.TryGetValue(type, out AudioCurve? curve) ? curve : null;

    internal void Initialize(AudioSystem audioSystem)
    {
        _audioSystem = audioSystem;
    }

    internal void Start()
    {
        if (_hasStarted) return;
        _hasStarted = true;
        if (PlayOnAwake && Enabled && (GameObject?.ActiveInHierarchy ?? true))
        {
            if (RandomContainer is { TriggerMode: AudioRandomTriggerMode.Automatic } container)
            {
                AutoTriggerCountdown = 0f;
            }
            else if (Clip is not null || RandomContainer is not null)
            {
                Play();
            }
        }
    }

    public override void OnEnable()
    {
        _audioSystem ??= AudioSystem.Active;
        if (!_hasStarted && _audioSystem is not null && GameObject?.scene?.IsStarted == true)
        {
            Start();
        }
    }

    public override void OnDisable()
    {
        ResolveSystem()?.Stop(this, includeOneShots: false);
        HasPreviousWorldPosition = false;
        CurrentWorldVelocity = Vector3.Zero;
    }

    public override void OnDestroy()
    {
        ResolveSystem()?.Stop(this, includeOneShots: true);
        _primaryVoice = null;
        _audioSystem = null;
    }

    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _primaryVoice = null;
        _audioSystem = AudioSystem.Active;
        _hasStarted = false;
        _pendingStartSample = 0.0;
        HasPreviousWorldPosition = false;
        CurrentWorldVelocity = Vector3.Zero;
        SmoothedOcclusion = 0f;
        LastDistanceAttenuation = 1f;
        AutoTriggerCountdown = -1f;
    }

    // ---- Playback API (Unity AudioSource surface) ----

    /// <summary>Starts playing <see cref="Clip"/> (or triggers <see cref="RandomContainer"/> when assigned).</summary>
    public void Play() => PlayScheduled(-1d);

    /// <summary>Starts playback after a delay measured in 44.1 kHz samples (Unity's <c>AudioSource.Play(ulong delay)</c>).</summary>
    public void Play(ulong delaySamples)
    {
        double delaySeconds = delaySamples / 44100.0;
        PlayDelayed((float)delaySeconds);
    }

    /// <summary>Starts playback after <paramref name="delaySeconds"/> seconds on the DSP clock.</summary>
    public void PlayDelayed(float delaySeconds)
    {
        AudioSystem? system = ResolveSystem();
        if (system is null) return;
        double d = Math.Max(0.0, AudioMath.Sanitize(delaySeconds));
        system.PlayScheduled(this, d > 0.0 ? system.DspTime + d : -1d);
    }

    /// <summary>Starts playback at an exact engine <see cref="AudioSettings.DspTime"/> timestamp.</summary>
    public void PlayScheduled(double dspTime)
    {
        AudioSystem? system = ResolveSystem();
        if (system is null)
        {
            Logger.Warning($"[AudioSource] No active AudioSystem available for '{GameObject?.Name ?? "Unassigned"}'.");
            return;
        }

        if (Clip is null && RandomContainer is null)
        {
            Logger.Warning($"[AudioSource] No AudioClip or RandomContainer assigned to '{GameObject?.Name ?? "Unassigned"}'.");
            return;
        }

        system.PlayScheduled(this, dspTime);
    }

    /// <summary>Updates the scheduled start timestamp of a pending voice.</summary>
    public void SetScheduledStartTime(double dspTime) =>
        ResolveSystem()?.SetScheduledStartTime(this, dspTime);

    /// <summary>Schedules an exact stop timestamp on the active or pending primary voice.</summary>
    public void SetScheduledEndTime(double dspTime) =>
        ResolveSystem()?.SetScheduledEndTime(this, dspTime);

    /// <summary>Stops the primary voice (and resets playhead position to zero).</summary>
    public void Stop()
    {
        _pendingStartSample = 0.0;
        ResolveSystem()?.Stop(this, includeOneShots: false);
    }

    /// <summary>Stops both the primary voice and any concurrent <c>PlayOneShot</c> voices spawned by this source.</summary>
    public void StopAll()
    {
        _pendingStartSample = 0.0;
        ResolveSystem()?.Stop(this, includeOneShots: true);
    }

    /// <summary>Pauses the primary voice while preserving its exact playhead sample position.</summary>
    public void Pause() => ResolveSystem()?.Pause(this);

    /// <summary>Resumes a paused primary voice from where it paused.</summary>
    public void UnPause() => ResolveSystem()?.UnPause(this);

    /// <summary>
    /// Plays <paramref name="clip"/> once overlapping with any currently playing audio on this source
    /// (Unity's <c>AudioSource.PlayOneShot</c>).
    /// </summary>
    public void PlayOneShot(AudioClip clip, float volumeScale = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ResolveSystem()?.PlayOneShot(this, clip, volumeScale);
    }

    /// <summary>Picks and plays one randomized clip from <paramref name="container"/> overlapping with this source.</summary>
    public bool PlayOneShot(AudioRandomContainer container, float volumeScale = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(container);
        return ResolveSystem()?.PlayOneShot(this, container, volumeScale) ?? false;
    }

    /// <summary>Plays a transient 3D clip at <paramref name="position"/> without requiring a scene <see cref="AudioSource"/>.</summary>
    public static void PlayClipAtPoint(AudioClip clip, Vector3 position, float volume = 1.0f, AudioMixerGroup? group = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        AudioSystem.Active?.PlayClipAtPoint(clip, position, volume, group);
    }

    internal AudioSystem? ResolveSystem() => _audioSystem ??= AudioSystem.Active;
}
