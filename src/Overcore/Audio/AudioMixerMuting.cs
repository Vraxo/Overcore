using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

internal sealed class AudioMixerMuting
{
    internal readonly AudioMixer _mixer;

    internal AudioMixerMuting(AudioMixer mixer)
    {
        _mixer = mixer;
    }

    /// <summary>Returns true when at least one non-Master (or Master) group has <see cref="AudioMixerGroup.Solo"/> enabled.</summary>
    public bool HasAnySolo()
    {
        for (int i = 0; i < _mixer._groups.Count; i++)
        {
            if (_mixer._groups[i].Solo) return true;
        }

        return false;
    }

    /// <summary>
    /// Evaluates whether <paramref name="group"/> should be silent considering both <c>Mute</c> and DAW-style
    /// solo-in-place (a group stays audible when soloed if it is soloed, descends from a soloed group, or is an
    /// ancestor carrying a soloed child toward Master).
    /// </summary>
    public bool IsGroupEffectivelyMuted(AudioMixerGroup group, bool anySolo)
    {
        if (group.Mute)
        {
            return true;
        }

        if (!anySolo)
        {
            return false;
        }

        for (AudioMixerGroup? cursor = group; cursor is not null; cursor = cursor.Parent)
        {
            if (cursor.Solo) return false;
        }

        for (int i = 0; i < _mixer._groups.Count; i++)
        {
            if (_mixer._groups[i].Solo && _mixer._groups[i].IsSelfOrDescendantOf(group))
            {
                return false;
            }
        }

        return true;
    }
}
