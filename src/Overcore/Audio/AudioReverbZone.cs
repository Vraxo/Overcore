using Overcore.Attributes;
using Overcore.Audio;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Spatial environmental reverb sphere (Unity's <c>AudioReverbZone</c>).
/// Inside <see cref="MinDistance"/> the zone contributes weight <c>1</c>; between <see cref="MinDistance"/> and
/// <see cref="MaxDistance"/> it fades smoothly to <c>0</c>. Multiple overlapping zones blend by weight.
/// </summary>
public sealed class AudioReverbZone : Component
{
    private float _minDistance = 10f;
    private float _maxDistance = 15f;
    private AudioReverbPreset _preset = AudioReverbPreset.Generic;
    private float _roomSize = 0.55f;
    private float _decayTime = 1.49f;
    private float _damping = 0.42f;
    private float _wetLevelDb = -8f;
    private float _preDelayMs = 11f;
    private float _highFrequencyCutHz = 7500f;
    private float _diffusion = 0.85f;
    private float _stereoWidth = 1f;

    /// <summary>Inner radius in world units where reverb reaches full weight.</summary>
    [Range(0f, 10000f, 0.25f)]
    public float MinDistance
    {
        get => _minDistance;
        set
        {
            float v = MathF.Max(0f, AudioMath.Sanitize(value, 10f));
            _minDistance = v;
            if (_maxDistance < _minDistance)
            {
                _maxDistance = _minDistance;
            }
        }
    }

    /// <summary>Outer radius in world units where reverb falls off to zero.</summary>
    [Range(0f, 10000f, 0.25f)]
    public float MaxDistance
    {
        get => _maxDistance;
        set => _maxDistance = MathF.Max(_minDistance, AudioMath.Sanitize(value, 15f));
    }

    /// <summary>Environmental preset; select <see cref="AudioReverbPreset.User"/> to drive custom parameters below.</summary>
    public AudioReverbPreset ReverbPreset
    {
        get => _preset;
        set
        {
            _preset = value;
            if (value != AudioReverbPreset.User)
            {
                AudioReverbSettings s = AudioReverbSettings.FromPreset(value);
                _roomSize = s.RoomSize;
                _decayTime = s.DecayTime;
                _damping = s.Damping;
                _wetLevelDb = s.WetLevelDb;
                _preDelayMs = s.PreDelayMs;
                _highFrequencyCutHz = s.HighFrequencyCutHz;
                _diffusion = s.Diffusion;
                _stereoWidth = s.StereoWidth;
            }
        }
    }

    [Range(0f, 1f, 0.01f)]
    public float RoomSize
    {
        get => _roomSize;
        set => _roomSize = Math.Clamp(AudioMath.Sanitize(value, 0.55f), 0f, 1f);
    }

    [Range(0.1f, 20f, 0.05f)]
    public float DecayTime
    {
        get => _decayTime;
        set => _decayTime = Math.Clamp(AudioMath.Sanitize(value, 1.49f), 0.1f, 20f);
    }

    [Range(0f, 1f, 0.01f)]
    public float Damping
    {
        get => _damping;
        set => _damping = Math.Clamp(AudioMath.Sanitize(value, 0.42f), 0f, 1f);
    }

    [Range(-80f, 6f, 0.25f)]
    public float WetLevelDb
    {
        get => _wetLevelDb;
        set => _wetLevelDb = Math.Clamp(AudioMath.Sanitize(value, -8f), AudioMath.MinDecibels, 6f);
    }

    [Range(0f, 200f, 0.5f)]
    public float PreDelayMs
    {
        get => _preDelayMs;
        set => _preDelayMs = Math.Clamp(AudioMath.Sanitize(value, 11f), 0f, 200f);
    }

    [Range(400f, 20000f, 25f)]
    public float HighFrequencyCutHz
    {
        get => _highFrequencyCutHz;
        set => _highFrequencyCutHz = Math.Clamp(AudioMath.Sanitize(value, 7500f), 400f, 20000f);
    }

    [Range(0f, 1f, 0.01f)]
    public float Diffusion
    {
        get => _diffusion;
        set => _diffusion = Math.Clamp(AudioMath.Sanitize(value, 0.85f), 0f, 1f);
    }

    [Range(0f, 1f, 0.01f)]
    public float StereoWidth
    {
        get => _stereoWidth;
        set => _stereoWidth = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 1f);
    }

    /// <summary>Evaluates this zone's normalized weight (<c>[0, 1]</c>) at <paramref name="listenerPosition"/>.</summary>
    public float EvaluateWeight(Vector3 listenerPosition, out float distance)
    {
        Vector3 center = GameObject?.Transform.WorldPosition ?? Vector3.Zero;
        distance = Vector3.Distance(center, listenerPosition);

        if (_preset == AudioReverbPreset.Off || _maxDistance <= 1.0e-5f)
        {
            return 0f;
        }

        if (distance <= _minDistance)
        {
            return 1f;
        }

        if (distance >= _maxDistance)
        {
            return 0f;
        }

        float span = _maxDistance - _minDistance;
        return span <= 1.0e-5f ? 0f : Math.Clamp(1f - ((distance - _minDistance) / span), 0f, 1f);
    }

    /// <summary>Resolves the effective <see cref="AudioReverbSettings"/> for this zone.</summary>
    [HideInInspector]
    public AudioReverbSettings EffectiveSettings => _preset == AudioReverbPreset.User
        ? new AudioReverbSettings(
            _roomSize, _decayTime, _damping, _wetLevelDb, AudioMath.MinDecibels,
            _preDelayMs, _highFrequencyCutHz, _diffusion, _stereoWidth).Clamped()
        : AudioReverbSettings.FromPreset(_preset);
}
