namespace Overcore.Audio;

/// <summary>Fast-attack stereo peak limiter preventing output clipping past <see cref="CeilingDb"/>.</summary>
public sealed class LimiterEffect : IAudioDspEffect
{
    private float _ceilingDb = -0.3f;
    private float _releaseMs = 60f;
    private float _gain = 1f;

    public string TypeName => "Limiter";
    public string Name { get; set; } = "Limiter";
    public bool Bypass { get; set; }

    public float CeilingDb { get => _ceilingDb; set => _ceilingDb = Math.Clamp(AudioMath.Sanitize(value, -0.3f), -24f, 0f); }
    public float ReleaseMs { get => _releaseMs; set => _releaseMs = Math.Clamp(AudioMath.Sanitize(value, 60f), 5f, 1000f); }
    public float GainReductionDb { get; private set; }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0)
        {
            GainReductionDb = 0f;
            return;
        }

        float ceiling = AudioMath.DecibelsToLinear(_ceilingDb);
        int sr = Math.Max(8000, sampleRate);
        float releaseCoeff = MathF.Exp(-1f / (MathF.Max(0.005f, _releaseMs * 0.001f) * sr));
        float gain = _gain;
        float lowestGain = 1f;

        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);
        for (int i = 0; i < count; i += 2)
        {
            float l = AudioMath.Sanitize(interleavedStereo[i]);
            float r = AudioMath.Sanitize(interleavedStereo[i + 1]);
            float peak = MathF.Max(MathF.Abs(l), MathF.Abs(r));
            float targetGain = peak > ceiling ? ceiling / peak : 1f;

            gain = targetGain < gain
                ? targetGain
                : targetGain + (releaseCoeff * (gain - targetGain));

            if (gain < lowestGain) lowestGain = gain;
            interleavedStereo[i] = Math.Clamp(l * gain, -ceiling, ceiling);
            interleavedStereo[i + 1] = Math.Clamp(r * gain, -ceiling, ceiling);
        }

        _gain = gain;
        GainReductionDb = lowestGain < 0.9999f ? 20f * MathF.Log10(lowestGain) : 0f;
    }

    public void Reset()
    {
        _gain = 1f;
        GainReductionDb = 0f;
    }

    public bool TrySetParameter(string name, float value)
    {
        if (name.Equals("CeilingDb", StringComparison.OrdinalIgnoreCase)) { CeilingDb = value; return true; }
        if (name.Equals("ReleaseMs", StringComparison.OrdinalIgnoreCase)) { ReleaseMs = value; return true; }
        return false;
    }

    public bool TryGetParameter(string name, out float value)
    {
        if (name.Equals("CeilingDb", StringComparison.OrdinalIgnoreCase)) { value = CeilingDb; return true; }
        if (name.Equals("ReleaseMs", StringComparison.OrdinalIgnoreCase)) { value = ReleaseMs; return true; }
        value = 0f;
        return false;
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["CeilingDb"] = CeilingDb,
        ["ReleaseMs"] = ReleaseMs
    };

    public IAudioDspEffect Clone() => new LimiterEffect
    {
        Name = Name,
        Bypass = Bypass,
        CeilingDb = CeilingDb,
        ReleaseMs = ReleaseMs
    };
}

