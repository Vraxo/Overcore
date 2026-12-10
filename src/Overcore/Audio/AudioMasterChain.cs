namespace Overcore.Audio;

/// <summary>
/// The master half of a mix block: the shared reverb return bus, the listener insert chain, the mono
/// downmix, the safety limiter, the master meters and the output ring the listener reads back.
/// Holds no lock of its own; the engine calls it under its gate.
/// </summary>
internal sealed class AudioMasterChain
{
    private const int OutputRingFrames = 8192;

    private readonly ReverbEffect _reverbReturn = new();
    private readonly LimiterEffect _masterLimiter = new() { CeilingDb = -0.3f, ReleaseMs = 60f };
    private readonly float[] _outputRing = new float[OutputRingFrames * 2];
    private int _outputRingWriteFrame;

    private float[] _reverbSendBuffer = [];
    private float[] _masterScratch = [];

    private float _lastMasterPeakDb = AudioMath.MinDecibels;
    private float _lastMasterRmsDb = AudioMath.MinDecibels;
    private bool _lastMasterClipping;

    public float LastMasterPeakDb => _lastMasterPeakDb;
    public float LastMasterRmsDb => _lastMasterRmsDb;
    public bool LastMasterClipping => _lastMasterClipping;
    public float LimiterReductionDb => _masterLimiter.GainReductionDb;

    /// <summary>The shared reverb bus, whose settings follow the zones around the listener.</summary>
    public ReverbEffect ReverbReturn => _reverbReturn;

    /// <summary>The wet send the voices fill and the reverb return reads.</summary>
    public Span<float> ReverbSend(int samples) => _reverbSendBuffer.AsSpan(0, samples);

    /// <summary>The master accumulator the mixer graphs sum into.</summary>
    public Span<float> Master(int samples) => _masterScratch.AsSpan(0, samples);

    public void EnsureScratch(int requiredSamples)
    {
        if (_reverbSendBuffer.Length < requiredSamples)
        {
            _reverbSendBuffer = new float[requiredSamples];
        }

        if (_masterScratch.Length < requiredSamples)
        {
            _masterScratch = new float[requiredSamples];
        }
    }

    /// <summary>Empties the wet send and the master accumulator for a new block.</summary>
    public void BeginBlock(int samples)
    {
        Array.Clear(_reverbSendBuffer, 0, samples);
        Array.Clear(_masterScratch, 0, samples);
    }

    /// <summary>
    /// Turns the summed master into the block's output: reverb return, listener inserts, optional mono
    /// downmix, clip detection, the safety limiter, the meters and the output ring.
    /// </summary>
    public void Finish(
        Span<float> output,
        int frames,
        int samples,
        int sampleRate,
        IReadOnlyList<IAudioDspEffect> listenerEffects,
        AudioSpeakerMode speakerMode,
        bool enableMasterLimiter,
        float reverbWeight)
    {
        // Process spatial AudioReverbZone return bus (only runs when wet level or tail is active).
        bool reverbActive = reverbWeight > 1.0e-4f || HasEnergy(_reverbSendBuffer.AsSpan(0, samples));
        if (reverbActive)
        {
            _reverbReturn.Process(_reverbSendBuffer.AsSpan(0, samples), frames, sampleRate);
            float reverbScale = reverbWeight > 1.0e-4f ? 1f : 0f;
            for (int i = 0; i < samples; i++)
            {
                _masterScratch[i] += _reverbSendBuffer[i] * reverbScale;
            }
        }

        // Apply listener insert DSP chain.
        for (int e = 0; e < listenerEffects.Count; e++)
        {
            IAudioDspEffect effect = listenerEffects[e];
            if (!effect.Bypass)
            {
                effect.Process(_masterScratch.AsSpan(0, samples), frames, sampleRate);
            }
        }

        // Mono downmix when AudioSpeakerMode.Mono is requested.
        if (speakerMode == AudioSpeakerMode.Mono)
        {
            for (int i = 0; i < samples; i += 2)
            {
                float mono = (_masterScratch[i] + _masterScratch[i + 1]) * 0.5f;
                _masterScratch[i] = mono;
                _masterScratch[i + 1] = mono;
            }
        }

        // Pre-limiter clip detection, followed by optional safety brickwall limiter.
        AudioMath.ComputePeakAndRms(_masterScratch.AsSpan(0, samples), out float prePeakL, out float prePeakR, out _, out _);
        _lastMasterClipping = MathF.Max(prePeakL, prePeakR) > 1.0f;

        if (enableMasterLimiter)
        {
            _masterLimiter.Process(_masterScratch.AsSpan(0, samples), frames, sampleRate);
        }

        AudioMath.ComputePeakAndRms(_masterScratch.AsSpan(0, samples), out float peakL, out float peakR, out float rmsL, out float rmsR);
        _lastMasterPeakDb = AudioMath.LinearToDecibels(MathF.Max(peakL, peakR));
        _lastMasterRmsDb = AudioMath.LinearToDecibels(MathF.Max(rmsL, rmsR));

        _masterScratch.AsSpan(0, samples).CopyTo(output);
        WriteOutputRing(_masterScratch.AsSpan(0, samples), frames);
    }

    public void GetOutputData(float[] samples, int channel)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0) return;

        int ch = channel == 1 ? 1 : 0;
        int count = Math.Min(samples.Length, OutputRingFrames);
        int start = _outputRingWriteFrame - count;
        if (start < 0) start += OutputRingFrames;

        for (int i = 0; i < count; i++)
        {
            int ringFrame = (start + i) % OutputRingFrames;
            samples[i] = _outputRing[(ringFrame * 2) + ch];
        }

        if (count < samples.Length)
        {
            Array.Clear(samples, count, samples.Length - count);
        }
    }

    private void WriteOutputRing(ReadOnlySpan<float> interleaved, int frames)
    {
        for (int f = 0; f < frames; f++)
        {
            int dst = _outputRingWriteFrame * 2;
            _outputRing[dst] = interleaved[f * 2];
            _outputRing[dst + 1] = interleaved[(f * 2) + 1];
            if (++_outputRingWriteFrame >= OutputRingFrames)
            {
                _outputRingWriteFrame = 0;
            }
        }
    }

    private static bool HasEnergy(ReadOnlySpan<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            if (MathF.Abs(samples[i]) > 1.0e-6f) return true;
        }

        return false;
    }
}
