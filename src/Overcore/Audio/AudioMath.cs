using System.Numerics;

namespace Overcore.Audio;

/// <summary>
/// DSP and acoustics helpers shared by the spatializer, mixer graph, filters, and voice renderer.
/// </summary>
public static class AudioMath
{
    /// <summary>Attenuation floor in decibels (matches Unity's AudioMixer -80 dB silence floor).</summary>
    public const float MinDecibels = -80f;

    /// <summary>Maximum positive bus/fader gain in decibels (matches Unity's AudioMixer +20 dB ceiling).</summary>
    public const float MaxDecibels = 20f;

    /// <summary>Default stereo engine sample rate in Hz.</summary>
    public const int DefaultSampleRate = 48000;

    /// <summary>Default DSP processing block size in stereo frames.</summary>
    public const int DefaultBlockSize = 256;

    /// <summary>Default speed of sound in dry air at 20 °C, in world units (metres) per second.</summary>
    public const float SpeedOfSound = 343f;

    /// <summary>Linear amplitude corresponding to <see cref="MinDecibels"/> (<c>10^(-80/20) = 1e-4</c>).</summary>
    public const float SilenceLinearThreshold = 1.0e-4f;

    /// <summary>Threshold below which filter feedback states are flushed to zero to prevent denormal stalls.</summary>
    public const float DenormalThreshold = 1.0e-20f;

    /// <summary>Converts decibels to linear amplitude gain; values at or below <see cref="MinDecibels"/> return 0.</summary>
    public static float DecibelsToLinear(float decibels)
    {
        if (!float.IsFinite(decibels) || decibels <= MinDecibels)
        {
            return 0f;
        }

        float clamped = MathF.Min(decibels, MaxDecibels);
        return MathF.Pow(10f, clamped * 0.05f);
    }

    /// <summary>Converts linear amplitude gain to decibels, clamped to <see cref="MinDecibels"/>.</summary>
    public static float LinearToDecibels(float linear)
    {
        if (!float.IsFinite(linear) || linear <= SilenceLinearThreshold)
        {
            return MinDecibels;
        }

        return Math.Clamp(20f * MathF.Log10(linear), MinDecibels, MaxDecibels);
    }

    /// <summary>Converts a musical pitch offset in semitones to a playback speed multiplier.</summary>
    public static float SemitonesToPitchRatio(float semitones)
    {
        if (!float.IsFinite(semitones))
        {
            return 1f;
        }

        return MathF.Pow(2f, Math.Clamp(semitones, -48f, 48f) / 12f);
    }

    /// <summary>Converts a positive playback speed multiplier to a semitone offset.</summary>
    public static float PitchRatioToSemitones(float ratio)
    {
        if (!float.IsFinite(ratio) || ratio <= 1.0e-5f)
        {
            return -48f;
        }

        return Math.Clamp(12f * MathF.Log2(ratio), -48f, 48f);
    }

    /// <summary>
    /// Constant-power sine/cosine stereo pan law for <paramref name="pan"/> in <c>[-1, +1]</c>.
    /// At center (<c>0</c>), both channels equal <c>sqrt(2) / 2</c> (~-3 dB) so acoustic power stays flat.
    /// </summary>
    public static void ComputeConstantPowerPan(float pan, out float left, out float right)
    {
        float clamped = Math.Clamp(Sanitize(pan), -1f, 1f);
        float angle = (clamped + 1f) * (MathF.PI * 0.25f);
        left = MathF.Cos(angle);
        right = MathF.Sin(angle);
    }

    /// <summary>
    /// Computes the classical Doppler pitch multiplier between a moving source and listener.
    /// Radial velocities are clamped below the speed of sound to avoid divide-by-zero singularities.
    /// </summary>
    public static float ComputeDopplerPitch(
        Vector3 listenerPosition,
        Vector3 listenerVelocity,
        Vector3 sourcePosition,
        Vector3 sourceVelocity,
        float dopplerLevel,
        float speedOfSound = SpeedOfSound)
    {
        if (!float.IsFinite(dopplerLevel) || dopplerLevel <= 0f)
        {
            return 1f;
        }

        float c = float.IsFinite(speedOfSound) && speedOfSound > 1f ? speedOfSound : SpeedOfSound;
        Vector3 delta = sourcePosition - listenerPosition;
        float distSq = delta.LengthSquared();
        if (distSq < 1.0e-8f)
        {
            return 1f;
        }

        Vector3 dirToSource = delta / MathF.Sqrt(distSq);
        // Positive vListener = moving toward source; positive vSource = moving away from listener.
        float maxRadial = c * 0.85f;
        float vListener = Math.Clamp(Vector3.Dot(listenerVelocity, dirToSource) * dopplerLevel, -maxRadial, maxRadial);
        float vSource = Math.Clamp(Vector3.Dot(sourceVelocity, dirToSource) * dopplerLevel, -maxRadial, maxRadial);

        float ratio = (c + vListener) / MathF.Max(1.0f, c + vSource);
        return Math.Clamp(ratio, 0.125f, 8.0f);
    }

    /// <summary>Exponential one-pole smoothing factor for a given time constant and step duration.</summary>
    public static float SmoothingAlpha(float deltaTime, float timeConstantSeconds)
    {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0f)
        {
            return 0f;
        }

        if (!float.IsFinite(timeConstantSeconds) || timeConstantSeconds <= 1.0e-5f)
        {
            return 1f;
        }

        return 1f - MathF.Exp(-deltaTime / timeConstantSeconds);
    }

    /// <summary>Gentle soft-knee clipper that preserves linearity inside <c>[-0.9, +0.9]</c> and bounds output to <c>[-1, +1]</c>.</summary>
    public static float SoftClip(float sample)
    {
        if (!float.IsFinite(sample))
        {
            return 0f;
        }

        const float knee = 0.9f;
        float abs = MathF.Abs(sample);
        if (abs <= knee)
        {
            return sample;
        }

        float excess = (abs - knee) / (1f - knee);
        float shaped = knee + (1f - knee) * MathF.Tanh(excess);
        return MathF.CopySign(shaped, sample);
    }

    /// <summary>Measures per-channel linear peak and RMS across an interleaved stereo buffer.</summary>
    public static void ComputePeakAndRms(
        ReadOnlySpan<float> interleavedStereo,
        out float peakLeft,
        out float peakRight,
        out float rmsLeft,
        out float rmsRight)
    {
        int frames = interleavedStereo.Length / 2;
        if (frames <= 0)
        {
            peakLeft = peakRight = rmsLeft = rmsRight = 0f;
            return;
        }

        float maxL = 0f;
        float maxR = 0f;
        double sumSqL = 0d;
        double sumSqR = 0d;

        for (int i = 0; i < frames * 2; i += 2)
        {
            float l = interleavedStereo[i];
            float r = interleavedStereo[i + 1];
            float al = MathF.Abs(l);
            float ar = MathF.Abs(r);
            if (al > maxL) maxL = al;
            if (ar > maxR) maxR = ar;
            sumSqL += (double)l * l;
            sumSqR += (double)r * r;
        }

        peakLeft = maxL;
        peakRight = maxR;
        rmsLeft = (float)Math.Sqrt(sumSqL / frames);
        rmsRight = (float)Math.Sqrt(sumSqR / frames);
    }

    /// <summary>Returns <paramref name="value"/> when finite, otherwise <paramref name="fallback"/>.</summary>
    public static float Sanitize(float value, float fallback = 0f) =>
        float.IsFinite(value) ? value : fallback;

    /// <summary>Flushes tiny subnormal-adjacent values to zero for IIR filter stability.</summary>
    public static float FlushDenormal(float value) =>
        MathF.Abs(value) < DenormalThreshold ? 0f : value;
}
