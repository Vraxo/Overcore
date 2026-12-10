using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

internal sealed class AudioMixerSnapshotController
{
    internal readonly AudioMixer _mixer;

    internal AudioMixerSnapshotController(AudioMixer mixer)
    {
        _mixer = mixer;
    }

    /// <summary>Creates (or replaces if unique name required) a named snapshot.</summary>
    public AudioMixerSnapshot CreateSnapshot(string name, bool captureCurrent = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string clean = name.Trim();
        if (_mixer._snapshots.Any(s => s.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Snapshot '{clean}' already exists on mixer '{_mixer.Name}'.");
        }

        AudioMixerSnapshot snapshot = new(_mixer, clean);
        if (captureCurrent)
        {
            snapshot.CaptureFromCurrent();
        }

        _mixer._snapshots.Add(snapshot);
        _mixer.CurrentSnapshot ??= snapshot;
        return snapshot;
    }

    /// <summary>Finds a snapshot by name (Unity's <c>AudioMixer.FindSnapshot</c>).</summary>
    public AudioMixerSnapshot? FindSnapshot(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : _mixer._snapshots.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Transitions to a single snapshot over <paramref name="timeToReach"/> seconds (<c>&lt;= 0</c> applies immediately).</summary>
    public void TransitionToSnapshot(AudioMixerSnapshot snapshot, float timeToReach)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!ReferenceEquals(snapshot.Mixer, _mixer))
        {
            throw new InvalidOperationException("Snapshot belongs to a different AudioMixer.");
        }

        _mixer.CurrentSnapshot = snapshot;
        TransitionToSnapshots([(snapshot, 1f)], timeToReach);
    }

    /// <summary>
    /// Smoothly blends toward a normalized weighted combination of <paramref name="weightedSnapshots"/>
    /// over <paramref name="timeToReach"/> seconds (Unity's <c>AudioMixer.TransitionToSnapshots</c>).
    /// </summary>
    public void TransitionToSnapshots(
        IReadOnlyList<(AudioMixerSnapshot snapshot, float weight)> weightedSnapshots,
        float timeToReach)
    {
        ArgumentNullException.ThrowIfNull(weightedSnapshots);
        if (weightedSnapshots.Count == 0)
        {
            throw new ArgumentException("Snapshots and weights must be non-empty and equal length.");
        }

        float weightSum = 0f;
        for (int i = 0; i < weightedSnapshots.Count; i++)
        {
            (AudioMixerSnapshot snapshot, float weight) = weightedSnapshots[i];
            if (!ReferenceEquals(snapshot.Mixer, _mixer))
            {
                throw new InvalidOperationException($"Snapshot '{snapshot.Name}' belongs to a different AudioMixer.");
            }

            float w = MathF.Max(0f, AudioMath.Sanitize(weight));
            weightSum += w;
        }

        if (weightSum <= 1.0e-6f)
        {
            return;
        }

        Dictionary<string, AudioMixerGroupSnapshotState> start = _mixer.State.CaptureCurrentBaseline();
        Dictionary<string, AudioMixerGroupSnapshotState> target = new(StringComparer.OrdinalIgnoreCase);

        foreach (AudioMixerGroup group in _mixer._groups)
        {
            float vol = 0f;
            float pitch = 0f;
            float[] sends = new float[group.Sends.Count];
            List<Dictionary<string, float>> effects = [];
            for (int e = 0; e < group.Effects.Count; e++)
            {
                effects.Add(new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase));
            }

            for (int i = 0; i < weightedSnapshots.Count; i++)
            {
                (AudioMixerSnapshot snapshot, float weight) = weightedSnapshots[i];
                float w = MathF.Max(0f, AudioMath.Sanitize(weight)) / weightSum;
                if (w <= 0f) continue;

                AudioMixerGroupSnapshotState state = snapshot.GroupStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? found)
                    ? found
                    : start[group.Path];

                vol += state.VolumeDb * w;
                pitch += state.Pitch * w;

                for (int s = 0; s < sends.Length; s++)
                {
                    float sv = s < state.SendLevelsDb.Count ? state.SendLevelsDb[s] : group.Sends[s].LevelDb;
                    sends[s] += sv * w;
                }

                for (int e = 0; e < group.Effects.Count; e++)
                {
                    IReadOnlyDictionary<string, float> defaults = group.Effects[e].GetParameters();
                    Dictionary<string, float>? snapParams = e < state.EffectParameters.Count ? state.EffectParameters[e] : null;
                    foreach ((string pName, float fallback) in defaults)
                    {
                        float pv = snapParams is not null && snapParams.TryGetValue(pName, out float foundVal) ? foundVal : fallback;
                        effects[e][pName] = effects[e].GetValueOrDefault(pName) + (pv * w);
                    }
                }
            }

            target[group.Path] = new AudioMixerGroupSnapshotState
            {
                VolumeDb = vol,
                Pitch = pitch,
                SendLevelsDb = [.. sends],
                EffectParameters = effects
            };
        }

        float duration = AudioMath.Sanitize(timeToReach);
        if (duration <= 1.0e-5f)
        {
            _mixer._transitionStart = null;
            _mixer._transitionTarget = null;
            _mixer._isTransitioning = false;
            _mixer.State.ApplyBaseline(target);
            return;
        }

        _mixer._transitionStart = start;
        _mixer._transitionTarget = target;
        _mixer._transitionDuration = duration;
        _mixer._transitionElapsed = 0f;
        _mixer._isTransitioning = true;
    }

    /// <summary>Advances any in-progress snapshot blend by <paramref name="deltaTime"/> seconds.</summary>
    public void AdvanceSnapshotTransition(float deltaTime)
    {
        if (!_mixer._isTransitioning || _mixer._transitionStart is null || _mixer._transitionTarget is null)
        {
            return;
        }

        if (!float.IsFinite(deltaTime) || deltaTime <= 0f)
        {
            return;
        }

        _mixer._transitionElapsed += deltaTime;
        float t = Math.Clamp(_mixer._transitionElapsed / _mixer._transitionDuration, 0f, 1f);
        float inv = 1f - t;

        Dictionary<string, AudioMixerGroupSnapshotState> blended = new(StringComparer.OrdinalIgnoreCase);
        foreach (AudioMixerGroup group in _mixer._groups)
        {
            if (!_mixer._transitionStart.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? a) ||
                !_mixer._transitionTarget.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? b))
            {
                continue;
            }

            List<float> sends = [];
            int sendCount = Math.Min(group.Sends.Count, Math.Min(a.SendLevelsDb.Count, b.SendLevelsDb.Count));
            for (int s = 0; s < sendCount; s++)
            {
                sends.Add((a.SendLevelsDb[s] * inv) + (b.SendLevelsDb[s] * t));
            }

            List<Dictionary<string, float>> effects = [];
            for (int e = 0; e < group.Effects.Count; e++)
            {
                Dictionary<string, float> dict = new(StringComparer.OrdinalIgnoreCase);
                if (e < b.EffectParameters.Count)
                {
                    foreach ((string pName, float bv) in b.EffectParameters[e])
                    {
                        float av = e < a.EffectParameters.Count && a.EffectParameters[e].TryGetValue(pName, out float found)
                            ? found
                            : bv;
                        dict[pName] = (av * inv) + (bv * t);
                    }
                }

                effects.Add(dict);
            }

            blended[group.Path] = new AudioMixerGroupSnapshotState
            {
                VolumeDb = (a.VolumeDb * inv) + (b.VolumeDb * t),
                Pitch = (a.Pitch * inv) + (b.Pitch * t),
                SendLevelsDb = sends,
                EffectParameters = effects
            };
        }

        _mixer.State.ApplyBaseline(blended);

        if (t >= 1f)
        {
            _mixer._isTransitioning = false;
            _mixer._transitionStart = null;
            _mixer._transitionTarget = null;
        }
    }


    internal void SetCurrentSnapshotReference(AudioMixerSnapshot? snapshot) => _mixer.CurrentSnapshot = snapshot;
}
