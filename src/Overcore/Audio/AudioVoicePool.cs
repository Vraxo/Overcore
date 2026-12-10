namespace Overcore.Audio;

/// <summary>
/// The voices the engine owns: their ids, the budget they are held to, and the order they are ranked,
/// virtualized and stolen in. Holds no lock of its own; the engine calls it under its gate.
/// </summary>
internal sealed class AudioVoicePool
{
    private readonly List<AudioVoice> _voices = [];
    private long _nextVoiceId = 1;
    private long _stolenVoiceCount;

    /// <summary>The live list, for the mix block that renders them.</summary>
    public List<AudioVoice> Voices => _voices;

    public long StolenVoiceCount => _stolenVoiceCount;

    public long AllocateId() => Interlocked.Increment(ref _nextVoiceId);

    public AudioVoice Add(AudioVoice voice, int maxVirtualVoices)
    {
        Prune();

        if (_voices.Count >= maxVirtualVoices)
        {
            EvictLowestImportance();
        }

        _voices.Add(voice);
        return voice;
    }

    public int CountActive(AudioRandomContainer container)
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

    public void StopForSource(Components.AudioSource source, bool includeOneShots)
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

    public void StopAll()
    {
        for (int i = 0; i < _voices.Count; i++)
        {
            _voices[i].State = AudioVoiceState.Stopped;
            _voices[i].Dispose();
        }

        _voices.Clear();
    }

    public void WithVoices(Action<List<AudioVoice>> action)
    {
        action(_voices);
        Prune();
    }

    public void Prune()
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

    public void EvictLowestImportance()
    {
        if (_voices.Count == 0) return;
        int victimIdx = 0;
        AudioVoice victim = _voices[0];
        for (int i = 1; i < _voices.Count; i++)
        {
            if (CompareImportance(_voices[i], victim) > 0)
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

    public static int CompareImportance(AudioVoice a, AudioVoice b)
    {
        int pri = a.Priority.CompareTo(b.Priority); // Lower number = higher priority (Unity convention).
        if (pri != 0) return pri;
        int aud = b.EffectiveAudibility.CompareTo(a.EffectiveAudibility); // Louder wins ties.
        if (aud != 0) return aud;
        return a.Id.CompareTo(b.Id); // Older wins final tie for stability.
    }

    public void Clear()
    {
        for (int i = 0; i < _voices.Count; i++)
        {
            _voices[i].Dispose();
        }

        _voices.Clear();
    }
}
