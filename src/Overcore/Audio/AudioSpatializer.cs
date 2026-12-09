using System.Numerics;

namespace Overcore.Audio;

/// <summary>Snapshot of the active <see cref="Components.AudioListener"/> frame used by the spatializer.</summary>
public readonly record struct AudioListenerState(
    Vector3 Position,
    Vector3 Velocity,
    Vector3 Forward,
    Vector3 Up,
    Vector3 Right,
    float Volume,
    bool Paused,
    string Name)
{
    public static AudioListenerState Default { get; } = new(
        Position: Vector3.Zero,
        Velocity: Vector3.Zero,
        Forward: -Vector3.UnitZ,
        Up: Vector3.UnitY,
        Right: Vector3.UnitX,
        Volume: 1f,
        Paused: false,
        Name: "DefaultListener");
}

/// <summary>Per-source acoustic inputs evaluated against <see cref="AudioListenerState"/>.</summary>
public readonly record struct AudioSourceSpatialInput(
    Vector3 Position,
    Vector3 Velocity,
    float Volume,
    float SpatialBlend,
    float PanStereo,
    float SpreadDegrees,
    float DopplerLevel,
    float MinDistance,
    float MaxDistance,
    AudioRolloffMode RolloffMode,
    float ReverbZoneMix,
    bool BypassReverbZones,
    bool IgnoreListenerVolume,
    float OcclusionFactor,
    float OcclusionVolumeFactor,
    float SpeedOfSound = AudioMath.SpeedOfSound,
    AudioCurve? CustomRolloffCurve = null,
    AudioCurve? SpatialBlendCurve = null,
    AudioCurve? SpreadCurve = null,
    AudioCurve? ReverbZoneMixCurve = null);

/// <summary>
/// Resolved stereo gain matrix and acoustic telemetry for a single voice.
/// For stereo sources, the 2×2 matrix maps <c>(inL, inR)</c> to <c>(outL, outR)</c>:
/// <c>outL = inL * GainLL + inR * GainRL</c>, <c>outR = inL * GainLR + inR * GainRR</c>.
/// For mono sources, <c>outL = sample * MonoGainL</c>, <c>outR = sample * MonoGainR</c>.
/// </summary>
public readonly record struct AudioSpatialResult(
    float Distance,
    float DistanceAttenuation,
    float EffectiveSpatialBlend,
    float EffectivePan,
    float EffectiveSpreadDegrees,
    float MonoGainL,
    float MonoGainR,
    float GainLL,
    float GainRL,
    float GainLR,
    float GainRR,
    float DopplerPitch,
    float EffectiveReverbSend,
    float Audibility);

/// <summary>
/// Pure-C# 3D audio spatializer: distance rolloff (Logarithmic/Linear/Custom), 2D↔3D <c>SpatialBlend</c>,
/// azimuth constant-power panning, stereo <c>Spread</c>, Doppler shift, reverb-zone send, and occlusion gain.
/// </summary>
public static class AudioSpatializer
{
    /// <summary>
    /// Evaluates amplitude attenuation for <paramref name="distance"/> given Unity-matching rolloff settings.
    /// Custom curves sample normalized distance <c>clamp(distance / maxDistance, 0, 1)</c>.
    /// </summary>
    public static float EvaluateDistanceAttenuation(
        float distance,
        float minDistance,
        float maxDistance,
        AudioRolloffMode mode,
        AudioCurve? customCurve = null)
    {
        float d = MathF.Max(0f, AudioMath.Sanitize(distance));
        float min = MathF.Max(0.001f, AudioMath.Sanitize(minDistance, 1f));
        float max = MathF.Max(min + 0.001f, AudioMath.Sanitize(maxDistance, 500f));

        return mode switch
        {
            AudioRolloffMode.Logarithmic =>
                d <= min ? 1f : min / Math.Clamp(d, min, max),

            AudioRolloffMode.Linear =>
                d <= min ? 1f : d >= max ? 0f : 1f - ((d - min) / (max - min)),

            AudioRolloffMode.Custom when customCurve is { Length: > 0 } =>
                MathF.Max(0f, customCurve.Evaluate(Math.Clamp(d / max, 0f, 1f))),

            _ => d <= min ? 1f : min / Math.Clamp(d, min, max)
        };
    }

    /// <summary>Computes stereo panning gains, attenuation, Doppler multiplier, and audibility score.</summary>
    public static AudioSpatialResult Compute(in AudioListenerState listener, in AudioSourceSpatialInput source)
    {
        Vector3 delta = source.Position - listener.Position;
        float distance = delta.Length();
        float maxDist = MathF.Max(0.002f, AudioMath.Sanitize(source.MaxDistance, 500f));
        float normDist = Math.Clamp(distance / maxDist, 0f, 1f);

        float spatialBlend = source.SpatialBlendCurve is { Length: > 0 }
            ? Math.Clamp(source.SpatialBlendCurve.Evaluate(normDist), 0f, 1f)
            : Math.Clamp(AudioMath.Sanitize(source.SpatialBlend, 1f), 0f, 1f);

        float spread = source.SpreadCurve is { Length: > 0 }
            ? Math.Clamp(source.SpreadCurve.Evaluate(normDist) * 360f, 0f, 360f)
            : Math.Clamp(AudioMath.Sanitize(source.SpreadDegrees), 0f, 360f);

        float baseReverbMix = source.ReverbZoneMixCurve is { Length: > 0 }
            ? Math.Clamp(source.ReverbZoneMixCurve.Evaluate(normDist), 0f, 1.1f)
            : Math.Clamp(AudioMath.Sanitize(source.ReverbZoneMix, 1f), 0f, 1.1f);

        float attenuation3D = EvaluateDistanceAttenuation(
            distance, source.MinDistance, source.MaxDistance, source.RolloffMode, source.CustomRolloffCurve);
        float effectiveAttenuation = 1f + ((attenuation3D - 1f) * spatialBlend);

        float occlusion = Math.Clamp(AudioMath.Sanitize(source.OcclusionFactor), 0f, 1f);
        float occlusionMinGain = Math.Clamp(AudioMath.Sanitize(source.OcclusionVolumeFactor, 0.35f), 0f, 1f);
        float occlusionGain = 1f - (occlusion * (1f - occlusionMinGain));
        // Only apply 3D occlusion proportionally to SpatialBlend so 2D UI/music stays untouched.
        float effectiveOcclusionGain = 1f + ((occlusionGain - 1f) * spatialBlend);

        float listenerGain = source.IgnoreListenerVolume
            ? 1f
            : Math.Clamp(AudioMath.Sanitize(listener.Volume, 1f), 0f, 4f);

        float baseVolume = MathF.Max(0f, AudioMath.Sanitize(source.Volume, 1f));
        float totalGain = baseVolume * effectiveAttenuation * effectiveOcclusionGain * listenerGain;

        // 3D azimuth pan via projection onto listener right vector (-1 = left, +1 = right).
        float pan3D = 0f;
        if (distance > 1.0e-5f)
        {
            Vector3 right = listener.Right.LengthSquared() > 1.0e-6f
                ? Vector3.Normalize(listener.Right)
                : Vector3.UnitX;
            Vector3 dir = delta / distance;
            pan3D = Math.Clamp(Vector3.Dot(dir, right), -1f, 1f);
        }

        // Blend pan3D toward center smoothly as Spread grows past 0° so wide ambient sources envelop both ears.
        float spreadCenterFactor = 1f - Math.Clamp(spread / 180f, 0f, 1f);
        float spreadPan3D = pan3D * spreadCenterFactor;

        float pan2D = Math.Clamp(AudioMath.Sanitize(source.PanStereo), -1f, 1f);
        float effectivePan = pan2D + ((spreadPan3D - pan2D) * spatialBlend);

        // Mono gain pair (normalized so centered 2D mono reaches unity cleanly when pan == 0: cos/sin * sqrt(2) at center would be +3 dB;
        // standard constant-power gives equal acoustic energy across the stereo field).
        AudioMath.ComputeConstantPowerPan(effectivePan, out float panL, out float panR);
        float monoGainL = panL * totalGain;
        float monoGainR = panR * totalGain;

        // 2x2 stereo panning + spread matrix:
        // - In 2D (spatialBlend = 0): standard balance pan keeping L/R separation.
        // - In 3D (spatialBlend = 1): spread = 0° collapses stereo source to a point panned at pan3D;
        //   spread = 180° delivers full L/R separation; spread = 360° swaps channels around the listener.
        float balanceL = pan2D <= 0f ? 1f : MathF.Cos(pan2D * (MathF.PI * 0.5f));
        float balanceR = pan2D >= 0f ? 1f : MathF.Cos(-pan2D * (MathF.PI * 0.5f));

        float halfSpreadRad = spread * (MathF.PI / 360f);
        // Compute left-channel and right-channel virtual directions separated by Spread around pan3D.
        float centerAzimuth = MathF.Asin(Math.Clamp(pan3D, -1f, 1f));
        float leftPan3D = MathF.Sin(centerAzimuth - halfSpreadRad);
        float rightPan3D = MathF.Sin(centerAzimuth + halfSpreadRad);
        AudioMath.ComputeConstantPowerPan(leftPan3D, out float ll3, out float lr3);
        AudioMath.ComputeConstantPowerPan(rightPan3D, out float rl3, out float rr3);

        // Scale point-collapsed sum by 1/sqrt(2) at 0°/360° (where L & R overlap) and smoothly rise to 1.0 at 180°
        // (full discrete L/R separation) so loudness stays continuous across the entire spread range and matches 2D.
        float separation = MathF.Abs(MathF.Sin(halfSpreadRad));
        float collapseNorm = 0.70710678f + ((1f - 0.70710678f) * separation);
        ll3 *= collapseNorm;
        lr3 *= collapseNorm;
        rl3 *= collapseNorm;
        rr3 *= collapseNorm;

        float invBlend = 1f - spatialBlend;
        float gainLL = ((balanceL * invBlend) + (ll3 * spatialBlend)) * totalGain;
        float gainRL = (rl3 * spatialBlend) * totalGain;
        float gainLR = (lr3 * spatialBlend) * totalGain;
        float gainRR = ((balanceR * invBlend) + (rr3 * spatialBlend)) * totalGain;

        float dopplerRaw = AudioMath.ComputeDopplerPitch(
            listener.Position, listener.Velocity,
            source.Position, source.Velocity,
            source.DopplerLevel,
            source.SpeedOfSound);
        float dopplerPitch = 1f + ((dopplerRaw - 1f) * spatialBlend);

        float reverbSend = source.BypassReverbZones ? 0f : baseReverbMix * spatialBlend;
        float audibility = MathF.Max(totalGain * MathF.Max(panL, panR), 0f);

        return new AudioSpatialResult(
            Distance: distance,
            DistanceAttenuation: effectiveAttenuation,
            EffectiveSpatialBlend: spatialBlend,
            EffectivePan: effectivePan,
            EffectiveSpreadDegrees: spread,
            MonoGainL: monoGainL,
            MonoGainR: monoGainR,
            GainLL: gainLL,
            GainRL: gainRL,
            GainLR: gainLR,
            GainRR: gainRR,
            DopplerPitch: dopplerPitch,
            EffectiveReverbSend: reverbSend,
            Audibility: audibility);
    }
}
