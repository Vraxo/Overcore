using System.Globalization;
using System.Numerics;
using System.Text;

namespace Overcore.Audio;

/// <summary>Telemetry for one active or virtual voice captured from <see cref="AudioMixerEngine"/>.</summary>
public readonly record struct AudioVoiceTelemetry(
    long VoiceId,
    string OwnerName,
    string ClipName,
    string MixerName,
    string GroupPath,
    AudioVoiceState State,
    bool IsVirtual,
    bool IsOneShot,
    int Priority,
    float TimeSeconds,
    float LengthSeconds,
    float Distance,
    float DistanceAttenuation,
    float OcclusionFactor,
    float EffectiveAudibility,
    float DopplerPitch);

/// <summary>Telemetry for one <see cref="AudioMixerGroup"/> captured on the latest DSP block.</summary>
public readonly record struct AudioBusTelemetry(
    string MixerName,
    string GroupPath,
    float VolumeDb,
    float Pitch,
    bool Mute,
    bool Solo,
    bool EffectivelyMuted,
    bool BypassEffects,
    int EffectCount,
    int SendCount,
    string DuckSource,
    AudioMixerMeter Meter);

/// <summary>Telemetry for one active <see cref="Components.AudioReverbZone"/> influencing the listener.</summary>
public readonly record struct AudioReverbZoneTelemetry(
    string ObjectName,
    AudioReverbPreset Preset,
    float Distance,
    float Weight);

/// <summary>Detached, thread-safe snapshot of the entire audio engine for editors, overlays, and automated assertions.</summary>
public sealed record AudioDiagnosticsSnapshot(
    double DspTime,
    int SampleRate,
    int BlockSize,
    string OutputDeviceName,
    bool OutputRunning,
    string ListenerName,
    Vector3 ListenerPosition,
    float ListenerVolume,
    bool ListenerPaused,
    int RealVoiceCount,
    int VirtualVoiceCount,
    int MaxRealVoices,
    int MaxVirtualVoices,
    long StolenVoiceCount,
    float MasterPeakDb,
    float MasterRmsDb,
    bool MasterClipping,
    float MasterLimiterReductionDb,
    float ActiveReverbWeight,
    IReadOnlyList<AudioBusTelemetry> Buses,
    IReadOnlyList<AudioVoiceTelemetry> Voices,
    IReadOnlyList<AudioReverbZoneTelemetry> ReverbZones)
{
    public int TotalVoiceCount => RealVoiceCount + VirtualVoiceCount;

    /// <summary>Formats a concise multi-line report for consoles, webview hosts, and debug windows.</summary>
    public string FormatReport()
    {
        StringBuilder sb = new();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "Audio Engine | DSP: {0:0.000}s | {1} Hz / {2}f | Output: {3} ({4})",
            DspTime, SampleRate, BlockSize, OutputDeviceName, OutputRunning ? "running" : "offline"));
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "Listener: {0} @ ({1:0.##}, {2:0.##}, {3:0.##}) | Vol: {4:0.##} | Paused: {5}",
            ListenerName, ListenerPosition.X, ListenerPosition.Y, ListenerPosition.Z, ListenerVolume, ListenerPaused));
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "Voices: {0} real / {1} max | {2} virtual / {3} max | Stolen: {4} | Master: {5:0.0} dBFS peak / {6:0.0} dBFS RMS{7}",
            RealVoiceCount, MaxRealVoices, VirtualVoiceCount, MaxVirtualVoices, StolenVoiceCount,
            MasterPeakDb, MasterRmsDb, MasterClipping ? " [CLIP]" : string.Empty));

        if (ReverbZones.Count > 0)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Reverb Zones (combined wet={0:0.##}):", ActiveReverbWeight));
            foreach (AudioReverbZoneTelemetry rz in ReverbZones)
            {
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  - {0} ({1}): dist={2:0.##}m weight={3:0.##}",
                    rz.ObjectName, rz.Preset, rz.Distance, rz.Weight));
            }
        }

        if (Buses.Count > 0)
        {
            sb.AppendLine("Buses:");
            foreach (AudioBusTelemetry bus in Buses)
            {
                string flags = (bus.Mute ? "M" : "-") + (bus.Solo ? "S" : "-") + (bus.BypassEffects ? "B" : "-");
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  - {0}/{1} [{2}] {3:+0.0;-0.0;0.0} dB | peak={4:0.0} dB rms={5:0.0} dB | voices={6}r/{7}v",
                    bus.MixerName, bus.GroupPath, flags, bus.VolumeDb, bus.Meter.PeakDb, bus.Meter.RmsDb,
                    bus.Meter.ActiveVoices, bus.Meter.VirtualVoices));
            }
        }

        if (Voices.Count > 0)
        {
            sb.AppendLine("Voices:");
            foreach (AudioVoiceTelemetry v in Voices)
            {
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  - #{0} [{1}{2}] {3} :: {4} ({5}) pri={6} t={7:0.##}/{8:0.##}s dist={9:0.##}m occ={10:0.##} aud={11:0.###}",
                    v.VoiceId,
                    v.IsVirtual ? "VIRT" : "REAL",
                    v.IsOneShot ? "/1S" : string.Empty,
                    v.OwnerName,
                    v.ClipName,
                    v.GroupPath,
                    v.Priority,
                    v.TimeSeconds,
                    v.LengthSeconds,
                    v.Distance,
                    v.OcclusionFactor,
                    v.EffectiveAudibility));
            }
        }

        return sb.ToString();
    }
}
