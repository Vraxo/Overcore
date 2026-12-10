namespace Overcore.Audio;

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

