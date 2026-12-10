using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

internal sealed class AudioMixerParameterController
{
    internal readonly AudioMixer _mixer;

    internal AudioMixerParameterController(AudioMixer mixer)
    {
        _mixer = mixer;
    }

    /// <summary>Exposes a parameter so scripts can drive it via <see cref="SetFloat"/> / <see cref="GetFloat"/> / <see cref="ClearFloat"/>.</summary>
    public AudioMixerExposedParameter ExposeParameter(
        string name,
        AudioMixerGroup group,
        AudioMixerParameterKind kind,
        int targetIndex = 0,
        string parameterName = "")
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!ReferenceEquals(group.Mixer, _mixer))
        {
            throw new InvalidOperationException("Group belongs to a different AudioMixer.");
        }

        AudioMixerExposedParameter param = new(name, group.Path, kind, targetIndex, parameterName);
        _mixer._exposed[param.Name] = param;
        return param;
    }

    /// <summary>Removes an exposed parameter registration.</summary>
    public bool UnexposeParameter(string name) => _mixer._exposed.Remove(name);

    /// <summary>Overrides an exposed parameter value (takes precedence over snapshot blends until <see cref="ClearFloat"/>).</summary>
    public bool SetFloat(string name, float value)
    {
        if (!_mixer._exposed.TryGetValue(name, out AudioMixerExposedParameter? param))
        {
            return false;
        }

        AudioMixerGroup? group = _mixer.GroupGraph.FindGroup(param.GroupPath);
        if (group is null) return false;

        if (!param.IsOverridden)
        {
            _mixer.State.EnsureGroupBaseline(group);
        }

        float clean = AudioMath.Sanitize(value);
        if (!AudioMixerState.WriteParameterToGroup(group, param, clean))
        {
            return false;
        }

        param.IsOverridden = true;
        param.OverrideValue = AudioMixerState.ReadParameterFromGroup(group, param, out float actual) ? actual : clean;
        return true;
    }

    /// <summary>Reads the current value of an exposed parameter.</summary>
    public bool GetFloat(string name, out float value)
    {
        value = 0f;
        if (!_mixer._exposed.TryGetValue(name, out AudioMixerExposedParameter? param))
        {
            return false;
        }

        AudioMixerGroup? group = _mixer.GroupGraph.FindGroup(param.GroupPath);
        return group is not null && AudioMixerState.ReadParameterFromGroup(group, param, out value);
    }

    /// <summary>Clears a <see cref="SetFloat"/> override and restores the underlying snapshot/baseline value.</summary>
    public bool ClearFloat(string name)
    {
        if (!_mixer._exposed.TryGetValue(name, out AudioMixerExposedParameter? param))
        {
            return false;
        }

        if (!param.IsOverridden)
        {
            return true;
        }

        param.IsOverridden = false;
        AudioMixerGroup? group = _mixer.GroupGraph.FindGroup(param.GroupPath);
        if (group is not null && _mixer._baselineStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? baseline))
        {
            float restored = AudioMixerState.ReadParameterFromState(baseline, param, group);
            AudioMixerState.WriteParameterToGroup(group, param, restored);
        }

        return true;
    }
}
