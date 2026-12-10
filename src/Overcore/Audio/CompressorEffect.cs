namespace Overcore.Audio;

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

