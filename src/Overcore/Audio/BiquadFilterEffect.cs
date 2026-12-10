namespace Overcore.Audio;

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

