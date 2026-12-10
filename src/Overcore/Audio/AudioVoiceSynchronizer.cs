using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Audio;

/// <summary>
/// Refreshes every live voice from its source and computes the spatialisation a voice is heard with.
/// </summary>
internal sealed class AudioVoiceSynchronizer
{
    private readonly AudioMixerEngine _engine;

    public AudioVoiceSynchronizer(AudioMixerEngine engine) => _engine = engine;

    public void Sync(GameObject? listenerObject, AudioListenerState listenerState, float speedOfSound)
    {
        _ = listenerObject;
        _engine.WithLockedVoices(voices =>
        {
            for (int i = 0; i < voices.Count; i++)
            {
                AudioVoice v = voices[i];
                if (!v.IsLive) continue;

                if (v.Owner is { } src)
                {
                    if (src.IsDestroyed || (!v.IsOneShot && (!src.Enabled || src.GameObject is { ActiveInHierarchy: false })))
                    {
                        v.State = AudioVoiceState.Stopped;
                        continue;
                    }

                    v.OwnerName = src.GameObject?.Name ?? v.OwnerName;
                    v.Pitch = src.Pitch;
                    v.Mute = src.Mute;
                    v.Priority = src.Priority;
                    v.IgnoreListenerPause = src.IgnoreListenerPause;
                    v.BypassEffects = src.BypassEffects;
                    if (!v.IsOneShot) v.Loop = src.Loop;
                    v.TargetGroup = src.OutputAudioMixerGroup ?? _engine.DefaultMixer.MasterGroup;
                    v.OcclusionFactor = src.SmoothedOcclusion;
                    v.OcclusionLowPassHz = src.OcclusionLowPassHz;

                    AudioSpatialResult spatial = ComputeSourceSpatial(src, listenerState, speedOfSound);
                    v.Spatial = spatial;
                    if (!v.IsOneShot)
                    {
                        src.LastDistanceAttenuation = spatial.DistanceAttenuation;
                    }
                }
                else if (v.IsWorldPointVoice)
                {
                    v.Spatial = ComputePointSpatial(v.FixedWorldPosition, v.FixedWorldVolume, listenerState, speedOfSound);
                }
            }
        });
    }
    public AudioVoice CreateVoiceForSource(
        AudioSource source,
        AudioClip clip,
        bool isOneShot,
        float volumeScale,
        float pitchScale,
        AudioRandomContainer? container,
        AudioListenerState listenerState,
        float speedOfSound)
    {
        AudioMixerGroup group = source.OutputAudioMixerGroup ?? _engine.DefaultMixer.MasterGroup;
        AudioSpatialResult spatial = ComputeSourceSpatial(source, listenerState, speedOfSound);
        if (!isOneShot)
        {
            source.LastDistanceAttenuation = spatial.DistanceAttenuation;
        }

        return new AudioVoice(_engine.AllocateVoiceId(), clip, source, isOneShot, container)
        {
            OwnerName = source.GameObject?.Name ?? "AudioSource",
            Pitch = source.Pitch,
            PitchScale = pitchScale,
            VolumeScale = volumeScale,
            Loop = !isOneShot && source.Loop,
            Mute = source.Mute,
            Priority = source.Priority,
            IgnoreListenerPause = source.IgnoreListenerPause,
            BypassEffects = source.BypassEffects,
            TargetGroup = group,
            Spatial = spatial,
            OcclusionFactor = source.SmoothedOcclusion,
            OcclusionLowPassHz = source.OcclusionLowPassHz
        };
    }
    public AudioSpatialResult ComputeSourceSpatial(AudioSource source, AudioListenerState listenerState, float speedOfSound)
    {
        Vector3 pos = source.GameObject?.Transform.WorldPosition ?? Vector3.Zero;
        AudioSourceSpatialInput input = new(
            Position: pos,
            Velocity: source.CurrentWorldVelocity,
            Volume: source.Volume,
            SpatialBlend: source.SpatialBlend,
            PanStereo: source.PanStereo,
            SpreadDegrees: source.Spread,
            DopplerLevel: source.DopplerLevel,
            MinDistance: source.MinDistance,
            MaxDistance: source.MaxDistance,
            RolloffMode: source.RolloffMode,
            ReverbZoneMix: source.ReverbZoneMix,
            BypassReverbZones: source.BypassReverbZones,
            IgnoreListenerVolume: source.IgnoreListenerVolume,
            OcclusionFactor: source.SmoothedOcclusion,
            OcclusionVolumeFactor: source.OcclusionVolumeFactor,
            SpeedOfSound: speedOfSound,
            CustomRolloffCurve: source.GetCustomCurveDirect(AudioSourceCurveType.CustomRolloff),
            SpatialBlendCurve: source.GetCustomCurveDirect(AudioSourceCurveType.SpatialBlend),
            SpreadCurve: source.GetCustomCurveDirect(AudioSourceCurveType.Spread),
            ReverbZoneMixCurve: source.GetCustomCurveDirect(AudioSourceCurveType.ReverbZoneMix));
        return AudioSpatializer.Compute(listenerState, input);
    }
    public AudioSpatialResult ComputePointSpatial(Vector3 position, float volume, AudioListenerState listenerState, float speedOfSound)
    {
        AudioSourceSpatialInput input = new(
            Position: position,
            Velocity: Vector3.Zero,
            Volume: volume,
            SpatialBlend: 1f,
            PanStereo: 0f,
            SpreadDegrees: 0f,
            DopplerLevel: 1f,
            MinDistance: 1f,
            MaxDistance: 500f,
            RolloffMode: AudioRolloffMode.Logarithmic,
            ReverbZoneMix: 1f,
            BypassReverbZones: false,
            IgnoreListenerVolume: false,
            OcclusionFactor: 0f,
            OcclusionVolumeFactor: 1f,
            SpeedOfSound: speedOfSound);
        return AudioSpatializer.Compute(listenerState, input);
    }
}
