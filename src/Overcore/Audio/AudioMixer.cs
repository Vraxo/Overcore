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

    internal readonly List<AudioMixerGroup> _groups = [];
    internal readonly List<AudioMixerSnapshot> _snapshots = [];
    internal readonly Dictionary<string, AudioMixerExposedParameter> _exposed = new(StringComparer.OrdinalIgnoreCase);

    internal bool _topologyDirty = true;
    internal AudioMixerGroup[] _cachedOrder = [];

    // Active snapshot transition state.
    internal Dictionary<string, AudioMixerGroupSnapshotState>? _transitionStart;
    internal Dictionary<string, AudioMixerGroupSnapshotState>? _transitionTarget;
    internal float _transitionDuration;
    internal float _transitionElapsed;
    internal bool _isTransitioning;

    // Last snapshot-evaluated values (without exposed-parameter overrides) so ClearFloat restores cleanly.
    internal readonly Dictionary<string, AudioMixerGroupSnapshotState> _baselineStates =
        new(StringComparer.OrdinalIgnoreCase);

    internal AudioMixerGroupGraph GroupGraph { get; }
    internal AudioMixerRouting Routing { get; }
    internal AudioMixerSnapshotController SnapshotController { get; }
    internal AudioMixerParameterController ParameterController { get; }
    internal AudioMixerMuting Muting { get; }
    internal AudioMixerState State { get; }

    public AudioMixer()
    {
        Name = "NewAudioMixer";
        GroupGraph = new AudioMixerGroupGraph(this);
        Routing = new AudioMixerRouting(this);
        SnapshotController = new AudioMixerSnapshotController(this);
        ParameterController = new AudioMixerParameterController(this);
        Muting = new AudioMixerMuting(this);
        State = new AudioMixerState(this);

        MasterGroup = new AudioMixerGroup(this, MasterGroupName, parent: null);
        _groups.Add(MasterGroup);
    }

    /// <summary>Root output bus.</summary>
    [HideInInspector]
    public AudioMixerGroup MasterGroup { get; internal set; }

    /// <summary>All buses in this mixer, starting with <see cref="MasterGroup"/>.</summary>
    [HideInInspector]
    public IReadOnlyList<AudioMixerGroup> Groups => _groups;

    /// <summary>Saved mix snapshots.</summary>
    [HideInInspector]
    public IReadOnlyList<AudioMixerSnapshot> Snapshots => _snapshots;

    /// <summary>The most recently targeted single snapshot, if any.</summary>
    [HideInInspector]
    public AudioMixerSnapshot? CurrentSnapshot { get; internal set; }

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
    public static AudioMixer CreateDefaultGameMixer(string name = "MainMixer", bool duckMusicOnVoice = true) =>
        AudioMixerPresets.CreateDefaultGameMixer(name, duckMusicOnVoice);

    public AudioMixerGroup CreateGroup(string name, AudioMixerGroup? parent = null) => GroupGraph.CreateGroup(name, parent);
    public bool RemoveGroup(AudioMixerGroup group) => GroupGraph.RemoveGroup(group);
    public void ReparentGroup(AudioMixerGroup group, AudioMixerGroup newParent) => GroupGraph.ReparentGroup(group, newParent);
    public AudioMixerGroup? FindGroup(string? nameOrPath) => GroupGraph.FindGroup(nameOrPath);
    public AudioMixerGroup[] FindMatchingGroups(string? subPath) => GroupGraph.FindMatchingGroups(subPath);
    public IReadOnlyList<AudioMixerGroup> GetEvaluationOrder() => GroupGraph.GetEvaluationOrder();
    internal void ResetForDeserialization() => GroupGraph.ResetForDeserialization();
    internal void MarkTopologyDirty() => GroupGraph.MarkTopologyDirty();

    public AudioMixerSend AddSend(AudioMixerGroup source, AudioMixerGroup target, float levelDb = 0f, bool preFader = false) => Routing.AddSend(source, target, levelDb, preFader);
    public bool RemoveSend(AudioMixerGroup source, AudioMixerSend send) => Routing.RemoveSend(source, send);
    public void SetDuckSource(AudioMixerGroup duckedGroup, AudioMixerGroup? keySource) => Routing.SetDuckSource(duckedGroup, keySource);

    public AudioMixerSnapshot CreateSnapshot(string name, bool captureCurrent = true) => SnapshotController.CreateSnapshot(name, captureCurrent);
    public AudioMixerSnapshot? FindSnapshot(string? name) => SnapshotController.FindSnapshot(name);
    public void TransitionToSnapshot(AudioMixerSnapshot snapshot, float timeToReach) => SnapshotController.TransitionToSnapshot(snapshot, timeToReach);
    public void TransitionToSnapshots(IReadOnlyList<(AudioMixerSnapshot snapshot, float weight)> weightedSnapshots, float timeToReach) => SnapshotController.TransitionToSnapshots(weightedSnapshots, timeToReach);
    public void AdvanceSnapshotTransition(float deltaTime) => SnapshotController.AdvanceSnapshotTransition(deltaTime);
    internal void SetCurrentSnapshotReference(AudioMixerSnapshot? snapshot) => SnapshotController.SetCurrentSnapshotReference(snapshot);

    public AudioMixerExposedParameter ExposeParameter(string name, AudioMixerGroup group, AudioMixerParameterKind kind, int targetIndex = 0, string parameterName = "") => ParameterController.ExposeParameter(name, group, kind, targetIndex, parameterName);
    public bool UnexposeParameter(string name) => ParameterController.UnexposeParameter(name);
    public bool SetFloat(string name, float value) => ParameterController.SetFloat(name, value);
    public bool GetFloat(string name, out float value) => ParameterController.GetFloat(name, out value);
    public bool ClearFloat(string name) => ParameterController.ClearFloat(name);

    public bool HasAnySolo() => Muting.HasAnySolo();
    public bool IsGroupEffectivelyMuted(AudioMixerGroup group, bool anySolo) => Muting.IsGroupEffectivelyMuted(group, anySolo);
}
