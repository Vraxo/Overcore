namespace Overcore.Audio;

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
