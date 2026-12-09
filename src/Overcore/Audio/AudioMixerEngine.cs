namespace Overcore.Audio;

/// <summary>
/// Pure-C# deterministic block-based stereo float32 DSP mixer engine.
/// Owns voice budgets, priority virtualization/stealing, hierarchical <see cref="AudioMixer"/> graph evaluation,
/// pre/post-fader sends, sidechain ducking, the shared spatial <see cref="ReverbEffect"/> return bus, master
/// brickwall limiting, output capture for <see cref="Components.AudioListener.GetOutputData"/>, and live telemetry.
/// </summary>
internal sealed class AudioMixerEngine : IDisposable
{
    private const int OutputRingFrames = 8192;

    private readonly object _gate = new();
    private readonly List<AudioVoice> _voices = [];
    private readonly List<AudioMixer> _registeredMixers = [];
    private readonly Dictionary<AudioMixerGroup, float[]> _groupBuffers = [];
    private readonly Dictionary<AudioMixerGroup, (int Active, int Virtual)> _groupVoiceCounts = [];
    private readonly ReverbEffect _reverbReturn = new();
    private readonly LimiterEffect _masterLimiter = new() { CeilingDb = -0.3f, ReleaseMs = 60f };
    private readonly float[] _outputRing = new float[OutputRingFrames * 2];
    private int _outputRingWriteFrame;

    private float[] _reverbSendBuffer = [];
    private float[] _masterScratch = [];
    private long _nextVoiceId = 1;
    private long _totalFramesRendered;
    private long _stolenVoiceCount;

    private AudioListenerState _listenerState = AudioListenerState.Default;
    private IReadOnlyList<IAudioDspEffect> _listenerEffects = [];
    private AudioReverbSettings _reverbSettings = AudioReverbSettings.Off;
    private float _reverbWeight;
    private IReadOnlyList<AudioReverbZoneTelemetry> _reverbZoneTelemetry = [];

    private float _lastMasterPeakDb = AudioMath.MinDecibels;
    private float _lastMasterRmsDb = AudioMath.MinDecibels;
    private bool _lastMasterClipping;
    private int _lastRealVoiceCount;
    private int _lastVirtualVoiceCount;
    private bool _disposed;

    public AudioMixerEngine(AudioConfiguration config)
    {
        SampleRate = Math.Clamp(config.SampleRate, 8000, 192000);
        BlockSize = Math.Clamp(config.DspBufferSize, 64, 4096);
        MaxRealVoices = Math.Clamp(config.NumRealVoices, 1, 256);
        MaxVirtualVoices = Math.Clamp(Math.Max(config.NumVirtualVoices, MaxRealVoices), 1, 4096);
        SpeakerMode = config.SpeakerMode;

        DefaultMixer = new AudioMixer { Name = "Default" };
        _registeredMixers.Add(DefaultMixer);
    }

    public AudioMixer DefaultMixer { get; }
    public int SampleRate { get; private set; }
    public int BlockSize { get; private set; }
    public int MaxRealVoices { get; set; }
    public int MaxVirtualVoices { get; set; }
    public AudioSpeakerMode SpeakerMode { get; set; }
    public bool EnableMasterLimiter { get; set; } = true;

    public double DspTime
    {
        get
        {
            lock (_gate)
            {
                return _totalFramesRendered / (double)SampleRate;
            }
        }
    }

    public long TotalFramesRendered
    {
        get { lock (_gate) return _totalFramesRendered; }
    }

    public long StolenVoiceCount
    {
        get { lock (_gate) return _stolenVoiceCount; }
    }

    public void Configure(AudioConfiguration config)
    {
        lock (_gate)
        {
            SampleRate = Math.Clamp(config.SampleRate, 8000, 192000);
            BlockSize = Math.Clamp(config.DspBufferSize, 64, 4096);
            MaxRealVoices = Math.Clamp(config.NumRealVoices, 1, 256);
            MaxVirtualVoices = Math.Clamp(Math.Max(config.NumVirtualVoices, MaxRealVoices), 1, 4096);
            SpeakerMode = config.SpeakerMode;
        }
    }

    public void RegisterMixer(AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        lock (_gate)
        {
            if (!_registeredMixers.Contains(mixer))
            {
                _registeredMixers.Add(mixer);
            }
        }
    }

    public void SetListenerState(
        in AudioListenerState state,
        IReadOnlyList<IAudioDspEffect>? listenerEffects = null)
    {
        lock (_gate)
        {
            _listenerState = state;
            _listenerEffects = listenerEffects ?? [];
        }
    }

    public void SetReverbEnvironment(
        AudioReverbSettings settings,
        float combinedWeight,
        IReadOnlyList<AudioReverbZoneTelemetry> zones)
    {
        lock (_gate)
        {
            // Keep return bus strictly wet (100% wet, silent dry) because voices feed their own dry bus.
            _reverbSettings = settings.Clamped() with { DryLevelDb = AudioMath.MinDecibels };
            _reverbWeight = Math.Clamp(AudioMath.Sanitize(combinedWeight), 0f, 1f);
            _reverbZoneTelemetry = zones;
            _reverbReturn.ApplySettings(_reverbSettings);
        }
    }

    public AudioVoice AddVoice(AudioVoice voice)
    {
        lock (_gate)
        {
            PruneStoppedVoicesLocked();
            if (voice.TargetGroup is { } grp && !_registeredMixers.Contains(grp.Mixer))
            {
                _registeredMixers.Add(grp.Mixer);
            }

            if (_voices.Count >= MaxVirtualVoices)
            {
                EvictLowestImportanceVoiceLocked();
            }

            _voices.Add(voice);
            return voice;
        }
    }

    public long AllocateVoiceId() => Interlocked.Increment(ref _nextVoiceId);

    public int CountActiveVoicesForContainer(AudioRandomContainer container)
    {
        lock (_gate)
        {
            int count = 0;
            for (int i = 0; i < _voices.Count; i++)
            {
                if (ReferenceEquals(_voices[i].SourceContainer, container) && _voices[i].IsLive)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public void StopVoicesForSource(Components.AudioSource source, bool includeOneShots)
    {
        lock (_gate)
        {
            for (int i = _voices.Count - 1; i >= 0; i--)
            {
                AudioVoice v = _voices[i];
                if (!ReferenceEquals(v.Owner, source)) continue;
                if (!includeOneShots && v.IsOneShot) continue;
                v.State = AudioVoiceState.Stopped;
                v.Dispose();
                _voices.RemoveAt(i);
            }
        }
    }

    public void StopAllVoices()
    {
        lock (_gate)
        {
            for (int i = 0; i < _voices.Count; i++)
            {
                _voices[i].State = AudioVoiceState.Stopped;
                _voices[i].Dispose();
            }

            _voices.Clear();
        }
    }

    public void WithLockedVoices(Action<List<AudioVoice>> action)
    {
        lock (_gate)
        {
            action(_voices);
            PruneStoppedVoicesLocked();
        }
    }

    /// <summary>
    /// Renders <paramref name="frames"/> interleaved stereo float32 frames into <paramref name="output"/>.
    /// Splits large offline requests into <see cref="AudioMath.DefaultBlockSize"/> sub-blocks for accurate
    /// snapshot ramping and virtualization updates.
    /// </summary>
    public void Render(Span<float> output, int frames)
    {
        if (frames <= 0 || output.Length < frames * 2) return;

        int subBlockSize = Math.Min(Math.Max(64, BlockSize), 512);
        int offset = 0;
        while (offset < frames)
        {
            int chunk = Math.Min(subBlockSize, frames - offset);
            RenderBlock(output.Slice(offset * 2, chunk * 2), chunk);
            offset += chunk;
        }
    }

    /// <summary>Renders one atomic DSP block synchronously under lock.</summary>
    public void RenderBlock(Span<float> output, int frames)
    {
        lock (_gate)
        {
            if (_disposed || frames <= 0)
            {
                output[..Math.Min(output.Length, Math.Max(0, frames * 2))].Clear();
                return;
            }

            int samples = frames * 2;
            output[..samples].Clear();
            EnsureScratchLocked(samples);

            double blockStartDsp = _totalFramesRendered / (double)SampleRate;
            float blockDuration = frames / (float)SampleRate;

            // Gather active mixers (Default + registered + any newly assigned group mixer).
            for (int i = 0; i < _voices.Count; i++)
            {
                AudioMixerGroup? g = _voices[i].TargetGroup;
                if (g is not null && !_registeredMixers.Contains(g.Mixer))
                {
                    _registeredMixers.Add(g.Mixer);
                }
            }

            // Advance snapshot transitions per block for smooth, sample-accurate automation.
            for (int m = 0; m < _registeredMixers.Count; m++)
            {
                _registeredMixers[m].AdvanceSnapshotTransition(blockDuration);
            }

            // Clear group scratch buffers and voice counters.
            _groupVoiceCounts.Clear();
            for (int m = 0; m < _registeredMixers.Count; m++)
            {
                AudioMixer mixer = _registeredMixers[m];
                for (int g = 0; g < mixer.Groups.Count; g++)
                {
                    AudioMixerGroup group = mixer.Groups[g];
                    float[] buf = GetOrCreateGroupBufferLocked(group, samples);
                    Array.Clear(buf, 0, samples);
                    _groupVoiceCounts[group] = (0, 0);
                }
            }

            Array.Clear(_reverbSendBuffer, 0, samples);
            Array.Clear(_masterScratch, 0, samples);

            // Rank live voices for virtualization (Priority ascending, EffectiveAudibility descending, Id ascending).
            bool listenerPaused = _listenerState.Paused;
            List<AudioVoice> budgetCandidates = [];
            for (int i = 0; i < _voices.Count; i++)
            {
                AudioVoice v = _voices[i];
                if (!v.IsActiveForBudget(listenerPaused)) continue;

                AudioMixerGroup group = v.TargetGroup ?? DefaultMixer.MasterGroup;
                float busGain = ComputeApproximateBusGain(group);
                v.EffectiveAudibility = v.Mute ? 0f : v.Spatial.Audibility * v.VolumeScale * busGain;
                budgetCandidates.Add(v);
            }

            budgetCandidates.Sort(CompareVoiceImportance);

            int realCount = 0;
            int virtualCount = 0;
            for (int i = 0; i < budgetCandidates.Count; i++)
            {
                AudioVoice v = budgetCandidates[i];
                AudioMixerGroup group = v.TargetGroup ?? DefaultMixer.MasterGroup;
                bool makeReal = realCount < MaxRealVoices && !v.Mute;
                v.SetVirtual(!makeReal);

                (int act, int virt) = _groupVoiceCounts.GetValueOrDefault(group);
                if (makeReal)
                {
                    realCount++;
                    _groupVoiceCounts[group] = (act + 1, virt);
                    float[] buf = GetOrCreateGroupBufferLocked(group, samples);
                    v.RenderInto(
                        buf.AsSpan(0, samples),
                        _reverbSendBuffer.AsSpan(0, samples),
                        frames,
                        SampleRate,
                        blockStartDsp,
                        group.CumulativePitch,
                        _reverbWeight);
                }
                else
                {
                    virtualCount++;
                    _groupVoiceCounts[group] = (act, virt + 1);
                    v.AdvanceVirtual(frames, SampleRate, blockStartDsp, group.CumulativePitch);
                }
            }

            _lastRealVoiceCount = realCount;
            _lastVirtualVoiceCount = virtualCount;

            // Evaluate each mixer graph in bottom-up topological order.
            for (int m = 0; m < _registeredMixers.Count; m++)
            {
                EvaluateMixerLocked(_registeredMixers[m], frames, samples);
            }

            // Process spatial AudioReverbZone return bus (only runs when wet level or tail is active).
            bool reverbActive = _reverbWeight > 1.0e-4f || HasEnergy(_reverbSendBuffer.AsSpan(0, samples));
            if (reverbActive)
            {
                _reverbReturn.Process(_reverbSendBuffer.AsSpan(0, samples), frames, SampleRate);
                float reverbScale = _reverbWeight > 1.0e-4f ? 1f : 0f;
                for (int i = 0; i < samples; i++)
                {
                    _masterScratch[i] += _reverbSendBuffer[i] * reverbScale;
                }
            }

            // Apply listener insert DSP chain.
            for (int e = 0; e < _listenerEffects.Count; e++)
            {
                IAudioDspEffect effect = _listenerEffects[e];
                if (!effect.Bypass)
                {
                    effect.Process(_masterScratch.AsSpan(0, samples), frames, SampleRate);
                }
            }

            // Mono downmix when AudioSpeakerMode.Mono is requested.
            if (SpeakerMode == AudioSpeakerMode.Mono)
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

            if (EnableMasterLimiter)
            {
                _masterLimiter.Process(_masterScratch.AsSpan(0, samples), frames, SampleRate);
            }

            AudioMath.ComputePeakAndRms(_masterScratch.AsSpan(0, samples), out float peakL, out float peakR, out float rmsL, out float rmsR);
            _lastMasterPeakDb = AudioMath.LinearToDecibels(MathF.Max(peakL, peakR));
            _lastMasterRmsDb = AudioMath.LinearToDecibels(MathF.Max(rmsL, rmsR));

            _masterScratch.AsSpan(0, samples).CopyTo(output);
            WriteOutputRingLocked(_masterScratch.AsSpan(0, samples), frames);

            PruneStoppedVoicesLocked();
            _totalFramesRendered += frames;
        }
    }

    public void GetOutputData(float[] samples, int channel)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0) return;

        int ch = channel == 1 ? 1 : 0;
        lock (_gate)
        {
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
    }

    public AudioDiagnosticsSnapshot CaptureDiagnostics(string deviceName, bool outputRunning)
    {
        lock (_gate)
        {
            List<AudioBusTelemetry> buses = [];
            foreach (AudioMixer mixer in _registeredMixers)
            {
                bool anySolo = mixer.HasAnySolo();
                foreach (AudioMixerGroup g in mixer.Groups)
                {
                    buses.Add(new AudioBusTelemetry(
                        MixerName: mixer.Name,
                        GroupPath: g.Path,
                        VolumeDb: g.VolumeDb,
                        Pitch: g.Pitch,
                        Mute: g.Mute,
                        Solo: g.Solo,
                        EffectivelyMuted: mixer.IsGroupEffectivelyMuted(g, anySolo),
                        BypassEffects: g.BypassEffects,
                        EffectCount: g.Effects.Count,
                        SendCount: g.Sends.Count,
                        DuckSource: g.DuckSourceGroupPath,
                        Meter: g.Meter));
                }
            }

            List<AudioVoiceTelemetry> voiceTelemetry = new(_voices.Count);
            foreach (AudioVoice v in _voices)
            {
                AudioMixerGroup grp = v.TargetGroup ?? DefaultMixer.MasterGroup;
                float timeSec = v.Clip.Frequency > 0 ? (float)(v.SamplePosition / v.Clip.Frequency) : 0f;
                voiceTelemetry.Add(new AudioVoiceTelemetry(
                    VoiceId: v.Id,
                    OwnerName: v.OwnerName,
                    ClipName: v.ClipName,
                    MixerName: grp.Mixer.Name,
                    GroupPath: grp.Path,
                    State: v.State,
                    IsVirtual: v.IsVirtual,
                    IsOneShot: v.IsOneShot,
                    Priority: v.Priority,
                    TimeSeconds: timeSec,
                    LengthSeconds: v.Clip.Length,
                    Distance: v.Spatial.Distance,
                    DistanceAttenuation: v.Spatial.DistanceAttenuation,
                    OcclusionFactor: v.OcclusionFactor,
                    EffectiveAudibility: v.EffectiveAudibility,
                    DopplerPitch: v.Spatial.DopplerPitch));
            }

            return new AudioDiagnosticsSnapshot(
                DspTime: _totalFramesRendered / (double)SampleRate,
                SampleRate: SampleRate,
                BlockSize: BlockSize,
                OutputDeviceName: deviceName,
                OutputRunning: outputRunning,
                ListenerName: _listenerState.Name,
                ListenerPosition: _listenerState.Position,
                ListenerVolume: _listenerState.Volume,
                ListenerPaused: _listenerState.Paused,
                RealVoiceCount: _lastRealVoiceCount,
                VirtualVoiceCount: _lastVirtualVoiceCount,
                MaxRealVoices: MaxRealVoices,
                MaxVirtualVoices: MaxVirtualVoices,
                StolenVoiceCount: _stolenVoiceCount,
                MasterPeakDb: _lastMasterPeakDb,
                MasterRmsDb: _lastMasterRmsDb,
                MasterClipping: _lastMasterClipping,
                MasterLimiterReductionDb: EnableMasterLimiter ? _masterLimiter.GainReductionDb : 0f,
                ActiveReverbWeight: _reverbWeight,
                Buses: buses,
                Voices: voiceTelemetry,
                ReverbZones: _reverbZoneTelemetry);
        }
    }

    private void EvaluateMixerLocked(AudioMixer mixer, int frames, int samples)
    {
        bool anySolo = mixer.HasAnySolo();
        IReadOnlyList<AudioMixerGroup> order = mixer.GetEvaluationOrder();

        for (int i = 0; i < order.Count; i++)
        {
            AudioMixerGroup group = order[i];
            Span<float> buf = GetOrCreateGroupBufferLocked(group, samples).AsSpan(0, samples);
            bool muted = mixer.IsGroupEffectivelyMuted(group, anySolo);

            // Pre-fader sends tap the bus before insert fader attenuation (muted still suppresses solo-excluded sends).
            if (!muted)
            {
                DispatchSendsLocked(mixer, group, buf, samples, preFader: true);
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
                        effect.Process(buf, frames, SampleRate, sidechain);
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
                DispatchSendsLocked(mixer, group, buf, samples, preFader: false);
            }

            // Route post-fader sum into parent group, or into the global output accumulator for Master.
            if (group.Parent is { } parent)
            {
                float[] parentBuf = GetOrCreateGroupBufferLocked(parent, samples);
                for (int s = 0; s < samples; s++)
                {
                    parentBuf[s] += buf[s];
                }
            }
            else
            {
                for (int s = 0; s < samples; s++)
                {
                    _masterScratch[s] += buf[s];
                }
            }
        }
    }

    private void DispatchSendsLocked(AudioMixer mixer, AudioMixerGroup source, ReadOnlySpan<float> buffer, int samples, bool preFader)
    {
        for (int s = 0; s < source.Sends.Count; s++)
        {
            AudioMixerSend send = source.Sends[s];
            if (send.PreFader != preFader) continue;

            float gain = AudioMath.DecibelsToLinear(send.LevelDb);
            if (gain <= 0f) continue;

            AudioMixerGroup? target = mixer.FindGroup(send.TargetGroupPath);
            if (target is null) continue;

            float[] targetBuf = GetOrCreateGroupBufferLocked(target, samples);
            for (int i = 0; i < samples; i++)
            {
                targetBuf[i] += buffer[i] * gain;
            }
        }
    }

    private void EvictLowestImportanceVoiceLocked()
    {
        if (_voices.Count == 0) return;
        int victimIdx = 0;
        AudioVoice victim = _voices[0];
        for (int i = 1; i < _voices.Count; i++)
        {
            if (CompareVoiceImportance(_voices[i], victim) > 0)
            {
                victim = _voices[i];
                victimIdx = i;
            }
        }

        victim.State = AudioVoiceState.Stopped;
        victim.Dispose();
        _voices.RemoveAt(victimIdx);
        _stolenVoiceCount++;
    }

    private void PruneStoppedVoicesLocked()
    {
        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            if (_voices[i].State == AudioVoiceState.Stopped)
            {
                _voices[i].Dispose();
                _voices.RemoveAt(i);
            }
        }
    }

    private static int CompareVoiceImportance(AudioVoice a, AudioVoice b)
    {
        int pri = a.Priority.CompareTo(b.Priority); // Lower number = higher priority (Unity convention).
        if (pri != 0) return pri;
        int aud = b.EffectiveAudibility.CompareTo(a.EffectiveAudibility); // Louder wins ties.
        if (aud != 0) return aud;
        return a.Id.CompareTo(b.Id); // Older wins final tie for stability.
    }

    private static float ComputeApproximateBusGain(AudioMixerGroup group)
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

    private float[] GetOrCreateGroupBufferLocked(AudioMixerGroup group, int requiredSamples)
    {
        if (_groupBuffers.TryGetValue(group, out float[]? existing) && existing.Length >= requiredSamples)
        {
            return existing;
        }

        float[] allocated = new float[requiredSamples];
        _groupBuffers[group] = allocated;
        return allocated;
    }

    private void EnsureScratchLocked(int requiredSamples)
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

    private void WriteOutputRingLocked(ReadOnlySpan<float> interleaved, int frames)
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

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _voices.Count; i++)
            {
                _voices[i].Dispose();
            }

            _voices.Clear();
            _groupBuffers.Clear();
            _groupVoiceCounts.Clear();
        }
    }
}
