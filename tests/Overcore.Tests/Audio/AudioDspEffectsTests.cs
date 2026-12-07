using AwesomeAssertions;
using Overcore.Audio;
using Xunit;

namespace Overcore.Tests.Audio;

public sealed class AudioDspEffectsTests
{
    private const int SampleRate = 48000;

    [Fact]
    public void BiquadLowPassAndHighPass_AttenuateStopBand()
    {
        float[] lowBuf = GenerateStereoSine(150f, frames: 4096);
        float[] highBuf = GenerateStereoSine(10000f, frames: 4096);

        BiquadFilterEffect lp = new(BiquadFilterType.LowPass) { CutoffHz = 1000f, Q = 0.7071f };
        lp.Process(lowBuf, 4096, SampleRate);
        lp.Reset();
        lp.Process(highBuf, 4096, SampleRate);

        MeasureTailRms(lowBuf).Should().BeGreaterThan(0.6f);
        MeasureTailRms(highBuf).Should().BeLessThan(0.05f);

        float[] lowBufHp = GenerateStereoSine(150f, frames: 4096);
        float[] highBufHp = GenerateStereoSine(10000f, frames: 4096);

        BiquadFilterEffect hp = new(BiquadFilterType.HighPass) { CutoffHz = 2500f, Q = 0.7071f };
        hp.Process(lowBufHp, 4096, SampleRate);
        hp.Reset();
        hp.Process(highBufHp, 4096, SampleRate);

        MeasureTailRms(lowBufHp).Should().BeLessThan(0.05f);
        MeasureTailRms(highBufHp).Should().BeGreaterThan(0.6f);
    }

    [Fact]
    public void ParametricEq_BoostsMidBand()
    {
        float[] buf = GenerateStereoSine(1000f, frames: 4096, amplitude: 0.25f);
        float baseline = MeasureTailRms(buf);

        ParametricEqEffect eq = new() { MidFreqHz = 1000f, MidGainDb = 6f, MidQ = 1f };
        eq.Process(buf, 4096, SampleRate);

        MeasureTailRms(buf).Should().BeGreaterThan(baseline * 1.7f);
    }

    [Fact]
    public void Compressor_ReducesLoudSignalAndSupportsSidechainDucking()
    {
        float[] loud = GenerateStereoSine(440f, frames: 4096, amplitude: 0.9f);
        float before = MeasureTailRms(loud);

        CompressorEffect comp = new() { ThresholdDb = -18f, Ratio = 6f, AttackMs = 1f, ReleaseMs = 50f, KneeDb = 0f };
        comp.Process(loud, 4096, SampleRate);
        MeasureTailRms(loud).Should().BeLessThan(before * 0.45f);
        comp.GainReductionDb.Should().BeLessThan(-4f);

        // Sidechain ducking: quiet music keyed by loud voice signal.
        float[] music = GenerateStereoSine(300f, frames: 4096, amplitude: 0.2f);
        float[] voice = GenerateStereoSine(800f, frames: 4096, amplitude: 0.9f);
        float musicBefore = MeasureTailRms(music);

        CompressorEffect ducker = new()
        {
            ThresholdDb = -20f,
            Ratio = 8f,
            AttackMs = 1f,
            ReleaseMs = 80f,
            UseSidechain = true
        };
        ducker.Process(music, 4096, SampleRate, sidechainStereo: voice);
        MeasureTailRms(music).Should().BeLessThan(musicBefore * 0.4f);
    }

    [Fact]
    public void Limiter_ClampsHotSignalToCeiling()
    {
        float[] hot = GenerateStereoSine(440f, frames: 2048, amplitude: 3.0f);
        LimiterEffect limiter = new() { CeilingDb = -1f, ReleaseMs = 40f };
        limiter.Process(hot, 2048, SampleRate);

        float expectedMax = AudioMath.DecibelsToLinear(-1f) + 0.01f;
        AudioMath.ComputePeakAndRms(hot, out float pL, out float pR, out _, out _);
        MathF.Max(pL, pR).Should().BeLessThanOrEqualTo(expectedMax);
        limiter.GainReductionDb.Should().BeLessThan(-6f);
    }

    [Fact]
    public void Distortion_RemainsFiniteAndAltersWaveform()
    {
        float[] clean = GenerateStereoSine(220f, frames: 1024, amplitude: 0.6f);
        float[] driven = [.. clean];

        DistortionEffect dist = new() { Drive = 12f, WetMix = 1f, ToneHz = 8000f };
        dist.Process(driven, 1024, SampleRate);

        driven.Should().OnlyContain(s => float.IsFinite(s) && MathF.Abs(s) <= 1.2f);
        MeasureTailRms(driven).Should().BeGreaterThan(MeasureTailRms(clean));
    }

    [Fact]
    public void Delay_ProducesEchoAtExactOffsetAndSupportsPingPong()
    {
        int frames = 1200;
        float[] buf = new float[frames * 2];
        buf[0] = 1f; // Left-only impulse at frame 0

        DelayEffect delay = new()
        {
            DelayMs = 10f, // 480 frames @ 48 kHz
            Feedback = 0.6f,
            DryMix = 1f,
            WetMix = 0.5f,
            DampingHz = 20000f,
            PingPong = true
        };
        delay.Process(buf, frames, SampleRate);

        buf[0].Should().BeApproximately(1f, 1e-4f);
        buf[1].Should().BeApproximately(0f, 1e-4f);
        // First echo returns on Left at frame 480; ping-pong cross-feedback bounces second echo to Right at frame 960.
        buf[480 * 2].Should().BeApproximately(0.5f, 0.01f);
        buf[(480 * 2) + 1].Should().BeApproximately(0f, 0.01f);
        buf[(960 * 2) + 1].Should().BeGreaterThan(0.15f);
        buf[960 * 2].Should().BeApproximately(0f, 0.01f);
    }

    [Fact]
    public void ChorusAndReverb_GenerateFiniteStereoTails()
    {
        float[] chorusBuf = GenerateStereoSine(440f, frames: 2048, amplitude: 0.5f);
        ChorusEffect chorus = new() { RateHz = 1.5f, DepthMs = 5f, WetMix = 0.5f };
        chorus.Process(chorusBuf, 2048, SampleRate);
        chorusBuf.Should().OnlyContain(s => float.IsFinite(s));
        MeasureTailRms(chorusBuf).Should().BeGreaterThan(0.1f);

        int revFrames = SampleRate / 2; // 0.5s
        float[] revBuf = new float[revFrames * 2];
        revBuf[0] = 1f;
        revBuf[1] = 1f;
        ReverbEffect reverb = new(AudioReverbPreset.Cave);
        reverb.Process(revBuf, revFrames, SampleRate);

        revBuf.Should().OnlyContain(s => float.IsFinite(s));
        // After pre-delay + comb lines fill, tail should carry unmistakable energy.
        AudioMath.ComputePeakAndRms(revBuf.AsSpan(4000 * 2, 12000 * 2), out float pL, out float pR, out _, out _);
        MathF.Max(pL, pR).Should().BeGreaterThan(0.01f);
    }

    [Fact]
    public void EffectFactory_CreatesBuiltInsAndCustomPluginsAndParameterRoundTrips()
    {
        foreach (string type in new[] { "LowPass", "HighPass", "BandPass", "Notch", "ParametricEq", "Compressor", "DuckVolume", "Limiter", "Distortion", "Delay", "Chorus", "Reverb" })
        {
            IAudioDspEffect? created = AudioDspEffectFactory.Create(type);
            created.Should().NotBeNull($"built-in effect '{type}' must resolve");
            created!.Clone().TypeName.Should().Be(created.TypeName);
        }

        AudioDspEffectFactory.Register("GainTest", () => new GainTestEffect());
        try
        {
            IAudioDspEffect custom = AudioDspEffectFactory.Create("GainTest")!;
            custom.TrySetParameter("Gain", 0.25f).Should().BeTrue();
            custom.TryGetParameter("Gain", out float val).Should().BeTrue();
            val.Should().BeApproximately(0.25f, 1e-6f);
        }
        finally
        {
            AudioDspEffectFactory.Unregister("GainTest").Should().BeTrue();
        }
    }

    private sealed class GainTestEffect : IAudioDspEffect
    {
        private float _gain = 1f;
        public string TypeName => "GainTest";
        public string Name { get; set; } = "Gain Test";
        public bool Bypass { get; set; }
        public void Process(Span<float> interleavedStereo, int frames, int sampleRate, ReadOnlySpan<float> sidechainStereo = default)
        {
            for (int i = 0; i < frames * 2; i++) interleavedStereo[i] *= _gain;
        }
        public void Reset() { }
        public bool TrySetParameter(string name, float value) { if (name != "Gain") return false; _gain = value; return true; }
        public bool TryGetParameter(string name, out float value) { value = _gain; return name == "Gain"; }
        public IReadOnlyDictionary<string, float> GetParameters() => new Dictionary<string, float> { ["Gain"] = _gain };
        public IAudioDspEffect Clone() => new GainTestEffect { _gain = _gain };
    }

    private static float[] GenerateStereoSine(float freqHz, int frames, float amplitude = 1f)
    {
        float[] buf = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float s = MathF.Sin(2f * MathF.PI * freqHz * i / SampleRate) * amplitude;
            buf[i * 2] = s;
            buf[(i * 2) + 1] = s;
        }

        return buf;
    }

    private static float MeasureTailRms(float[] stereo)
    {
        int half = (stereo.Length / 2) & ~1;
        AudioMath.ComputePeakAndRms(stereo.AsSpan(half), out _, out _, out float rL, out float rR);
        return (rL + rR) * 0.5f;
    }
}
