namespace Overcore.Audio;

/// <summary>
/// Evaluates one <see cref="AudioMixer"/> graph for a block: per-group buffers, solo/mute, ducking keys,
/// inserts, faders, meters, pre/post-fader sends and parent routing.
/// Holds no lock of its own; the engine calls it under its gate.
/// </summary>
internal sealed class AudioMixerGraphRenderer
{
    private readonly Dictionary<AudioMixerGroup, float[]> _groupBuffers = [];
    private readonly Dictionary<AudioMixerGroup, (int Active, int Virtual)> _groupVoiceCounts = [];

    public (int Active, int Virtual) GetVoiceCounts(AudioMixerGroup group) =>
        _groupVoiceCounts.GetValueOrDefault(group);

    public void SetVoiceCounts(AudioMixerGroup group, int activeVoices, int virtualVoices) =>
        _groupVoiceCounts[group] = (activeVoices, virtualVoices);

    /// <summary>Clears every group buffer and voice counter for a new block.</summary>
    public void BeginBlock(IReadOnlyList<AudioMixer> mixers, int samples)
    {
        _groupVoiceCounts.Clear();
        for (int m = 0; m < mixers.Count; m++)
        {
            AudioMixer mixer = mixers[m];
            for (int g = 0; g < mixer.Groups.Count; g++)
            {
                AudioMixerGroup group = mixer.Groups[g];
                float[] buf = GroupBuffer(group, samples);
                Array.Clear(buf, 0, samples);
                _groupVoiceCounts[group] = (0, 0);
            }
        }
    }

    public void Evaluate(AudioMixer mixer, int frames, int samples, int sampleRate, Span<float> master)
    {
        bool anySolo = mixer.HasAnySolo();
        IReadOnlyList<AudioMixerGroup> order = mixer.GetEvaluationOrder();

        for (int i = 0; i < order.Count; i++)
        {
            AudioMixerGroup group = order[i];
            Span<float> buf = GroupBuffer(group, samples).AsSpan(0, samples);
            bool muted = mixer.IsGroupEffectivelyMuted(group, anySolo);

            // Pre-fader sends tap the bus before insert fader attenuation (muted still suppresses solo-excluded sends).
            if (!muted)
            {
                DispatchSends(mixer, group, buf, samples, preFader: true);
            }

            // Locate optional sidechain ducking key buffer (already rendered thanks to topological order).
            ReadOnlySpan<float> sidechain = default;
            if (!string.IsNullOrEmpty(group.DuckSourceGroupPath) &&
                mixer.FindGroup(group.DuckSourceGroupPath) is { } keyGroup &&
                _groupBuffers.TryGetValue(keyGroup, out float[]? keyBuf) &&
                keyBuf.Length >= samples)
            {
                sidechain = keyBuf.AsSpan(0, samples);
            }

            // Execute ordered insert DSP effects.
            if (!group.BypassEffects)
            {
                for (int e = 0; e < group.Effects.Count; e++)
                {
                    IAudioDspEffect effect = group.Effects[e];
                    if (!effect.Bypass)
                    {
                        effect.Process(buf, frames, sampleRate, sidechain);
                    }
                }
            }

            // Apply fader attenuation or mute.
            float faderGain = muted ? 0f : AudioMath.DecibelsToLinear(group.VolumeDb);
            if (faderGain == 0f)
            {
                buf.Clear();
            }
            else if (MathF.Abs(faderGain - 1f) > 1.0e-5f)
            {
                for (int s = 0; s < samples; s++)
                {
                    buf[s] *= faderGain;
                }
            }

            // Record live bus meter after fader.
            AudioMath.ComputePeakAndRms(buf, out float pL, out float pR, out float rL, out float rR);
            float maxPeak = MathF.Max(pL, pR);
            float maxRms = MathF.Max(rL, rR);
            (int activeVoices, int virtualVoices) = _groupVoiceCounts.GetValueOrDefault(group);
            group.Meter = new AudioMixerMeter(
                PeakLeft: pL,
                PeakRight: pR,
                RmsLeft: rL,
                RmsRight: rR,
                PeakDb: AudioMath.LinearToDecibels(maxPeak),
                RmsDb: AudioMath.LinearToDecibels(maxRms),
                Clipping: maxPeak > 1.0f,
                ActiveVoices: activeVoices,
                VirtualVoices: virtualVoices);

            // Post-fader sends.
            if (!muted)
            {
                DispatchSends(mixer, group, buf, samples, preFader: false);
            }

            // Route post-fader sum into parent group, or into the global output accumulator for Master.
            if (group.Parent is { } parent)
            {
                float[] parentBuf = GroupBuffer(parent, samples);
                for (int s = 0; s < samples; s++)
                {
                    parentBuf[s] += buf[s];
                }
            }
            else
            {
                for (int s = 0; s < samples; s++)
                {
                    master[s] += buf[s];
                }
            }
        }
    }

    private void DispatchSends(AudioMixer mixer, AudioMixerGroup source, ReadOnlySpan<float> buffer, int samples, bool preFader)
    {
        for (int s = 0; s < source.Sends.Count; s++)
        {
            AudioMixerSend send = source.Sends[s];
            if (send.PreFader != preFader) continue;

            float gain = AudioMath.DecibelsToLinear(send.LevelDb);
            if (gain <= 0f) continue;

            AudioMixerGroup? target = mixer.FindGroup(send.TargetGroupPath);
            if (target is null) continue;

            float[] targetBuf = GroupBuffer(target, samples);
            for (int i = 0; i < samples; i++)
            {
                targetBuf[i] += buffer[i] * gain;
            }
        }
    }

    public float[] GroupBuffer(AudioMixerGroup group, int requiredSamples)
    {
        if (_groupBuffers.TryGetValue(group, out float[]? existing) && existing.Length >= requiredSamples)
        {
            return existing;
        }

        float[] allocated = new float[requiredSamples];
        _groupBuffers[group] = allocated;
        return allocated;
    }

    public static float ComputeApproximateBusGain(AudioMixerGroup group)
    {
        float gain = 1f;
        bool anySolo = group.Mixer.HasAnySolo();
        for (AudioMixerGroup? cursor = group; cursor is not null; cursor = cursor.Parent)
        {
            if (cursor.Mixer.IsGroupEffectivelyMuted(cursor, anySolo))
            {
                return 0f;
            }

            gain *= AudioMath.DecibelsToLinear(cursor.VolumeDb);
        }

        return gain;
    }

    public void Clear()
    {
        _groupBuffers.Clear();
        _groupVoiceCounts.Clear();
    }
}
