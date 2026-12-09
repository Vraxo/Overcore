using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

internal sealed class AudioMixerRouting
{
    internal readonly AudioMixer _mixer;

    internal AudioMixerRouting(AudioMixer mixer)
    {
        _mixer = mixer;
    }

    /// <summary>Adds an auxiliary send from <paramref name="source"/> to <paramref name="target"/>, rejecting cycles.</summary>
    public AudioMixerSend AddSend(AudioMixerGroup source, AudioMixerGroup target, float levelDb = 0f, bool preFader = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(source.Mixer, _mixer) || !ReferenceEquals(target.Mixer, _mixer))
        {
            throw new InvalidOperationException("Both groups must belong to _mixer AudioMixer.");
        }

        if (ReferenceEquals(source, target))
        {
            throw new InvalidOperationException("An AudioMixerGroup cannot send directly to itself.");
        }

        AudioMixerSend send = new(target.Path, levelDb, preFader);
        source.SendsMutable.Add(send);
        if (_mixer.GroupGraph.HasCycle())
        {
            source.SendsMutable.Remove(send);
            throw new InvalidOperationException(
                $"Adding send from '{source.Path}' to '{target.Path}' would create a feedback cycle.");
        }

        _mixer._topologyDirty = true;
        return send;
    }

    /// <summary>Removes an auxiliary send from <paramref name="source"/>.</summary>
    public bool RemoveSend(AudioMixerGroup source, AudioMixerSend send)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool removed = source.SendsMutable.Remove(send);
        if (removed) _mixer._topologyDirty = true;
        return removed;
    }

    /// <summary>Configures <paramref name="keySource"/> to feed the sidechain compressor input of <paramref name="duckedGroup"/>.</summary>
    public void SetDuckSource(AudioMixerGroup duckedGroup, AudioMixerGroup? keySource)
    {
        ArgumentNullException.ThrowIfNull(duckedGroup);
        if (keySource is null)
        {
            duckedGroup.DuckSourceGroupPath = string.Empty;
            _mixer._topologyDirty = true;
            return;
        }

        if (!ReferenceEquals(duckedGroup.Mixer, _mixer) || !ReferenceEquals(keySource.Mixer, _mixer))
        {
            throw new InvalidOperationException("Both groups must belong to _mixer AudioMixer.");
        }

        if (ReferenceEquals(duckedGroup, keySource))
        {
            throw new InvalidOperationException("A group cannot sidechain-duck itself.");
        }

        string previous = duckedGroup.DuckSourceGroupPath;
        duckedGroup.DuckSourceGroupPath = keySource.Path;
        if (_mixer.GroupGraph.HasCycle())
        {
            duckedGroup.DuckSourceGroupPath = previous;
            throw new InvalidOperationException(
                $"Ducking '{duckedGroup.Path}' from '{keySource.Path}' would create a routing cycle.");
        }

        _mixer._topologyDirty = true;
    }
}
