using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;

namespace Overcore.Audio;

/// <summary>
/// Hierarchical stereo DSP bus mixer asset (Unity's <c>AudioMixer</c>), supporting parent/child routing,
/// pre/post-fader sends, sidechain ducking, mute/solo-in-place, exposed parameters, weighted snapshot transitions,
/// live metering, and both <c>.mixer</c> and <c>.asset</c> YAML serialization.
/// </summary>
[CreateAssetMenu("Audio/Audio Mixer", "NewAudioMixer", 0)]
public sealed class AudioMixer : ScriptableObject
{
    public const string MasterGroupName = "Master";

    private readonly List<AudioMixerGroup> _groups = [];
    private readonly List<AudioMixerSnapshot> _snapshots = [];
    private readonly Dictionary<string, AudioMixerExposedParameter> _exposed = new(StringComparer.OrdinalIgnoreCase);

    private bool _topologyDirty = true;
    private AudioMixerGroup[] _cachedOrder = [];

    // Active snapshot transition state.
    private Dictionary<string, AudioMixerGroupSnapshotState>? _transitionStart;
    private Dictionary<string, AudioMixerGroupSnapshotState>? _transitionTarget;
    private float _transitionDuration;
    private float _transitionElapsed;
    private bool _isTransitioning;

    // Last snapshot-evaluated values (without exposed-parameter overrides) so ClearFloat restores cleanly.
    private readonly Dictionary<string, AudioMixerGroupSnapshotState> _baselineStates =
        new(StringComparer.OrdinalIgnoreCase);

    public AudioMixer()
    {
        Name = "NewAudioMixer";
        MasterGroup = new AudioMixerGroup(this, MasterGroupName, parent: null);
        _groups.Add(MasterGroup);
    }

    /// <summary>Root output bus.</summary>
    [HideInInspector]
    public AudioMixerGroup MasterGroup { get; private set; }

    /// <summary>All buses in this mixer, starting with <see cref="MasterGroup"/>.</summary>
    [HideInInspector]
    public IReadOnlyList<AudioMixerGroup> Groups => _groups;

    /// <summary>Saved mix snapshots.</summary>
    [HideInInspector]
    public IReadOnlyList<AudioMixerSnapshot> Snapshots => _snapshots;

    /// <summary>The most recently targeted single snapshot, if any.</summary>
    [HideInInspector]
    public AudioMixerSnapshot? CurrentSnapshot { get; private set; }

    /// <summary>True while interpolating toward target snapshot(s).</summary>
    [HideInInspector]
    public bool IsTransitioning => _isTransitioning;

    /// <summary>All exposed parameters keyed by name.</summary>
    [HideInInspector]
    public IReadOnlyDictionary<string, AudioMixerExposedParameter> ExposedParameters => _exposed;

    /// <summary>
    /// Serialized YAML representation used automatically when persisted as a <c>.asset</c> via
    /// <see cref="Serialization.ScriptableObjectSerializer"/>. Standalone <c>.mixer</c> files use
    /// <see cref="AudioMixerAsset"/> directly.
    /// </summary>
    public string SerializedGraph
    {
        get => AudioMixerAsset.SerializeToYaml(this);
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                AudioMixerAsset.ApplyYamlTo(this, value);
            }
        }
    }

    /// <summary>Creates a standard game-ready mixer preset (Master → Music, SFX, Voice, Ambience, UI + Default/Paused snapshots).</summary>
    public static AudioMixer CreateDefaultGameMixer(string name = "MainMixer", bool duckMusicOnVoice = true)
    {
        AudioMixer mixer = new() { Name = name };
        AudioMixerGroup music = mixer.CreateGroup("Music");
        AudioMixerGroup sfx = mixer.CreateGroup("SFX");
        AudioMixerGroup voice = mixer.CreateGroup("Voice");
        AudioMixerGroup ambience = mixer.CreateGroup("Ambience");
        AudioMixerGroup ui = mixer.CreateGroup("UI");

        if (duckMusicOnVoice)
        {
            music.AddEffect(new CompressorEffect
            {
                Name = "Voice Duck",
                ThresholdDb = -24f,
                Ratio = 5f,
                AttackMs = 15f,
                ReleaseMs = 250f,
                KneeDb = 6f,
                UseSidechain = true
            });
            mixer.SetDuckSource(music, voice);
        }

        mixer.ExposeParameter("MasterVolume", mixer.MasterGroup, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("MusicVolume", music, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("SfxVolume", sfx, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("VoiceVolume", voice, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("AmbienceVolume", ambience, AudioMixerParameterKind.GroupVolumeDb);
        mixer.ExposeParameter("UiVolume", ui, AudioMixerParameterKind.GroupVolumeDb);

        AudioMixerSnapshot def = mixer.CreateSnapshot("Default", captureCurrent: true);
        AudioMixerSnapshot paused = mixer.CreateSnapshot("Paused", captureCurrent: true);
        paused.SetGroupVolumeDb(music, -12f);
        paused.SetGroupVolumeDb(sfx, -24f);
        paused.SetGroupVolumeDb(ambience, -24f);
        mixer.CurrentSnapshot = def;
        return mixer;
    }

    /// <summary>Creates a new child group under <paramref name="parent"/> (defaults to <see cref="MasterGroup"/>).</summary>
    public AudioMixerGroup CreateGroup(string name, AudioMixerGroup? parent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string clean = name.Trim().Replace('/', '_');
        AudioMixerGroup owner = parent ?? MasterGroup;
        if (!ReferenceEquals(owner.Mixer, this))
        {
            throw new InvalidOperationException("Parent group belongs to a different AudioMixer.");
        }

        if (owner.Children.Any(c => c.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A child group named '{clean}' already exists under '{owner.Path}'.");
        }

        AudioMixerGroup group = new(this, clean, owner);
        owner.ChildrenMutable.Add(group);
        _groups.Add(group);
        _topologyDirty = true;
        return group;
    }

    /// <summary>Removes a non-Master group and all of its descendants from this mixer.</summary>
    public bool RemoveGroup(AudioMixerGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.IsMaster || !ReferenceEquals(group.Mixer, this))
        {
            return false;
        }

        List<AudioMixerGroup> subtree = _groups.Where(g => g.IsSelfOrDescendantOf(group)).ToList();
        HashSet<string> removedPaths = new(subtree.Select(g => g.Path), StringComparer.OrdinalIgnoreCase);

        group.Parent?.ChildrenMutable.Remove(group);
        foreach (AudioMixerGroup node in subtree)
        {
            _groups.Remove(node);
            _baselineStates.Remove(node.Path);
        }

        foreach (AudioMixerGroup remaining in _groups)
        {
            remaining.SendsMutable.RemoveAll(s =>
            {
                AudioMixerGroup? resolved = FindGroup(s.TargetGroupPath);
                return resolved is null || removedPaths.Contains(s.TargetGroupPath);
            });

            if (!string.IsNullOrEmpty(remaining.DuckSourceGroupPath) && FindGroup(remaining.DuckSourceGroupPath) is null)
            {
                remaining.DuckSourceGroupPath = string.Empty;
            }
        }

        _topologyDirty = true;
        return true;
    }

    /// <summary>Moves <paramref name="group"/> under <paramref name="newParent"/>, throwing on cycles.</summary>
    public void ReparentGroup(AudioMixerGroup group, AudioMixerGroup newParent)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(newParent);
        if (group.IsMaster)
        {
            throw new InvalidOperationException("Cannot reparent the Master group.");
        }

        if (!ReferenceEquals(group.Mixer, this) || !ReferenceEquals(newParent.Mixer, this))
        {
            throw new InvalidOperationException("Both groups must belong to this AudioMixer.");
        }

        if (newParent.IsSelfOrDescendantOf(group))
        {
            throw new InvalidOperationException($"Reparenting '{group.Path}' under '{newParent.Path}' would create a cycle.");
        }

        AudioMixerGroup? oldParent = group.Parent;
        oldParent?.ChildrenMutable.Remove(group);
        group.Parent = newParent;
        newParent.ChildrenMutable.Add(group);

        if (HasCycle())
        {
            newParent.ChildrenMutable.Remove(group);
            group.Parent = oldParent;
            oldParent?.ChildrenMutable.Add(group);
            throw new InvalidOperationException(
                $"Reparenting '{group.Path}' under '{newParent.Path}' would create a send/duck routing cycle.");
        }

        _topologyDirty = true;
    }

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

    /// <summary>Finds a group by exact full path or short name.</summary>
    public AudioMixerGroup? FindGroup(string? nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath))
        {
            return null;
        }

        string trimmed = nameOrPath.Trim().Trim('/');
        AudioMixerGroup? byPath = _groups.FirstOrDefault(g => g.Path.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (byPath is not null) return byPath;

        return _groups.FirstOrDefault(g => g.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Unity-compatible group search returning every group whose path matches or sits underneath
    /// <paramref name="subPath"/> (or whose name matches when no slash is given).
    /// </summary>
    public AudioMixerGroup[] FindMatchingGroups(string? subPath)
    {
        if (string.IsNullOrWhiteSpace(subPath))
        {
            return [.. _groups];
        }

        string query = subPath.Trim().Trim('/');
        if (query.Contains('/'))
        {
            return _groups
                .Where(g => g.Path.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                            g.Path.StartsWith(query + "/", StringComparison.OrdinalIgnoreCase) ||
                            g.Path.EndsWith("/" + query, StringComparison.OrdinalIgnoreCase) ||
                            g.Path.Contains("/" + query + "/", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        return _groups
            .Where(g => g.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                        g.Path.Contains("/" + query + "/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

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

    /// <summary>Exposes a parameter so scripts can drive it via <see cref="SetFloat"/> / <see cref="GetFloat"/> / <see cref="ClearFloat"/>.</summary>
    public AudioMixerExposedParameter ExposeParameter(
        string name,
        AudioMixerGroup group,
        AudioMixerParameterKind kind,
        int targetIndex = 0,
        string parameterName = "")
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!ReferenceEquals(group.Mixer, this))
        {
            throw new InvalidOperationException("Group belongs to a different AudioMixer.");
        }

        AudioMixerExposedParameter param = new(name, group.Path, kind, targetIndex, parameterName);
        _exposed[param.Name] = param;
        return param;
    }

    /// <summary>Removes an exposed parameter registration.</summary>
    public bool UnexposeParameter(string name) => _exposed.Remove(name);

    /// <summary>Overrides an exposed parameter value (takes precedence over snapshot blends until <see cref="ClearFloat"/>).</summary>
    public bool SetFloat(string name, float value)
    {
        if (!_exposed.TryGetValue(name, out AudioMixerExposedParameter? param))
        {
            return false;
        }

        AudioMixerGroup? group = FindGroup(param.GroupPath);
        if (group is null) return false;

        if (!param.IsOverridden)
        {
            EnsureGroupBaseline(group);
        }

        float clean = AudioMath.Sanitize(value);
        if (!WriteParameterToGroup(group, param, clean))
        {
            return false;
        }

        param.IsOverridden = true;
        param.OverrideValue = ReadParameterFromGroup(group, param, out float actual) ? actual : clean;
        return true;
    }

    /// <summary>Reads the current value of an exposed parameter.</summary>
    public bool GetFloat(string name, out float value)
    {
        value = 0f;
        if (!_exposed.TryGetValue(name, out AudioMixerExposedParameter? param))
        {
            return false;
        }

        AudioMixerGroup? group = FindGroup(param.GroupPath);
        return group is not null && ReadParameterFromGroup(group, param, out value);
    }

    /// <summary>Clears a <see cref="SetFloat"/> override and restores the underlying snapshot/baseline value.</summary>
    public bool ClearFloat(string name)
    {
        if (!_exposed.TryGetValue(name, out AudioMixerExposedParameter? param))
        {
            return false;
        }

        if (!param.IsOverridden)
        {
            return true;
        }

        param.IsOverridden = false;
        AudioMixerGroup? group = FindGroup(param.GroupPath);
        if (group is not null && _baselineStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? baseline))
        {
            float restored = ReadParameterFromState(baseline, param, group);
            WriteParameterToGroup(group, param, restored);
        }

        return true;
    }

    /// <summary>Returns true when at least one non-Master (or Master) group has <see cref="AudioMixerGroup.Solo"/> enabled.</summary>
    public bool HasAnySolo()
    {
        for (int i = 0; i < _groups.Count; i++)
        {
            if (_groups[i].Solo) return true;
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

        for (int i = 0; i < _groups.Count; i++)
        {
            if (_groups[i].Solo && _groups[i].IsSelfOrDescendantOf(group))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns a cached bottom-up topological processing order where every child bus, send source, and sidechain
    /// duck key source executes before any bus that consumes its signal.
    /// </summary>
    public IReadOnlyList<AudioMixerGroup> GetEvaluationOrder()
    {
        if (!_topologyDirty && _cachedOrder.Length == _groups.Count)
        {
            return _cachedOrder;
        }

        _cachedOrder = BuildTopologicalOrder(out _);
        _topologyDirty = false;
        return _cachedOrder;
    }

    internal void ResetForDeserialization()
    {
        _groups.Clear();
        _snapshots.Clear();
        _exposed.Clear();
        _baselineStates.Clear();
        _transitionStart = null;
        _transitionTarget = null;
        _isTransitioning = false;
        CurrentSnapshot = null;

        MasterGroup = new AudioMixerGroup(this, MasterGroupName, parent: null);
        _groups.Add(MasterGroup);
        _topologyDirty = true;
    }

    internal void MarkTopologyDirty() => _topologyDirty = true;

    internal void SetCurrentSnapshotReference(AudioMixerSnapshot? snapshot) => CurrentSnapshot = snapshot;

    private bool HasCycle()
    {
        _ = BuildTopologicalOrder(out bool hasCycle);
        return hasCycle;
    }

    private AudioMixerGroup[] BuildTopologicalOrder(out bool hasCycle)
    {
        int n = _groups.Count;
        Dictionary<AudioMixerGroup, int> indexOf = new(n);
        for (int i = 0; i < n; i++) indexOf[_groups[i]] = i;

        List<int>[] outgoing = new List<int>[n];
        int[] inDegree = new int[n];
        for (int i = 0; i < n; i++) outgoing[i] = [];

        void AddEdge(int producer, int consumer)
        {
            if (producer == consumer || outgoing[producer].Contains(consumer)) return;
            outgoing[producer].Add(consumer);
            inDegree[consumer]++;
        }

        for (int i = 0; i < n; i++)
        {
            AudioMixerGroup g = _groups[i];
            if (g.Parent is not null && indexOf.TryGetValue(g.Parent, out int parentIdx))
            {
                AddEdge(i, parentIdx);
            }

            foreach (AudioMixerSend send in g.Sends)
            {
                AudioMixerGroup? target = FindGroup(send.TargetGroupPath);
                if (target is not null && indexOf.TryGetValue(target, out int targetIdx))
                {
                    AddEdge(i, targetIdx);
                }
            }

            if (!string.IsNullOrEmpty(g.DuckSourceGroupPath))
            {
                AudioMixerGroup? key = FindGroup(g.DuckSourceGroupPath);
                if (key is not null && indexOf.TryGetValue(key, out int keyIdx))
                {
                    AddEdge(keyIdx, i);
                }
            }
        }

        Queue<int> ready = new();
        for (int i = 0; i < n; i++)
        {
            if (inDegree[i] == 0) ready.Enqueue(i);
        }

        List<AudioMixerGroup> order = new(n);
        while (ready.Count > 0)
        {
            int cur = ready.Dequeue();
            order.Add(_groups[cur]);
            foreach (int next in outgoing[cur])
            {
                if (--inDegree[next] == 0)
                {
                    ready.Enqueue(next);
                }
            }
        }

        hasCycle = order.Count != n;
        if (hasCycle)
        {
            // Fallback append any remaining groups so runtime never drops Master.
            for (int i = 0; i < n; i++)
            {
                if (!order.Contains(_groups[i])) order.Add(_groups[i]);
            }
        }

        return [.. order];
    }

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
