namespace Overcore.Audio;

/// <summary>How a 3D <see cref="Components.AudioSource"/> attenuates across distance (Unity's <c>AudioRolloffMode</c>).</summary>
public enum AudioRolloffMode
{
    /// <summary>Inverse-distance attenuation (<c>MinDistance / clamp(distance, MinDistance, MaxDistance)</c>).</summary>
    Logarithmic,

    /// <summary>Linear falloff from 1 at <c>MinDistance</c> to 0 at <c>MaxDistance</c>.</summary>
    Linear,

    /// <summary>Sampled from the source's <see cref="AudioSourceCurveType.CustomRolloff"/> curve.</summary>
    Custom
}

/// <summary>Distance-mapped curves that can be customized on an <see cref="Components.AudioSource"/>.</summary>
public enum AudioSourceCurveType
{
    /// <summary>Amplitude attenuation over normalized distance <c>distance / MaxDistance</c> in <c>[0, 1]</c>.</summary>
    CustomRolloff,

    /// <summary>2D-to-3D blend factor (<c>[0, 1]</c>) over normalized distance.</summary>
    SpatialBlend,

    /// <summary>Reverb-zone wet send multiplier (<c>[0, 1.1]</c>) over normalized distance.</summary>
    ReverbZoneMix,

    /// <summary>Stereo spread angle normalized to <c>[0, 1]</c> (multiplied by 360°) over normalized distance.</summary>
    Spread
}

/// <summary>How Doppler velocity is tracked for an audio listener or source (Unity's <c>AudioVelocityUpdateMode</c>).</summary>
public enum AudioVelocityUpdateMode
{
    /// <summary>Uses frame-to-frame world transform delta automatically.</summary>
    Auto,

    /// <summary>Prefers fixed-step / physics velocity when a rigid body is attached.</summary>
    Fixed,

    /// <summary>Computes velocity from per-frame world position deltas.</summary>
    Dynamic
}

/// <summary>How an <see cref="Core.AudioClip"/> stores its sample data in memory.</summary>
public enum AudioClipLoadType
{
    /// <summary>Decodes the entire clip into an in-memory interleaved float32 array on load.</summary>
    DecompressOnLoad,

    /// <summary>Keeps sample data backed by an on-demand <see cref="IAudioSampleStream"/> for large music/ambience files.</summary>
    Streaming
}

/// <summary>One keyframe of an <see cref="AudioCurve"/>.</summary>
public readonly record struct AudioCurveKey(
    float Time,
    float Value,
    float InTangent = 0f,
    float OutTangent = 0f,
    bool UseTangents = false);

/// <summary>
/// A lightweight scalar keyframe curve for audio rolloff, spatial blend, spread, and reverb mix.
/// Supports both piecewise-linear keys and cubic Hermite tangent segments, plus flat <c>float[]</c> serialization.
/// </summary>
public sealed class AudioCurve
{
    private readonly List<AudioCurveKey> _keys = [];
    private bool _sorted = true;

    public AudioCurve()
    {
    }

    public AudioCurve(IEnumerable<AudioCurveKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (AudioCurveKey key in keys)
        {
            AddKey(key);
        }
    }

    /// <summary>Number of keyframes on the curve.</summary>
    public int Length => _keys.Count;

    /// <summary>Sorted read-only view of the curve's keyframes.</summary>
    public IReadOnlyList<AudioCurveKey> Keys
    {
        get
        {
            EnsureSorted();
            return _keys;
        }
    }

    /// <summary>Adds a linear keyframe at <paramref name="time"/> with value <paramref name="value"/>.</summary>
    public void AddKey(float time, float value) =>
        AddKey(new AudioCurveKey(time, value));

    /// <summary>Adds a cubic Hermite keyframe with explicit incoming and outgoing tangents.</summary>
    public void AddKey(float time, float value, float inTangent, float outTangent) =>
        AddKey(new AudioCurveKey(time, value, inTangent, outTangent, UseTangents: true));

    /// <summary>Adds a keyframe, replacing any existing key at the exact same timestamp.</summary>
    public void AddKey(AudioCurveKey key)
    {
        float time = AudioMath.Sanitize(key.Time);
        float value = AudioMath.Sanitize(key.Value);
        float inTan = AudioMath.Sanitize(key.InTangent);
        float outTan = AudioMath.Sanitize(key.OutTangent);
        AudioCurveKey clean = new(time, value, inTan, outTan, key.UseTangents);

        for (int i = 0; i < _keys.Count; i++)
        {
            if (MathF.Abs(_keys[i].Time - time) < 1.0e-6f)
            {
                _keys[i] = clean;
                return;
            }
        }

        _keys.Add(clean);
        _sorted = false;
    }

    /// <summary>Removes all keyframes.</summary>
    public void Clear()
    {
        _keys.Clear();
        _sorted = true;
    }

    /// <summary>Samples the curve at <paramref name="time"/>, clamping outside the first and last keyframes.</summary>
    public float Evaluate(float time)
    {
        if (_keys.Count == 0)
        {
            return 1f;
        }

        EnsureSorted();
        float t = AudioMath.Sanitize(time);

        if (_keys.Count == 1 || t <= _keys[0].Time)
        {
            return _keys[0].Value;
        }

        AudioCurveKey last = _keys[^1];
        if (t >= last.Time)
        {
            return last.Value;
        }

        // Binary search for the bracketing segment [lo, lo + 1].
        int lo = 0;
        int hi = _keys.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_keys[mid].Time <= t)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        AudioCurveKey a = _keys[lo];
        AudioCurveKey b = _keys[lo + 1];
        float dt = b.Time - a.Time;
        if (dt <= 1.0e-7f)
        {
            return b.Value;
        }

        float u = (t - a.Time) / dt;
        if (!a.UseTangents && !b.UseTangents)
        {
            return a.Value + (b.Value - a.Value) * u;
        }

        float u2 = u * u;
        float u3 = u2 * u;
        float h00 = (2f * u3) - (3f * u2) + 1f;
        float h10 = u3 - (2f * u2) + u;
        float h01 = (-2f * u3) + (3f * u2);
        float h11 = u3 - u2;
        return (h00 * a.Value) + (h10 * dt * a.OutTangent) + (h01 * b.Value) + (h11 * dt * b.InTangent);
    }

    /// <summary>Returns a deep copy of this curve.</summary>
    public AudioCurve Clone() => new(_keys);

    /// <summary>Packs keys as alternating <c>[time0, value0, time1, value1, ...]</c> for concise YAML serialization.</summary>
    public float[] ToPairArray()
    {
        EnsureSorted();
        float[] data = new float[_keys.Count * 2];
        for (int i = 0; i < _keys.Count; i++)
        {
            data[i * 2] = _keys[i].Time;
            data[(i * 2) + 1] = _keys[i].Value;
        }

        return data;
    }

    /// <summary>Builds a curve from alternating <c>[time0, value0, ...]</c> pairs.</summary>
    public static AudioCurve FromPairArray(ReadOnlySpan<float> pairs)
    {
        AudioCurve curve = new();
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            curve.AddKey(pairs[i], pairs[i + 1]);
        }

        return curve;
    }

    /// <summary>Creates a constant-value curve across <c>[0, 1]</c>.</summary>
    public static AudioCurve Constant(float value)
    {
        AudioCurve curve = new();
        curve.AddKey(0f, value);
        curve.AddKey(1f, value);
        return curve;
    }

    /// <summary>Creates a straight ramp from <paramref name="startValue"/> at <paramref name="startTime"/> to <paramref name="endValue"/> at <paramref name="endTime"/>.</summary>
    public static AudioCurve Linear(float startTime, float startValue, float endTime, float endValue)
    {
        AudioCurve curve = new();
        curve.AddKey(startTime, startValue);
        curve.AddKey(endTime, endValue);
        return curve;
    }

    private void EnsureSorted()
    {
        if (_sorted)
        {
            return;
        }

        _keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        _sorted = true;
    }
}
