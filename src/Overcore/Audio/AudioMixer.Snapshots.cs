using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

public sealed partial class AudioMixer : ScriptableObject
{
    /// <summary>Creates (or replaces if unique name required) a named snapshot.</summary>
    public AudioMixerSnapshot CreateSnapshot(string name, bool captureCurrent = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string clean = name.Trim();
        if (_snapshots.Any(s => s.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Snapshot '{clean}' already exists on mixer '{Name}'.");
        }

        AudioMixerSnapshot snapshot = new(this, clean);
        if (captureCurrent)
        {
            snapshot.CaptureFromCurrent();
        }

        _snapshots.Add(snapshot);
        CurrentSnapshot ??= snapshot;
        return snapshot;
    }

    /// <summary>Finds a snapshot by name (Unity's <c>AudioMixer.FindSnapshot</c>).</summary>
    public AudioMixerSnapshot? FindSnapshot(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : _snapshots.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Transitions to a single snapshot over <paramref name="timeToReach"/> seconds (<c>&lt;= 0</c> applies immediately).</summary>
    public void TransitionToSnapshot(AudioMixerSnapshot snapshot, float timeToReach)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!ReferenceEquals(snapshot.Mixer, this))
        {
            throw new InvalidOperationException("Snapshot belongs to a different AudioMixer.");
        }

        CurrentSnapshot = snapshot;
        TransitionToSnapshots([snapshot], [1f], timeToReach);
    }

    /// <summary>
    /// Smoothly blends toward a normalized weighted combination of <paramref name="snapshots"/>
    /// over <paramref name="timeToReach"/> seconds (Unity's <c>AudioMixer.TransitionToSnapshots</c>).
    /// </summary>
    public void TransitionToSnapshots(
        IReadOnlyList<AudioMixerSnapshot> snapshots,
        IReadOnlyList<float> weights,
        float timeToReach)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(weights);
        if (snapshots.Count == 0 || snapshots.Count != weights.Count)
        {
            throw new ArgumentException("Snapshots and weights must be non-empty and equal length.");
        }

        float weightSum = 0f;
        for (int i = 0; i < snapshots.Count; i++)
        {
            if (!ReferenceEquals(snapshots[i].Mixer, this))
            {
                throw new InvalidOperationException($"Snapshot '{snapshots[i].Name}' belongs to a different AudioMixer.");
            }

            float w = MathF.Max(0f, AudioMath.Sanitize(weights[i]));
            weightSum += w;
        }

        if (weightSum <= 1.0e-6f)
        {
            return;
        }

        Dictionary<string, AudioMixerGroupSnapshotState> start = CaptureCurrentBaseline();
        Dictionary<string, AudioMixerGroupSnapshotState> target = new(StringComparer.OrdinalIgnoreCase);

        foreach (AudioMixerGroup group in _groups)
        {
            float vol = 0f;
            float pitch = 0f;
            float[] sends = new float[group.Sends.Count];
            List<Dictionary<string, float>> effects = [];
            for (int e = 0; e < group.Effects.Count; e++)
            {
                effects.Add(new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase));
            }

            for (int i = 0; i < snapshots.Count; i++)
            {
                float w = MathF.Max(0f, AudioMath.Sanitize(weights[i])) / weightSum;
                if (w <= 0f) continue;

                AudioMixerGroupSnapshotState state = snapshots[i].GroupStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? found)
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
            _transitionStart = null;
            _transitionTarget = null;
            _isTransitioning = false;
            ApplyBaseline(target);
            return;
        }

        _transitionStart = start;
        _transitionTarget = target;
        _transitionDuration = duration;
        _transitionElapsed = 0f;
        _isTransitioning = true;
    }

    /// <summary>Advances any in-progress snapshot blend by <paramref name="deltaTime"/> seconds.</summary>
    public void AdvanceSnapshotTransition(float deltaTime)
    {
        if (!_isTransitioning || _transitionStart is null || _transitionTarget is null)
        {
            return;
        }

        if (!float.IsFinite(deltaTime) || deltaTime <= 0f)
        {
            return;
        }

        _transitionElapsed += deltaTime;
        float t = Math.Clamp(_transitionElapsed / _transitionDuration, 0f, 1f);
        float inv = 1f - t;

        Dictionary<string, AudioMixerGroupSnapshotState> blended = new(StringComparer.OrdinalIgnoreCase);
        foreach (AudioMixerGroup group in _groups)
        {
            if (!_transitionStart.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? a) ||
                !_transitionTarget.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? b))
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

        ApplyBaseline(blended);

        if (t >= 1f)
        {
            _isTransitioning = false;
            _transitionStart = null;
            _transitionTarget = null;
        }
    }


    internal void SetCurrentSnapshotReference(AudioMixerSnapshot? snapshot) => CurrentSnapshot = snapshot;
}
