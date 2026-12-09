using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

public sealed partial class AudioMixer : ScriptableObject
{
    private Dictionary<string, AudioMixerGroupSnapshotState> CaptureCurrentBaseline()
    {
        Dictionary<string, AudioMixerGroupSnapshotState> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (AudioMixerGroup group in _groups)
        {
            AudioMixerGroupSnapshotState state = new()
            {
                VolumeDb = group.VolumeDb,
                Pitch = group.Pitch,
                SendLevelsDb = [.. group.Sends.Select(s => s.LevelDb)],
                EffectParameters = [.. group.Effects.Select(e => new Dictionary<string, float>(e.GetParameters(), StringComparer.OrdinalIgnoreCase))]
            };

            // Preserve un-overridden baseline values when an exposed override is currently masking a field.
            if (_baselineStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? existing))
            {
                foreach (AudioMixerExposedParameter p in _exposed.Values)
                {
                    if (!p.IsOverridden || !p.GroupPath.Equals(group.Path, StringComparison.OrdinalIgnoreCase)) continue;
                    WriteParameterToState(state, p, ReadParameterFromState(existing, p, group));
                }
            }

            result[group.Path] = state;
        }

        return result;
    }

    private void EnsureGroupBaseline(AudioMixerGroup group)
    {
        if (_baselineStates.ContainsKey(group.Path)) return;
        _baselineStates[group.Path] = new AudioMixerGroupSnapshotState
        {
            VolumeDb = group.VolumeDb,
            Pitch = group.Pitch,
            SendLevelsDb = [.. group.Sends.Select(s => s.LevelDb)],
            EffectParameters = [.. group.Effects.Select(e => new Dictionary<string, float>(e.GetParameters(), StringComparer.OrdinalIgnoreCase))]
        };
    }

    private void ApplyBaseline(Dictionary<string, AudioMixerGroupSnapshotState> states)
    {
        foreach (AudioMixerGroup group in _groups)
        {
            if (!states.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? state)) continue;
            _baselineStates[group.Path] = state.Clone();

            group.VolumeDb = state.VolumeDb;
            group.Pitch = state.Pitch;

            for (int s = 0; s < group.Sends.Count && s < state.SendLevelsDb.Count; s++)
            {
                group.Sends[s].LevelDb = state.SendLevelsDb[s];
            }

            for (int e = 0; e < group.Effects.Count && e < state.EffectParameters.Count; e++)
            {
                foreach ((string pName, float pVal) in state.EffectParameters[e])
                {
                    group.Effects[e].TrySetParameter(pName, pVal);
                }
            }
        }

        // Re-apply active exposed parameter overrides so script control always wins over snapshot transitions.
        foreach (AudioMixerExposedParameter param in _exposed.Values)
        {
            if (!param.IsOverridden) continue;
            AudioMixerGroup? group = FindGroup(param.GroupPath);
            if (group is not null)
            {
                WriteParameterToGroup(group, param, param.OverrideValue);
            }
        }
    }

    private static bool WriteParameterToGroup(AudioMixerGroup group, AudioMixerExposedParameter param, float value)
    {
        switch (param.Kind)
        {
            case AudioMixerParameterKind.GroupVolumeDb:
                group.VolumeDb = value;
                return true;
            case AudioMixerParameterKind.GroupPitch:
                group.Pitch = value;
                return true;
            case AudioMixerParameterKind.SendLevelDb:
                if (param.TargetIndex >= group.Sends.Count) return false;
                group.Sends[param.TargetIndex].LevelDb = value;
                return true;
            case AudioMixerParameterKind.EffectParameter:
                if (param.TargetIndex >= group.Effects.Count) return false;
                return group.Effects[param.TargetIndex].TrySetParameter(param.ParameterName, value);
            default:
                return false;
        }
    }

    private static bool ReadParameterFromGroup(AudioMixerGroup group, AudioMixerExposedParameter param, out float value)
    {
        value = 0f;
        switch (param.Kind)
        {
            case AudioMixerParameterKind.GroupVolumeDb:
                value = group.VolumeDb;
                return true;
            case AudioMixerParameterKind.GroupPitch:
                value = group.Pitch;
                return true;
            case AudioMixerParameterKind.SendLevelDb:
                if (param.TargetIndex >= group.Sends.Count) return false;
                value = group.Sends[param.TargetIndex].LevelDb;
                return true;
            case AudioMixerParameterKind.EffectParameter:
                if (param.TargetIndex >= group.Effects.Count) return false;
                return group.Effects[param.TargetIndex].TryGetParameter(param.ParameterName, out value);
            default:
                return false;
        }
    }

    private static float ReadParameterFromState(AudioMixerGroupSnapshotState state, AudioMixerExposedParameter param, AudioMixerGroup fallbackGroup)
    {
        return param.Kind switch
        {
            AudioMixerParameterKind.GroupVolumeDb => state.VolumeDb,
            AudioMixerParameterKind.GroupPitch => state.Pitch,
            AudioMixerParameterKind.SendLevelDb => param.TargetIndex < state.SendLevelsDb.Count
                ? state.SendLevelsDb[param.TargetIndex]
                : (param.TargetIndex < fallbackGroup.Sends.Count ? fallbackGroup.Sends[param.TargetIndex].LevelDb : 0f),
            AudioMixerParameterKind.EffectParameter => param.TargetIndex < state.EffectParameters.Count &&
                state.EffectParameters[param.TargetIndex].TryGetValue(param.ParameterName, out float v)
                ? v
                : (param.TargetIndex < fallbackGroup.Effects.Count &&
                   fallbackGroup.Effects[param.TargetIndex].TryGetParameter(param.ParameterName, out float fv) ? fv : 0f),
            _ => 0f
        };
    }

    private static void WriteParameterToState(AudioMixerGroupSnapshotState state, AudioMixerExposedParameter param, float value)
    {
        switch (param.Kind)
        {
            case AudioMixerParameterKind.GroupVolumeDb:
                state.VolumeDb = value;
                break;
            case AudioMixerParameterKind.GroupPitch:
                state.Pitch = value;
                break;
            case AudioMixerParameterKind.SendLevelDb:
                if (param.TargetIndex < state.SendLevelsDb.Count) state.SendLevelsDb[param.TargetIndex] = value;
                break;
            case AudioMixerParameterKind.EffectParameter:
                if (param.TargetIndex < state.EffectParameters.Count)
                {
                    state.EffectParameters[param.TargetIndex][param.ParameterName] = value;
                }
                break;
        }
    }
}
