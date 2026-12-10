namespace Overcore.Audio;

/// <summary>The engine figures a diagnostics snapshot reports, gathered in one place by the engine.</summary>
internal readonly record struct AudioEngineState(
    int SampleRate,
    int BlockSize,
    int MaxRealVoices,
    int MaxVirtualVoices,
    double DspTime,
    int RealVoiceCount,
    int VirtualVoiceCount,
    long StolenVoiceCount,
    float ReverbWeight,
    bool LimiterEnabled,
    AudioListenerState Listener,
    IReadOnlyList<AudioReverbZoneTelemetry> ReverbZones);

/// <summary>Projects the engine's live state into a detached <see cref="AudioDiagnosticsSnapshot"/>.</summary>
internal static class AudioDiagnosticsCollector
{
    public static AudioDiagnosticsSnapshot Capture(
        AudioEngineState state,
        string deviceName,
        bool outputRunning,
        IReadOnlyList<AudioMixer> mixers,
        List<AudioVoice> voices,
        AudioMixer defaultMixer,
        AudioMasterChain master)
    {
        List<AudioBusTelemetry> buses = [];
        foreach (AudioMixer mixer in mixers)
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

        List<AudioVoiceTelemetry> voiceTelemetry = new(voices.Count);
        foreach (AudioVoice v in voices)
        {
            AudioMixerGroup grp = v.TargetGroup ?? defaultMixer.MasterGroup;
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
            DspTime: state.DspTime,
            SampleRate: state.SampleRate,
            BlockSize: state.BlockSize,
            OutputDeviceName: deviceName,
            OutputRunning: outputRunning,
            ListenerName: state.Listener.Name,
            ListenerPosition: state.Listener.Position,
            ListenerVolume: state.Listener.Volume,
            ListenerPaused: state.Listener.Paused,
            RealVoiceCount: state.RealVoiceCount,
            VirtualVoiceCount: state.VirtualVoiceCount,
            MaxRealVoices: state.MaxRealVoices,
            MaxVirtualVoices: state.MaxVirtualVoices,
            StolenVoiceCount: state.StolenVoiceCount,
            MasterPeakDb: master.LastMasterPeakDb,
            MasterRmsDb: master.LastMasterRmsDb,
            MasterClipping: master.LastMasterClipping,
            MasterLimiterReductionDb: state.LimiterEnabled ? master.LimiterReductionDb : 0f,
            ActiveReverbWeight: state.ReverbWeight,
            Buses: buses,
            Voices: voiceTelemetry,
            ReverbZones: state.ReverbZones);
    }
}
