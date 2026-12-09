namespace Overcore.Audio;

/// <summary>
/// Real-time stereo float32 audio DSP effect node attached to an <see cref="AudioMixerGroup"/> or
/// <see cref="Components.AudioListener"/>. Game scripts can implement this interface directly in C#
/// and optionally register custom types with <see cref="AudioDspEffectFactory.Register"/>.
/// </summary>
public interface IAudioDspEffect
{
    /// <summary>Stable serialization type key (e.g. <c>"LowPass"</c>, <c>"Compressor"</c>, <c>"Reverb"</c>).</summary>
    string TypeName { get; }

    /// <summary>Display name inside the mixer group strip.</summary>
    string Name { get; set; }

    /// <summary>When true, audio passes through untouched.</summary>
    bool Bypass { get; set; }

    /// <summary>
    /// Processes <paramref name="frames"/> interleaved stereo frames in place.
    /// <paramref name="sidechainStereo"/> is populated when another bus ducks/keys this effect.
    /// </summary>
    void Process(
        Span<float> interleavedStereo,
        int frames,
        int sampleRate,
        ReadOnlySpan<float> sidechainStereo = default);

    /// <summary>Clears internal delay lines and filter states.</summary>
    void Reset();

    /// <summary>Sets a named numeric parameter, returning false if the parameter does not exist.</summary>
    bool TrySetParameter(string name, float value);

    /// <summary>Reads a named numeric parameter, returning false if the parameter does not exist.</summary>
    bool TryGetParameter(string name, out float value);

    /// <summary>Returns a snapshot of all serializable parameter names and current values.</summary>
    IReadOnlyDictionary<string, float> GetParameters();

    /// <summary>Creates a fresh copy with identical parameters and cleared DSP state.</summary>
    IAudioDspEffect Clone();
}

/// <summary>Creates built-in and user-registered <see cref="IAudioDspEffect"/> nodes by <see cref="IAudioDspEffect.TypeName"/>.</summary>
public static class AudioDspEffectFactory
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Func<IAudioDspEffect>> Custom = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string typeName, Func<IAudioDspEffect> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentNullException.ThrowIfNull(factory);
        lock (Gate)
        {
            Custom[typeName.Trim()] = factory;
        }
    }

    public static bool Unregister(string typeName)
    {
        lock (Gate)
        {
            return Custom.Remove(typeName);
        }
    }

    public static IAudioDspEffect? Create(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        string key = typeName.Trim();
        lock (Gate)
        {
            if (Custom.TryGetValue(key, out Func<IAudioDspEffect>? customFactory))
            {
                return customFactory();
            }
        }

        return key.ToLowerInvariant() switch
        {
            "biquad" or "biquadfilter" or "lowpass" => new BiquadFilterEffect(BiquadFilterType.LowPass),
            "highpass" => new BiquadFilterEffect(BiquadFilterType.HighPass),
            "bandpass" => new BiquadFilterEffect(BiquadFilterType.BandPass),
            "notch" => new BiquadFilterEffect(BiquadFilterType.Notch),
            "lowshelf" => new BiquadFilterEffect(BiquadFilterType.LowShelf),
            "highshelf" => new BiquadFilterEffect(BiquadFilterType.HighShelf),
            "peakingeq" => new BiquadFilterEffect(BiquadFilterType.PeakingEq),
            "parametriceq" or "eq" => new ParametricEqEffect(),
            "compressor" or "duckvolume" => new CompressorEffect(),
            "limiter" => new LimiterEffect(),
            "distortion" => new DistortionEffect(),
            "delay" or "echo" => new DelayEffect(),
            "chorus" => new ChorusEffect(),
            "reverb" => new ReverbEffect(),
            _ => null
        };
    }
}

/// <summary>Filter topology for <see cref="BiquadFilterEffect"/> (RBJ Audio EQ Cookbook).</summary>
public enum BiquadFilterType
{
    LowPass,
    HighPass,
    BandPass,
    Notch,
    LowShelf,
    HighShelf,
    PeakingEq
}

/// <summary>Second-order stereo IIR biquad filter (Transposed Direct Form II).</summary>
public sealed class BiquadFilterEffect : IAudioDspEffect
{
    private BiquadFilterType _filterType;
    private float _cutoffHz = 5000f;
    private float _q = 0.70710678f;
    private float _gainDb;

    private int _coeffSampleRate;
    private bool _dirty = true;
    private float _b0 = 1f, _b1, _b2, _a1, _a2;
    private float _z1L, _z2L, _z1R, _z2R;

    public BiquadFilterEffect(BiquadFilterType filterType = BiquadFilterType.LowPass)
    {
        _filterType = filterType;
        Name = filterType.ToString();
    }

    public string TypeName => _filterType switch
    {
        BiquadFilterType.LowPass => "LowPass",
        BiquadFilterType.HighPass => "HighPass",
        BiquadFilterType.BandPass => "BandPass",
        BiquadFilterType.Notch => "Notch",
        BiquadFilterType.LowShelf => "LowShelf",
        BiquadFilterType.HighShelf => "HighShelf",
        BiquadFilterType.PeakingEq => "PeakingEq",
        _ => "BiquadFilter"
    };

    public string Name { get; set; }
    public bool Bypass { get; set; }

    public BiquadFilterType FilterType
    {
        get => _filterType;
        set { if (_filterType != value) { _filterType = value; _dirty = true; } }
    }

    public float CutoffHz
    {
        get => _cutoffHz;
        set
        {
            float clamped = Math.Clamp(AudioMath.Sanitize(value, 5000f), 10f, 22000f);
            if (MathF.Abs(_cutoffHz - clamped) > 1.0e-3f) { _cutoffHz = clamped; _dirty = true; }
        }
    }

    public float Q
    {
        get => _q;
        set
        {
            float clamped = Math.Clamp(AudioMath.Sanitize(value, 0.7071f), 0.1f, 24f);
            if (MathF.Abs(_q - clamped) > 1.0e-4f) { _q = clamped; _dirty = true; }
        }
    }

    public float GainDb
    {
        get => _gainDb;
        set
        {
            float clamped = Math.Clamp(AudioMath.Sanitize(value), -36f, 36f);
            if (MathF.Abs(_gainDb - clamped) > 1.0e-4f) { _gainDb = clamped; _dirty = true; }
        }
    }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0) return;
        EnsureCoefficients(sampleRate);

        float b0 = _b0, b1 = _b1, b2 = _b2, a1 = _a1, a2 = _a2;
        float z1L = _z1L, z2L = _z2L, z1R = _z1R, z2R = _z2R;

        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);
        for (int i = 0; i < count; i += 2)
        {
            float inL = interleavedStereo[i];
            float outL = (b0 * inL) + z1L;
            z1L = (b1 * inL) - (a1 * outL) + z2L;
            z2L = (b2 * inL) - (a2 * outL);
            interleavedStereo[i] = outL;

            float inR = interleavedStereo[i + 1];
            float outR = (b0 * inR) + z1R;
            z1R = (b1 * inR) - (a1 * outR) + z2R;
            z2R = (b2 * inR) - (a2 * outR);
            interleavedStereo[i + 1] = outR;
        }

        _z1L = AudioMath.FlushDenormal(z1L);
        _z2L = AudioMath.FlushDenormal(z2L);
        _z1R = AudioMath.FlushDenormal(z1R);
        _z2R = AudioMath.FlushDenormal(z2R);
    }

    /// <summary>Processes a single stereo sample pair (used internally for per-voice occlusion filtering).</summary>
    internal void ProcessSamplePair(ref float left, ref float right, int sampleRate)
    {
        EnsureCoefficients(sampleRate);
        float outL = (_b0 * left) + _z1L;
        _z1L = AudioMath.FlushDenormal((_b1 * left) - (_a1 * outL) + _z2L);
        _z2L = AudioMath.FlushDenormal((_b2 * left) - (_a2 * outL));
        left = outL;

        float outR = (_b0 * right) + _z1R;
        _z1R = AudioMath.FlushDenormal((_b1 * right) - (_a1 * outR) + _z2R);
        _z2R = AudioMath.FlushDenormal((_b2 * right) - (_a2 * outR));
        right = outR;
    }

    public void Reset() => _z1L = _z2L = _z1R = _z2R = 0f;

    public bool TrySetParameter(string name, float value)
    {
        if (name.Equals("CutoffHz", StringComparison.OrdinalIgnoreCase) || name.Equals("Cutoff", StringComparison.OrdinalIgnoreCase))
        {
            CutoffHz = value;
            return true;
        }

        if (name.Equals("Q", StringComparison.OrdinalIgnoreCase) || name.Equals("Resonance", StringComparison.OrdinalIgnoreCase))
        {
            Q = value;
            return true;
        }

        if (name.Equals("GainDb", StringComparison.OrdinalIgnoreCase) || name.Equals("Gain", StringComparison.OrdinalIgnoreCase))
        {
            GainDb = value;
            return true;
        }

        return false;
    }

    public bool TryGetParameter(string name, out float value)
    {
        if (name.Equals("CutoffHz", StringComparison.OrdinalIgnoreCase) || name.Equals("Cutoff", StringComparison.OrdinalIgnoreCase))
        {
            value = _cutoffHz;
            return true;
        }

        if (name.Equals("Q", StringComparison.OrdinalIgnoreCase) || name.Equals("Resonance", StringComparison.OrdinalIgnoreCase))
        {
            value = _q;
            return true;
        }

        if (name.Equals("GainDb", StringComparison.OrdinalIgnoreCase) || name.Equals("Gain", StringComparison.OrdinalIgnoreCase))
        {
            value = _gainDb;
            return true;
        }

        value = 0f;
        return false;
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["CutoffHz"] = _cutoffHz,
        ["Q"] = _q,
        ["GainDb"] = _gainDb
    };

    public IAudioDspEffect Clone() => new BiquadFilterEffect(_filterType)
    {
        Name = Name,
        Bypass = Bypass,
        CutoffHz = _cutoffHz,
        Q = _q,
        GainDb = _gainDb
    };

    private void EnsureCoefficients(int sampleRate)
    {
        int sr = Math.Max(8000, sampleRate);
        if (!_dirty && _coeffSampleRate == sr) return;
        _coeffSampleRate = sr;
        _dirty = false;

        double nyquist = sr * 0.49;
        double freq = Math.Clamp(_cutoffHz, 10.0, nyquist);
        double w0 = 2.0 * Math.PI * freq / sr;
        double cosW0 = Math.Cos(w0);
        double sinW0 = Math.Sin(w0);
        double q = Math.Max(0.1, _q);
        double alpha = sinW0 / (2.0 * q);
        double a = Math.Pow(10.0, _gainDb / 40.0);

        double b0, b1, b2, a0, a1, a2;
        switch (_filterType)
        {
            case BiquadFilterType.LowPass:
                b0 = (1.0 - cosW0) * 0.5;
                b1 = 1.0 - cosW0;
                b2 = (1.0 - cosW0) * 0.5;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha;
                break;

            case BiquadFilterType.HighPass:
                b0 = (1.0 + cosW0) * 0.5;
                b1 = -(1.0 + cosW0);
                b2 = (1.0 + cosW0) * 0.5;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha;
                break;

            case BiquadFilterType.BandPass:
                b0 = alpha;
                b1 = 0.0;
                b2 = -alpha;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha;
                break;

            case BiquadFilterType.Notch:
                b0 = 1.0;
                b1 = -2.0 * cosW0;
                b2 = 1.0;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha;
                break;

            case BiquadFilterType.PeakingEq:
                b0 = 1.0 + (alpha * a);
                b1 = -2.0 * cosW0;
                b2 = 1.0 - (alpha * a);
                a0 = 1.0 + (alpha / a);
                a1 = -2.0 * cosW0;
                a2 = 1.0 - (alpha / a);
                break;

            case BiquadFilterType.LowShelf:
            {
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * (sinW0 * 0.5 * Math.Sqrt(2.0));
                b0 = a * ((a + 1.0) - ((a - 1.0) * cosW0) + twoSqrtAAlpha);
                b1 = 2.0 * a * ((a - 1.0) - ((a + 1.0) * cosW0));
                b2 = a * ((a + 1.0) - ((a - 1.0) * cosW0) - twoSqrtAAlpha);
                a0 = (a + 1.0) + ((a - 1.0) * cosW0) + twoSqrtAAlpha;
                a1 = -2.0 * ((a - 1.0) + ((a + 1.0) * cosW0));
                a2 = (a + 1.0) + ((a - 1.0) * cosW0) - twoSqrtAAlpha;
                break;
            }

            case BiquadFilterType.HighShelf:
            {
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * (sinW0 * 0.5 * Math.Sqrt(2.0));
                b0 = a * ((a + 1.0) + ((a - 1.0) * cosW0) + twoSqrtAAlpha);
                b1 = -2.0 * a * ((a - 1.0) + ((a + 1.0) * cosW0));
                b2 = a * ((a + 1.0) + ((a - 1.0) * cosW0) - twoSqrtAAlpha);
                a0 = (a + 1.0) - ((a - 1.0) * cosW0) + twoSqrtAAlpha;
                a1 = 2.0 * ((a - 1.0) - ((a + 1.0) * cosW0));
                a2 = (a + 1.0) - ((a - 1.0) * cosW0) - twoSqrtAAlpha;
                break;
            }

            default:
                b0 = a0 = 1.0;
                b1 = b2 = a1 = a2 = 0.0;
                break;
        }

        double invA0 = 1.0 / a0;
        _b0 = (float)(b0 * invA0);
        _b1 = (float)(b1 * invA0);
        _b2 = (float)(b2 * invA0);
        _a1 = (float)(a1 * invA0);
        _a2 = (float)(a2 * invA0);
    }
}

/// <summary>3-band stereo parametric equalizer (Low Shelf + Peaking Mid + High Shelf).</summary>
public sealed class ParametricEqEffect : IAudioDspEffect
{
    private readonly BiquadFilterEffect _low = new(BiquadFilterType.LowShelf) { CutoffHz = 120f };
    private readonly BiquadFilterEffect _mid = new(BiquadFilterType.PeakingEq) { CutoffHz = 1000f, Q = 1.0f };
    private readonly BiquadFilterEffect _high = new(BiquadFilterType.HighShelf) { CutoffHz = 6000f };

    public string TypeName => "ParametricEq";
    public string Name { get; set; } = "Parametric EQ";
    public bool Bypass { get; set; }

    public float LowFreqHz { get => _low.CutoffHz; set => _low.CutoffHz = value; }
    public float LowGainDb { get => _low.GainDb; set => _low.GainDb = value; }
    public float MidFreqHz { get => _mid.CutoffHz; set => _mid.CutoffHz = value; }
    public float MidQ { get => _mid.Q; set => _mid.Q = value; }
    public float MidGainDb { get => _mid.GainDb; set => _mid.GainDb = value; }
    public float HighFreqHz { get => _high.CutoffHz; set => _high.CutoffHz = value; }
    public float HighGainDb { get => _high.GainDb; set => _high.GainDb = value; }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0) return;
        if (MathF.Abs(_low.GainDb) > 0.01f) _low.Process(interleavedStereo, frames, sampleRate);
        if (MathF.Abs(_mid.GainDb) > 0.01f) _mid.Process(interleavedStereo, frames, sampleRate);
        if (MathF.Abs(_high.GainDb) > 0.01f) _high.Process(interleavedStereo, frames, sampleRate);
    }

    public void Reset()
    {
        _low.Reset();
        _mid.Reset();
        _high.Reset();
    }

    public bool TrySetParameter(string name, float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "lowfreqhz": LowFreqHz = value; return true;
            case "lowgaindb": LowGainDb = value; return true;
            case "midfreqhz": MidFreqHz = value; return true;
            case "midq": MidQ = value; return true;
            case "midgaindb": MidGainDb = value; return true;
            case "highfreqhz": HighFreqHz = value; return true;
            case "highgaindb": HighGainDb = value; return true;
            default: return false;
        }
    }

    public bool TryGetParameter(string name, out float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "lowfreqhz": value = LowFreqHz; return true;
            case "lowgaindb": value = LowGainDb; return true;
            case "midfreqhz": value = MidFreqHz; return true;
            case "midq": value = MidQ; return true;
            case "midgaindb": value = MidGainDb; return true;
            case "highfreqhz": value = HighFreqHz; return true;
            case "highgaindb": value = HighGainDb; return true;
            default: value = 0f; return false;
        }
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["LowFreqHz"] = LowFreqHz,
        ["LowGainDb"] = LowGainDb,
        ["MidFreqHz"] = MidFreqHz,
        ["MidQ"] = MidQ,
        ["MidGainDb"] = MidGainDb,
        ["HighFreqHz"] = HighFreqHz,
        ["HighGainDb"] = HighGainDb
    };

    public IAudioDspEffect Clone() => new ParametricEqEffect
    {
        Name = Name,
        Bypass = Bypass,
        LowFreqHz = LowFreqHz,
        LowGainDb = LowGainDb,
        MidFreqHz = MidFreqHz,
        MidQ = MidQ,
        MidGainDb = MidGainDb,
        HighFreqHz = HighFreqHz,
        HighGainDb = HighGainDb
    };
}

/// <summary>
/// Stereo soft-knee dynamics compressor with optional external sidechain keying (Unity's <c>Duck Volume</c>).
/// </summary>
public sealed class CompressorEffect : IAudioDspEffect
{
    private float _thresholdDb = -16f;
    private float _ratio = 4f;
    private float _attackMs = 10f;
    private float _releaseMs = 120f;
    private float _kneeDb = 4f;
    private float _makeupGainDb;
    private bool _useSidechain = true;
    private float _envelopeDb = AudioMath.MinDecibels;

    public string TypeName => "Compressor";
    public string Name { get; set; } = "Compressor";
    public bool Bypass { get; set; }

    public float ThresholdDb { get => _thresholdDb; set => _thresholdDb = Math.Clamp(AudioMath.Sanitize(value, -16f), -60f, 0f); }
    public float Ratio { get => _ratio; set => _ratio = Math.Clamp(AudioMath.Sanitize(value, 4f), 1f, 20f); }
    public float AttackMs { get => _attackMs; set => _attackMs = Math.Clamp(AudioMath.Sanitize(value, 10f), 0.1f, 500f); }
    public float ReleaseMs { get => _releaseMs; set => _releaseMs = Math.Clamp(AudioMath.Sanitize(value, 120f), 5f, 2000f); }
    public float KneeDb { get => _kneeDb; set => _kneeDb = Math.Clamp(AudioMath.Sanitize(value, 4f), 0f, 24f); }
    public float MakeupGainDb { get => _makeupGainDb; set => _makeupGainDb = Math.Clamp(AudioMath.Sanitize(value), -24f, 24f); }
    public bool UseSidechain { get => _useSidechain; set => _useSidechain = value; }

    /// <summary>Most recent gain reduction applied in dB (0 = idle, negative = attenuating).</summary>
    public float GainReductionDb { get; private set; }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0)
        {
            GainReductionDb = 0f;
            return;
        }

        int sr = Math.Max(8000, sampleRate);
        float attackCoeff = MathF.Exp(-1f / (MathF.Max(0.0001f, _attackMs * 0.001f) * sr));
        float releaseCoeff = MathF.Exp(-1f / (MathF.Max(0.001f, _releaseMs * 0.001f) * sr));
        float makeupLin = AudioMath.DecibelsToLinear(_makeupGainDb);
        bool keyed = _useSidechain && sidechainStereo.Length >= frames * 2;
        float envDb = _envelopeDb;
        float minGainDb = 0f;

        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);
        for (int i = 0; i < count; i += 2)
        {
            float keyL = keyed ? sidechainStereo[i] : interleavedStereo[i];
            float keyR = keyed ? sidechainStereo[i + 1] : interleavedStereo[i + 1];
            float detector = MathF.Max(MathF.Abs(keyL), MathF.Abs(keyR));
            float inputDb = detector <= AudioMath.SilenceLinearThreshold
                ? AudioMath.MinDecibels
                : 20f * MathF.Log10(detector);

            float coeff = inputDb > envDb ? attackCoeff : releaseCoeff;
            envDb = inputDb + (coeff * (envDb - inputDb));

            float over = envDb - _thresholdDb;
            float reductionDb;
            if (_kneeDb > 0.01f && MathF.Abs(over) * 2f <= _kneeDb)
            {
                float x = over + (_kneeDb * 0.5f);
                reductionDb = -((1f - (1f / _ratio)) * (x * x) / (2f * _kneeDb));
            }
            else if (over > 0f)
            {
                reductionDb = -over * (1f - (1f / _ratio));
            }
            else
            {
                reductionDb = 0f;
            }

            if (reductionDb < minGainDb) minGainDb = reductionDb;
            float gain = MathF.Pow(10f, reductionDb * 0.05f) * makeupLin;
            interleavedStereo[i] *= gain;
            interleavedStereo[i + 1] *= gain;
        }

        _envelopeDb = envDb;
        GainReductionDb = minGainDb;
    }

    public void Reset()
    {
        _envelopeDb = AudioMath.MinDecibels;
        GainReductionDb = 0f;
    }

    public bool TrySetParameter(string name, float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "thresholddb": ThresholdDb = value; return true;
            case "ratio": Ratio = value; return true;
            case "attackms": AttackMs = value; return true;
            case "releasems": ReleaseMs = value; return true;
            case "kneedb": KneeDb = value; return true;
            case "makeupgaindb": MakeupGainDb = value; return true;
            case "usesidechain": UseSidechain = value >= 0.5f; return true;
            default: return false;
        }
    }

    public bool TryGetParameter(string name, out float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "thresholddb": value = ThresholdDb; return true;
            case "ratio": value = Ratio; return true;
            case "attackms": value = AttackMs; return true;
            case "releasems": value = ReleaseMs; return true;
            case "kneedb": value = KneeDb; return true;
            case "makeupgaindb": value = MakeupGainDb; return true;
            case "usesidechain": value = UseSidechain ? 1f : 0f; return true;
            default: value = 0f; return false;
        }
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["ThresholdDb"] = ThresholdDb,
        ["Ratio"] = Ratio,
        ["AttackMs"] = AttackMs,
        ["ReleaseMs"] = ReleaseMs,
        ["KneeDb"] = KneeDb,
        ["MakeupGainDb"] = MakeupGainDb,
        ["UseSidechain"] = UseSidechain ? 1f : 0f
    };

    public IAudioDspEffect Clone() => new CompressorEffect
    {
        Name = Name,
        Bypass = Bypass,
        ThresholdDb = ThresholdDb,
        Ratio = Ratio,
        AttackMs = AttackMs,
        ReleaseMs = ReleaseMs,
        KneeDb = KneeDb,
        MakeupGainDb = MakeupGainDb,
        UseSidechain = UseSidechain
    };
}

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

/// <summary>Warm hyperbolic-tangent saturation/distortion with tone low-pass filter and wet/dry blend.</summary>
public sealed class DistortionEffect : IAudioDspEffect
{
    private readonly BiquadFilterEffect _tone = new(BiquadFilterType.LowPass) { CutoffHz = 8000f };
    private float _drive = 4f;
    private float _wetMix = 0.5f;
    private float _outputGainDb;

    public string TypeName => "Distortion";
    public string Name { get; set; } = "Distortion";
    public bool Bypass { get; set; }

    public float Drive { get => _drive; set => _drive = Math.Clamp(AudioMath.Sanitize(value, 4f), 1f, 50f); }
    public float ToneHz { get => _tone.CutoffHz; set => _tone.CutoffHz = value; }
    public float WetMix { get => _wetMix; set => _wetMix = Math.Clamp(AudioMath.Sanitize(value, 0.5f), 0f, 1f); }
    public float OutputGainDb { get => _outputGainDb; set => _outputGainDb = Math.Clamp(AudioMath.Sanitize(value), -24f, 12f); }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0) return;
        float norm = 1f / MathF.Tanh(_drive);
        float wet = _wetMix;
        float dry = 1f - wet;
        float outGain = AudioMath.DecibelsToLinear(_outputGainDb);

        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);
        for (int i = 0; i < count; i += 2)
        {
            float inL = interleavedStereo[i];
            float inR = interleavedStereo[i + 1];
            float satL = MathF.Tanh(inL * _drive) * norm;
            float satR = MathF.Tanh(inR * _drive) * norm;
            _tone.ProcessSamplePair(ref satL, ref satR, sampleRate);
            interleavedStereo[i] = ((inL * dry) + (satL * wet)) * outGain;
            interleavedStereo[i + 1] = ((inR * dry) + (satR * wet)) * outGain;
        }
    }

    public void Reset() => _tone.Reset();

    public bool TrySetParameter(string name, float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "drive": Drive = value; return true;
            case "tonehz": ToneHz = value; return true;
            case "wetmix": WetMix = value; return true;
            case "outputgaindb": OutputGainDb = value; return true;
            default: return false;
        }
    }

    public bool TryGetParameter(string name, out float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "drive": value = Drive; return true;
            case "tonehz": value = ToneHz; return true;
            case "wetmix": value = WetMix; return true;
            case "outputgaindb": value = OutputGainDb; return true;
            default: value = 0f; return false;
        }
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["Drive"] = Drive,
        ["ToneHz"] = ToneHz,
        ["WetMix"] = WetMix,
        ["OutputGainDb"] = OutputGainDb
    };

    public IAudioDspEffect Clone() => new DistortionEffect
    {
        Name = Name,
        Bypass = Bypass,
        Drive = Drive,
        ToneHz = ToneHz,
        WetMix = WetMix,
        OutputGainDb = OutputGainDb
    };
}
