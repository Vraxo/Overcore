namespace Overcore.Audio;

/// <summary>Stereo delay/echo line with optional ping-pong cross-feedback and low-pass tail damping.</summary>
public sealed class DelayEffect : IAudioDspEffect
{
    private const float MaxDelayMs = 2000f;
    private float _delayMs = 250f;
    private float _feedback = 0.35f;
    private float _wetMix = 0.35f;
    private float _dryMix = 1.0f;
    private float _dampingHz = 8000f;
    private bool _pingPong;

    private float[] _bufL = [];
    private float[] _bufR = [];
    private int _bufferSampleRate;
    private int _writeIndex;
    private float _dampStateL;
    private float _dampStateR;

    public string TypeName => "Delay";
    public string Name { get; set; } = "Delay";
    public bool Bypass { get; set; }

    public float DelayMs { get => _delayMs; set => _delayMs = Math.Clamp(AudioMath.Sanitize(value, 250f), 1f, MaxDelayMs); }
    public float Feedback { get => _feedback; set => _feedback = Math.Clamp(AudioMath.Sanitize(value, 0.35f), 0f, 0.96f); }
    public float WetMix { get => _wetMix; set => _wetMix = Math.Clamp(AudioMath.Sanitize(value, 0.35f), 0f, 1f); }
    public float DryMix { get => _dryMix; set => _dryMix = Math.Clamp(AudioMath.Sanitize(value, 1f), 0f, 1f); }
    public float DampingHz { get => _dampingHz; set => _dampingHz = Math.Clamp(AudioMath.Sanitize(value, 8000f), 400f, 20000f); }
    public bool PingPong { get => _pingPong; set => _pingPong = value; }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0) return;
        EnsureBuffer(sampleRate);

        int len = _bufL.Length;
        int delaySamples = Math.Clamp((int)MathF.Round(_delayMs * 0.001f * _bufferSampleRate), 1, len - 1);
        float dampAlpha = 1f - MathF.Exp((-2f * MathF.PI * MathF.Min(_dampingHz, _bufferSampleRate * 0.45f)) / _bufferSampleRate);

        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);
        for (int i = 0; i < count; i += 2)
        {
            int readIndex = _writeIndex - delaySamples;
            if (readIndex < 0) readIndex += len;

            float tapL = _bufL[readIndex];
            float tapR = _bufR[readIndex];

            _dampStateL = AudioMath.FlushDenormal(_dampStateL + (dampAlpha * (tapL - _dampStateL)));
            _dampStateR = AudioMath.FlushDenormal(_dampStateR + (dampAlpha * (tapR - _dampStateR)));

            float inL = interleavedStereo[i];
            float inR = interleavedStereo[i + 1];

            if (_pingPong)
            {
                _bufL[_writeIndex] = inL + (_dampStateR * _feedback);
                _bufR[_writeIndex] = inR + (_dampStateL * _feedback);
            }
            else
            {
                _bufL[_writeIndex] = inL + (_dampStateL * _feedback);
                _bufR[_writeIndex] = inR + (_dampStateR * _feedback);
            }

            interleavedStereo[i] = (inL * _dryMix) + (tapL * _wetMix);
            interleavedStereo[i + 1] = (inR * _dryMix) + (tapR * _wetMix);

            if (++_writeIndex >= len) _writeIndex = 0;
        }
    }

    public void Reset()
    {
        Array.Clear(_bufL);
        Array.Clear(_bufR);
        _writeIndex = 0;
        _dampStateL = _dampStateR = 0f;
    }

    public bool TrySetParameter(string name, float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "delayms": DelayMs = value; return true;
            case "feedback": Feedback = value; return true;
            case "wetmix": WetMix = value; return true;
            case "drymix": DryMix = value; return true;
            case "dampinghz": DampingHz = value; return true;
            case "pingpong": PingPong = value >= 0.5f; return true;
            default: return false;
        }
    }

    public bool TryGetParameter(string name, out float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "delayms": value = DelayMs; return true;
            case "feedback": value = Feedback; return true;
            case "wetmix": value = WetMix; return true;
            case "drymix": value = DryMix; return true;
            case "dampinghz": value = DampingHz; return true;
            case "pingpong": value = PingPong ? 1f : 0f; return true;
            default: value = 0f; return false;
        }
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["DelayMs"] = DelayMs,
        ["Feedback"] = Feedback,
        ["WetMix"] = WetMix,
        ["DryMix"] = DryMix,
        ["DampingHz"] = DampingHz,
        ["PingPong"] = PingPong ? 1f : 0f
    };

    public IAudioDspEffect Clone() => new DelayEffect
    {
        Name = Name,
        Bypass = Bypass,
        DelayMs = DelayMs,
        Feedback = Feedback,
        WetMix = WetMix,
        DryMix = DryMix,
        DampingHz = DampingHz,
        PingPong = PingPong
    };

    private void EnsureBuffer(int sampleRate)
    {
        int sr = Math.Max(8000, sampleRate);
        if (_bufferSampleRate == sr && _bufL.Length > 0) return;
        _bufferSampleRate = sr;
        int capacity = (int)MathF.Ceiling((MaxDelayMs * 0.001f) * sr) + 8;
        _bufL = new float[capacity];
        _bufR = new float[capacity];
        _writeIndex = 0;
        _dampStateL = _dampStateR = 0f;
    }
}

/// <summary>Stereo quadrature LFO modulated delay chorus.</summary>
public sealed class ChorusEffect : IAudioDspEffect
{
    private const float MaxBufferMs = 100f;
    private float _rateHz = 0.8f;
    private float _depthMs = 4.0f;
    private float _delayMs = 18.0f;
    private float _wetMix = 0.4f;
    private float _dryMix = 0.8f;
    private float _feedback = 0.1f;

    private float[] _bufL = [];
    private float[] _bufR = [];
    private int _sampleRate;
    private int _writeIndex;
    private double _phase;

    public string TypeName => "Chorus";
    public string Name { get; set; } = "Chorus";
    public bool Bypass { get; set; }

    public float RateHz { get => _rateHz; set => _rateHz = Math.Clamp(AudioMath.Sanitize(value, 0.8f), 0.05f, 10f); }
    public float DepthMs { get => _depthMs; set => _depthMs = Math.Clamp(AudioMath.Sanitize(value, 4f), 0f, 30f); }
    public float DelayMs { get => _delayMs; set => _delayMs = Math.Clamp(AudioMath.Sanitize(value, 18f), 1f, 60f); }
    public float WetMix { get => _wetMix; set => _wetMix = Math.Clamp(AudioMath.Sanitize(value, 0.4f), 0f, 1f); }
    public float DryMix { get => _dryMix; set => _dryMix = Math.Clamp(AudioMath.Sanitize(value, 0.8f), 0f, 1f); }
    public float Feedback { get => _feedback; set => _feedback = Math.Clamp(AudioMath.Sanitize(value, 0.1f), 0f, 0.7f); }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0) return;
        EnsureBuffer(sampleRate);

        int len = _bufL.Length;
        double phaseStep = (2.0 * Math.PI * _rateHz) / _sampleRate;
        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);

        for (int i = 0; i < count; i += 2)
        {
            float lfoL = (float)Math.Sin(_phase);
            float lfoR = (float)Math.Cos(_phase); // 90° stereo offset for lush width.
            _phase += phaseStep;
            if (_phase >= 2.0 * Math.PI) _phase -= 2.0 * Math.PI;

            float delayL = Math.Clamp((_delayMs + (lfoL * _depthMs)) * 0.001f * _sampleRate, 1f, len - 2f);
            float delayR = Math.Clamp((_delayMs + (lfoR * _depthMs)) * 0.001f * _sampleRate, 1f, len - 2f);

            float wetL = ReadInterpolated(_bufL, _writeIndex, delayL);
            float wetR = ReadInterpolated(_bufR, _writeIndex, delayR);

            float inL = interleavedStereo[i];
            float inR = interleavedStereo[i + 1];
            _bufL[_writeIndex] = AudioMath.FlushDenormal(inL + (wetL * _feedback));
            _bufR[_writeIndex] = AudioMath.FlushDenormal(inR + (wetR * _feedback));

            interleavedStereo[i] = (inL * _dryMix) + (wetL * _wetMix);
            interleavedStereo[i + 1] = (inR * _dryMix) + (wetR * _wetMix);

            if (++_writeIndex >= len) _writeIndex = 0;
        }
    }

    public void Reset()
    {
        Array.Clear(_bufL);
        Array.Clear(_bufR);
        _writeIndex = 0;
        _phase = 0;
    }

    public bool TrySetParameter(string name, float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "ratehz": RateHz = value; return true;
            case "depthms": DepthMs = value; return true;
            case "delayms": DelayMs = value; return true;
            case "wetmix": WetMix = value; return true;
            case "drymix": DryMix = value; return true;
            case "feedback": Feedback = value; return true;
            default: return false;
        }
    }

    public bool TryGetParameter(string name, out float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "ratehz": value = RateHz; return true;
            case "depthms": value = DepthMs; return true;
            case "delayms": value = DelayMs; return true;
            case "wetmix": value = WetMix; return true;
            case "drymix": value = DryMix; return true;
            case "feedback": value = Feedback; return true;
            default: value = 0f; return false;
        }
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["RateHz"] = RateHz,
        ["DepthMs"] = DepthMs,
        ["DelayMs"] = DelayMs,
        ["WetMix"] = WetMix,
        ["DryMix"] = DryMix,
        ["Feedback"] = Feedback
    };

    public IAudioDspEffect Clone() => new ChorusEffect
    {
        Name = Name,
        Bypass = Bypass,
        RateHz = RateHz,
        DepthMs = DepthMs,
        DelayMs = DelayMs,
        WetMix = WetMix,
        DryMix = DryMix,
        Feedback = Feedback
    };

    private static float ReadInterpolated(float[] buffer, int writeIndex, float delaySamples)
    {
        int len = buffer.Length;
        float pos = writeIndex - delaySamples;
        while (pos < 0f) pos += len;
        int idx0 = (int)pos % len;
        int idx1 = (idx0 + 1) % len;
        float frac = pos - MathF.Floor(pos);
        return buffer[idx0] + ((buffer[idx1] - buffer[idx0]) * frac);
    }

    private void EnsureBuffer(int sampleRate)
    {
        int sr = Math.Max(8000, sampleRate);
        if (_sampleRate == sr && _bufL.Length > 0) return;
        _sampleRate = sr;
        int cap = (int)MathF.Ceiling(MaxBufferMs * 0.001f * sr) + 8;
        _bufL = new float[cap];
        _bufR = new float[cap];
        _writeIndex = 0;
    }
}

/// <summary>
/// Freeverb-style stereo algorithmic reverb (8 parallel damped comb filters + 4 series Schroeder allpass diffusers
/// per channel, pre-delay buffer, and input HF low-pass filter). Powers both mixer reverb inserts and the shared
/// spatial <see cref="Components.AudioReverbZone"/> return bus.
/// </summary>
public sealed class ReverbEffect : IAudioDspEffect
{
    // Classic mutually-prime Jezar/Freeverb delay lengths defined at 44.1 kHz, scaled to engine sample rate.
    private static readonly int[] CombTunings44100 = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    private static readonly int[] AllpassTunings44100 = [556, 441, 341, 225];
    private const int StereoSpread44100 = 23;
    private const float MaxPreDelayMs = 200f;
    private const float FixedInputGain = 0.015f;

    private AudioReverbSettings _settings = AudioReverbSettings.FromPreset(AudioReverbPreset.Generic);
    private readonly BiquadFilterEffect _inputLowPass = new(BiquadFilterType.LowPass) { CutoffHz = 7500f };

    private CombFilter[] _combsL = [];
    private CombFilter[] _combsR = [];
    private AllpassFilter[] _allpassL = [];
    private AllpassFilter[] _allpassR = [];
    private float[] _preDelayL = [];
    private float[] _preDelayR = [];
    private int _preDelayWrite;
    private int _sampleRate;

    public ReverbEffect()
    {
    }

    public ReverbEffect(AudioReverbPreset preset)
    {
        ApplyPreset(preset);
    }

    public string TypeName => "Reverb";
    public string Name { get; set; } = "Reverb";
    public bool Bypass { get; set; }

    public AudioReverbSettings Settings
    {
        get => _settings;
        set => ApplySettings(value);
    }

    public void ApplyPreset(AudioReverbPreset preset) => ApplySettings(AudioReverbSettings.FromPreset(preset));

    public void ApplySettings(AudioReverbSettings settings)
    {
        _settings = settings.Clamped();
        _inputLowPass.CutoffHz = _settings.HighFrequencyCutHz;
    }

    public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
    {
        if (Bypass || frames <= 0) return;
        EnsureAllocated(sampleRate);

        float wetGain = AudioMath.DecibelsToLinear(_settings.WetLevelDb);
        float dryGain = AudioMath.DecibelsToLinear(_settings.DryLevelDb);
        // Derive comb feedback from both RoomSize and DecayTime (scaled safely below 0.985 for unconditional stability).
        float rtFactor = Math.Clamp(1f - (0.35f / MathF.Max(0.15f, _settings.DecayTime)), 0.1f, 0.98f);
        float feedback = Math.Clamp(0.45f + (0.52f * ((_settings.RoomSize * 0.5f) + (rtFactor * 0.5f))), 0.1f, 0.982f);
        float damp1 = _settings.Damping * 0.7f;
        float damp2 = 1f - damp1;
        float diffusion = 0.2f + (_settings.Diffusion * 0.35f);
        float wet1 = wetGain * ((_settings.StereoWidth * 0.5f) + 0.5f);
        float wet2 = wetGain * ((1f - _settings.StereoWidth) * 0.5f);

        int preLen = _preDelayL.Length;
        int preSamples = Math.Clamp((int)MathF.Round(_settings.PreDelayMs * 0.001f * _sampleRate), 0, preLen - 1);

        int count = Math.Min(frames * 2, interleavedStereo.Length & ~1);
        for (int i = 0; i < count; i += 2)
        {
            float inL = interleavedStereo[i];
            float inR = interleavedStereo[i + 1];

            float feedL = inL;
            float feedR = inR;
            _inputLowPass.ProcessSamplePair(ref feedL, ref feedR, _sampleRate);

            _preDelayL[_preDelayWrite] = feedL;
            _preDelayR[_preDelayWrite] = feedR;
            int preRead = _preDelayWrite - preSamples;
            if (preRead < 0) preRead += preLen;
            if (++_preDelayWrite >= preLen) _preDelayWrite = 0;

            float monoInput = (_preDelayL[preRead] + _preDelayR[preRead]) * FixedInputGain;
            float outL = 0f;
            float outR = 0f;

            for (int c = 0; c < _combsL.Length; c++)
            {
                outL += _combsL[c].Process(monoInput, feedback, damp1, damp2);
                outR += _combsR[c].Process(monoInput, feedback, damp1, damp2);
            }

            for (int a = 0; a < _allpassL.Length; a++)
            {
                outL = _allpassL[a].Process(outL, diffusion);
                outR = _allpassR[a].Process(outR, diffusion);
            }

            interleavedStereo[i] = (inL * dryGain) + (outL * wet1) + (outR * wet2);
            interleavedStereo[i + 1] = (inR * dryGain) + (outR * wet1) + (outL * wet2);
        }
    }

    public void Reset()
    {
        _inputLowPass.Reset();
        for (int i = 0; i < _combsL.Length; i++) { _combsL[i].Clear(); _combsR[i].Clear(); }
        for (int i = 0; i < _allpassL.Length; i++) { _allpassL[i].Clear(); _allpassR[i].Clear(); }
        Array.Clear(_preDelayL);
        Array.Clear(_preDelayR);
        _preDelayWrite = 0;
    }

    public bool TrySetParameter(string name, float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "roomsize": ApplySettings(_settings with { RoomSize = value }); return true;
            case "decaytime": ApplySettings(_settings with { DecayTime = value }); return true;
            case "damping": ApplySettings(_settings with { Damping = value }); return true;
            case "wetleveldb": ApplySettings(_settings with { WetLevelDb = value }); return true;
            case "dryleveldb": ApplySettings(_settings with { DryLevelDb = value }); return true;
            case "predelayms": ApplySettings(_settings with { PreDelayMs = value }); return true;
            case "highfrequencycuthz": ApplySettings(_settings with { HighFrequencyCutHz = value }); return true;
            case "diffusion": ApplySettings(_settings with { Diffusion = value }); return true;
            case "stereowidth": ApplySettings(_settings with { StereoWidth = value }); return true;
            default: return false;
        }
    }

    public bool TryGetParameter(string name, out float value)
    {
        switch (name.ToLowerInvariant())
        {
            case "roomsize": value = _settings.RoomSize; return true;
            case "decaytime": value = _settings.DecayTime; return true;
            case "damping": value = _settings.Damping; return true;
            case "wetleveldb": value = _settings.WetLevelDb; return true;
            case "dryleveldb": value = _settings.DryLevelDb; return true;
            case "predelayms": value = _settings.PreDelayMs; return true;
            case "highfrequencycuthz": value = _settings.HighFrequencyCutHz; return true;
            case "diffusion": value = _settings.Diffusion; return true;
            case "stereowidth": value = _settings.StereoWidth; return true;
            default: value = 0f; return false;
        }
    }

    public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
    {
        ["RoomSize"] = _settings.RoomSize,
        ["DecayTime"] = _settings.DecayTime,
        ["Damping"] = _settings.Damping,
        ["WetLevelDb"] = _settings.WetLevelDb,
        ["DryLevelDb"] = _settings.DryLevelDb,
        ["PreDelayMs"] = _settings.PreDelayMs,
        ["HighFrequencyCutHz"] = _settings.HighFrequencyCutHz,
        ["Diffusion"] = _settings.Diffusion,
        ["StereoWidth"] = _settings.StereoWidth
    };

    public IAudioDspEffect Clone()
    {
        ReverbEffect copy = new() { Name = Name, Bypass = Bypass };
        copy.ApplySettings(_settings);
        return copy;
    }

    private void EnsureAllocated(int sampleRate)
    {
        int sr = Math.Max(8000, sampleRate);
        if (_sampleRate == sr && _combsL.Length > 0) return;
        _sampleRate = sr;

        float scale = sr / 44100f;
        int spread = Math.Max(1, (int)MathF.Round(StereoSpread44100 * scale));

        _combsL = new CombFilter[CombTunings44100.Length];
        _combsR = new CombFilter[CombTunings44100.Length];
        for (int i = 0; i < CombTunings44100.Length; i++)
        {
            int len = Math.Max(16, (int)MathF.Round(CombTunings44100[i] * scale));
            _combsL[i] = new CombFilter(len);
            _combsR[i] = new CombFilter(len + spread);
        }

        _allpassL = new AllpassFilter[AllpassTunings44100.Length];
        _allpassR = new AllpassFilter[AllpassTunings44100.Length];
        for (int i = 0; i < AllpassTunings44100.Length; i++)
        {
            int len = Math.Max(16, (int)MathF.Round(AllpassTunings44100[i] * scale));
            _allpassL[i] = new AllpassFilter(len);
            _allpassR[i] = new AllpassFilter(len + spread);
        }

        int preCap = Math.Max(8, (int)MathF.Ceiling(MaxPreDelayMs * 0.001f * sr) + 4);
        _preDelayL = new float[preCap];
        _preDelayR = new float[preCap];
        _preDelayWrite = 0;
    }

    private struct CombFilter(int size)
    {
        private readonly float[] _buffer = new float[size];
        private int _index;
        private float _filterStore;

        public float Process(float input, float feedback, float damp1, float damp2)
        {
            float output = _buffer[_index];
            _filterStore = AudioMath.FlushDenormal((output * damp2) + (_filterStore * damp1));
            _buffer[_index] = AudioMath.FlushDenormal(input + (_filterStore * feedback));
            if (++_index >= _buffer.Length) _index = 0;
            return output;
        }

        public void Clear()
        {
            Array.Clear(_buffer);
            _index = 0;
            _filterStore = 0f;
        }
    }

    private struct AllpassFilter(int size)
    {
        private readonly float[] _buffer = new float[size];
        private int _index;

        public float Process(float input, float feedback)
        {
            float buffered = _buffer[_index];
            float output = -input + buffered;
            _buffer[_index] = AudioMath.FlushDenormal(input + (buffered * feedback));
            if (++_index >= _buffer.Length) _index = 0;
            return output;
        }

        public void Clear()
        {
            Array.Clear(_buffer);
            _index = 0;
        }
    }
}
