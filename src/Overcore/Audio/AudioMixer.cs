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
public sealed partial class AudioMixer : ScriptableObject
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
}
