namespace Overcore.Audio;

/// <summary>
/// Pure-C# deterministic block-based stereo float32 DSP mixer engine.
/// Owns the lock and the block orchestration, and delegates the pieces: <see cref="AudioVoicePool"/> for the
/// voice budget and virtualization, <see cref="AudioMixerGraphRenderer"/> for hierarchical
/// <see cref="AudioMixer"/> evaluation with pre/post-fader sends, sidechain ducking and bus meters,
/// <see cref="AudioMasterChain"/> for the shared reverb return, listener inserts, master limiting, output
/// capture and meters, and <see cref="AudioDiagnosticsCollector"/> for live telemetry.
/// </summary>
internal sealed class AudioMixerEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly AudioVoicePool _pool = new();
    private readonly AudioMixerGraphRenderer _graph = new();
    private readonly AudioMasterChain _master = new();
    private readonly List<AudioMixer> _registeredMixers = [];

    private long _totalFramesRendered;

    private AudioListenerState _listenerState = AudioListenerState.Default;
    private IReadOnlyList<IAudioDspEffect> _listenerEffects = [];
    private AudioReverbSettings _reverbSettings = AudioReverbSettings.Off;
    private float _reverbWeight;
    private IReadOnlyList<AudioReverbZoneTelemetry> _reverbZoneTelemetry = [];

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
        get { lock (_gate) return _pool.StolenVoiceCount; }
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
            _master.ReverbReturn.ApplySettings(_reverbSettings);
        }
    }

    public AudioVoice AddVoice(AudioVoice voice)
    {
        lock (_gate)
        {
            if (voice.TargetGroup is { } grp && !_registeredMixers.Contains(grp.Mixer))
            {
                _registeredMixers.Add(grp.Mixer);
            }

            return _pool.Add(voice, MaxVirtualVoices);
        }
    }

    public long AllocateVoiceId() => _pool.AllocateId();

    public int CountActiveVoicesForContainer(AudioRandomContainer container)
    {
        lock (_gate)
        {
            return _pool.CountActive(container);
        }
    }

    public void StopVoicesForSource(Components.AudioSource source, bool includeOneShots)
    {
        lock (_gate)
        {
            _pool.StopForSource(source, includeOneShots);
        }
    }

    public void StopAllVoices()
    {
        lock (_gate)
        {
            _pool.StopAll();
        }
    }

    public void WithLockedVoices(Action<List<AudioVoice>> action)
    {
        lock (_gate)
        {
            _pool.WithVoices(action);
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
            _master.EnsureScratch(samples);

            double blockStartDsp = _totalFramesRendered / (double)SampleRate;
            float blockDuration = frames / (float)SampleRate;

            // Gather active mixers (Default + registered + any newly assigned group mixer).
            for (int i = 0; i < _pool.Voices.Count; i++)
            {
                AudioMixerGroup? g = _pool.Voices[i].TargetGroup;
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

            // Clear group scratch buffers, voice counters and the master accumulators.
            _graph.BeginBlock(_registeredMixers, samples);
            _master.BeginBlock(samples);

            // Rank live voices for virtualization (Priority ascending, EffectiveAudibility descending, Id ascending).
            bool listenerPaused = _listenerState.Paused;
            List<AudioVoice> budgetCandidates = [];
            for (int i = 0; i < _pool.Voices.Count; i++)
            {
                AudioVoice v = _pool.Voices[i];
                if (!v.IsActiveForBudget(listenerPaused)) continue;

                AudioMixerGroup group = v.TargetGroup ?? DefaultMixer.MasterGroup;
                float busGain = AudioMixerGraphRenderer.ComputeApproximateBusGain(group);
                v.EffectiveAudibility = v.Mute ? 0f : v.Spatial.Audibility * v.VolumeScale * busGain;
                budgetCandidates.Add(v);
            }

            budgetCandidates.Sort(AudioVoicePool.CompareImportance);

            int realCount = 0;
            int virtualCount = 0;
            for (int i = 0; i < budgetCandidates.Count; i++)
            {
                AudioVoice v = budgetCandidates[i];
                AudioMixerGroup group = v.TargetGroup ?? DefaultMixer.MasterGroup;
                bool makeReal = realCount < MaxRealVoices && !v.Mute;
                v.SetVirtual(!makeReal);

                (int act, int virt) = _graph.GetVoiceCounts(group);
                if (makeReal)
                {
                    realCount++;
                    _graph.SetVoiceCounts(group, act + 1, virt);
                    float[] buf = _graph.GroupBuffer(group, samples);
                    v.RenderInto(
                        buf.AsSpan(0, samples),
                        _master.ReverbSend(samples),
                        frames,
                        SampleRate,
                        blockStartDsp,
                        group.CumulativePitch,
                        _reverbWeight);
                }
                else
                {
                    virtualCount++;
                    _graph.SetVoiceCounts(group, act, virt + 1);
                    v.AdvanceVirtual(frames, SampleRate, blockStartDsp, group.CumulativePitch);
                }
            }

            _lastRealVoiceCount = realCount;
            _lastVirtualVoiceCount = virtualCount;

            // Evaluate each mixer graph in bottom-up topological order.
            for (int m = 0; m < _registeredMixers.Count; m++)
            {
                _graph.Evaluate(_registeredMixers[m], frames, samples, SampleRate, _master.Master(samples));
            }

            // Reverb return, listener inserts, downmix, limiting, meters and output capture.
            _master.Finish(
                output,
                frames,
                samples,
                SampleRate,
                _listenerEffects,
                SpeakerMode,
                EnableMasterLimiter,
                _reverbWeight);

            _pool.Prune();
            _totalFramesRendered += frames;
        }
    }

    public void GetOutputData(float[] samples, int channel)
    {
        lock (_gate)
        {
            _master.GetOutputData(samples, channel);
        }
    }

    public AudioDiagnosticsSnapshot CaptureDiagnostics(string deviceName, bool outputRunning)
    {
        lock (_gate)
        {
            AudioEngineState state = new(
                SampleRate: SampleRate,
                BlockSize: BlockSize,
                MaxRealVoices: MaxRealVoices,
                MaxVirtualVoices: MaxVirtualVoices,
                DspTime: _totalFramesRendered / (double)SampleRate,
                RealVoiceCount: _lastRealVoiceCount,
                VirtualVoiceCount: _lastVirtualVoiceCount,
                StolenVoiceCount: _pool.StolenVoiceCount,
                ReverbWeight: _reverbWeight,
                LimiterEnabled: EnableMasterLimiter,
                Listener: _listenerState,
                ReverbZones: _reverbZoneTelemetry);

            return AudioDiagnosticsCollector.Capture(
                state,
                deviceName,
                outputRunning,
                _registeredMixers,
                _pool.Voices,
                DefaultMixer,
                _master);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pool.Clear();
            _graph.Clear();
        }
    }
}
