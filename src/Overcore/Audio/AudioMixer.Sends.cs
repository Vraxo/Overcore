using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

public sealed partial class AudioMixer : ScriptableObject
{
    /// <summary>Adds an auxiliary send from <paramref name="source"/> to <paramref name="target"/>, rejecting cycles.</summary>
    public AudioMixerSend AddSend(AudioMixerGroup source, AudioMixerGroup target, float levelDb = 0f, bool preFader = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(source.Mixer, this) || !ReferenceEquals(target.Mixer, this))
        {
            throw new InvalidOperationException("Both groups must belong to this AudioMixer.");
        }

        if (ReferenceEquals(source, target))
        {
            throw new InvalidOperationException("An AudioMixerGroup cannot send directly to itself.");
        }

        AudioMixerSend send = new(target.Path, levelDb, preFader);
        source.SendsMutable.Add(send);
        if (HasCycle())
        {
            source.SendsMutable.Remove(send);
            throw new InvalidOperationException(
                $"Adding send from '{source.Path}' to '{target.Path}' would create a feedback cycle.");
        }

        _topologyDirty = true;
        return send;
    }

    /// <summary>Removes an auxiliary send from <paramref name="source"/>.</summary>
    public bool RemoveSend(AudioMixerGroup source, AudioMixerSend send)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool removed = source.SendsMutable.Remove(send);
        if (removed) _topologyDirty = true;
        return removed;
    }

    /// <summary>Configures <paramref name="keySource"/> to feed the sidechain compressor input of <paramref name="duckedGroup"/>.</summary>
    public void SetDuckSource(AudioMixerGroup duckedGroup, AudioMixerGroup? keySource)
    {
        ArgumentNullException.ThrowIfNull(duckedGroup);
        if (keySource is null)
        {
            duckedGroup.DuckSourceGroupPath = string.Empty;
            _topologyDirty = true;
            return;
        }

        if (!ReferenceEquals(duckedGroup.Mixer, this) || !ReferenceEquals(keySource.Mixer, this))
        {
            throw new InvalidOperationException("Both groups must belong to this AudioMixer.");
        }

        if (ReferenceEquals(duckedGroup, keySource))
        {
            throw new InvalidOperationException("A group cannot sidechain-duck itself.");
        }

        string previous = duckedGroup.DuckSourceGroupPath;
        duckedGroup.DuckSourceGroupPath = keySource.Path;
        if (HasCycle())
        {
            duckedGroup.DuckSourceGroupPath = previous;
            throw new InvalidOperationException(
                $"Ducking '{duckedGroup.Path}' from '{keySource.Path}' would create a routing cycle.");
        }

        _topologyDirty = true;
    }
}
