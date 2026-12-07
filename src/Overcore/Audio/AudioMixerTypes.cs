namespace Overcore.Audio;

/// <summary>Live peak/RMS telemetry computed for an <see cref="AudioMixerGroup"/> on every rendered DSP block.</summary>
public readonly record struct AudioMixerMeter(
    float PeakLeft,
    float PeakRight,
    float RmsLeft,
    float RmsRight,
    float PeakDb,
    float RmsDb,
    bool Clipping,
    int ActiveVoices,
    int VirtualVoices)
{
    public static AudioMixerMeter Silent { get; } = new(
        0f, 0f, 0f, 0f, AudioMath.MinDecibels, AudioMath.MinDecibels, false, 0, 0);
}

/// <summary>Auxiliary send connection from one <see cref="AudioMixerGroup"/> to another (return/FX bus).</summary>
public sealed class AudioMixerSend
{
    private float _levelDb;

    public AudioMixerSend(string targetGroupPath, float levelDb = 0f, bool preFader = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetGroupPath);
        TargetGroupPath = targetGroupPath.Trim();
        LevelDb = levelDb;
        PreFader = preFader;
    }

    /// <summary>Name or hierarchical path of the destination group (e.g. <c>"Master/ReverbReturn"</c> or <c>"ReverbReturn"</c>).</summary>
    public string TargetGroupPath { get; set; }

    /// <summary>Send attenuation in dB (<c>-80</c> = off, <c>0</c> = unity, <c>+20</c> max).</summary>
    public float LevelDb
    {
        get => _levelDb;
        set => _levelDb = Math.Clamp(AudioMath.Sanitize(value), AudioMath.MinDecibels, AudioMath.MaxDecibels);
    }

    /// <summary>When true, taps the group before its own volume fader; otherwise post-fader.</summary>
    public bool PreFader { get; set; }
}

/// <summary>Which property of an <see cref="AudioMixerGroup"/> an exposed parameter controls.</summary>
public enum AudioMixerParameterKind
{
    GroupVolumeDb,
    GroupPitch,
    SendLevelDb,
    EffectParameter
}

/// <summary>Named parameter exposed for script/UI control via <see cref="AudioMixer.SetFloat"/>.</summary>
public sealed class AudioMixerExposedParameter
{
    public AudioMixerExposedParameter(
        string name,
        string groupPath,
        AudioMixerParameterKind kind,
        int targetIndex = 0,
        string parameterName = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupPath);
        Name = name.Trim();
        GroupPath = groupPath.Trim();
        Kind = kind;
        TargetIndex = Math.Max(0, targetIndex);
        ParameterName = parameterName?.Trim() ?? string.Empty;
    }

    public string Name { get; }
    public string GroupPath { get; }
    public AudioMixerParameterKind Kind { get; }
    public int TargetIndex { get; }
    public string ParameterName { get; }
    public bool IsOverridden { get; internal set; }
    public float OverrideValue { get; internal set; }
}

/// <summary>One submix bus in an <see cref="AudioMixer"/> hierarchy (Unity's <c>AudioMixerGroup</c>).</summary>
public sealed class AudioMixerGroup
{
    private readonly List<AudioMixerGroup> _children = [];
    private readonly List<IAudioDspEffect> _effects = [];
    private readonly List<AudioMixerSend> _sends = [];
    private float _volumeDb;
    private float _pitch = 1f;

    internal AudioMixerGroup(AudioMixer mixer, string name, AudioMixerGroup? parent)
    {
        Mixer = mixer;
        Name = name;
        Parent = parent;
    }

    /// <summary>The owning mixer asset.</summary>
    public AudioMixer Mixer { get; }

    /// <summary>Short bus name (e.g. <c>"SFX"</c>).</summary>
    public string Name { get; set; }

    /// <summary>Parent bus, or <c>null</c> for <see cref="AudioMixer.MasterGroup"/>.</summary>
    public AudioMixerGroup? Parent { get; internal set; }

    /// <summary>Full slash-separated path from root (e.g. <c>"Master/SFX/Weapons"</c>).</summary>
    public string Path => Parent is null ? Name : $"{Parent.Path}/{Name}";

    /// <summary>True when this is the root Master bus.</summary>
    public bool IsMaster => Parent is null;

    /// <summary>Direct child groups routed into this bus.</summary>
    public IReadOnlyList<AudioMixerGroup> Children => _children;

    /// <summary>Ordered DSP effect insert chain executed on this bus before summing to <see cref="Parent"/>.</summary>
    public IList<IAudioDspEffect> Effects => _effects;

    /// <summary>Auxiliary send taps routed to other buses in the same mixer.</summary>
    public IReadOnlyList<AudioMixerSend> Sends => _sends;

    /// <summary>Bus fader gain in decibels (<c>-80</c> = silence, <c>0</c> = unity, <c>+20</c> max).</summary>
    public float VolumeDb
    {
        get => _volumeDb;
        set => _volumeDb = Math.Clamp(AudioMath.Sanitize(value), AudioMath.MinDecibels, AudioMath.MaxDecibels);
    }

    /// <summary>Cumulative pitch multiplier applied to voices routed into this bus (<c>0.01..10</c>).</summary>
    public float Pitch
    {
        get => _pitch;
        set => _pitch = Math.Clamp(AudioMath.Sanitize(value, 1f), 0.01f, 10f);
    }

    /// <summary>Mutes this bus and its contribution downstream.</summary>
    public bool Mute { get; set; }

    /// <summary>Solos this bus branch in-place (mutes unrelated sibling buses while any group in the mixer is soloed).</summary>
    public bool Solo { get; set; }

    /// <summary>Bypasses all insert effects in <see cref="Effects"/>.</summary>
    public bool BypassEffects { get; set; }

    /// <summary>
    /// Optional name/path of another bus whose post-fader audio keys any sidechain-enabled
    /// <see cref="CompressorEffect"/> on this bus (Unity's Duck Volume pattern).
    /// </summary>
    public string DuckSourceGroupPath { get; internal set; } = string.Empty;

    /// <summary>Latest peak/RMS metering readout computed by <see cref="AudioMixerEngine"/>.</summary>
    public AudioMixerMeter Meter { get; internal set; } = AudioMixerMeter.Silent;

    /// <summary>Combined pitch multiplier multiplying this group's pitch with every ancestor up to Master.</summary>
    public float CumulativePitch
    {
        get
        {
            float p = _pitch;
            for (AudioMixerGroup? cursor = Parent; cursor is not null; cursor = cursor.Parent)
            {
                p *= cursor._pitch;
            }

            return Math.Clamp(p, 0.01f, 16f);
        }
    }

    /// <summary>Adds a DSP effect to this group's insert chain and returns it for fluent setup.</summary>
    public TEffect AddEffect<TEffect>(TEffect effect) where TEffect : IAudioDspEffect
    {
        ArgumentNullException.ThrowIfNull(effect);
        _effects.Add(effect);
        return effect;
    }

    /// <summary>Returns true if <paramref name="ancestor"/> is this group or one of its ancestors.</summary>
    public bool IsSelfOrDescendantOf(AudioMixerGroup ancestor)
    {
        for (AudioMixerGroup? cursor = this; cursor is not null; cursor = cursor.Parent)
        {
            if (ReferenceEquals(cursor, ancestor)) return true;
        }

        return false;
    }

    internal List<AudioMixerGroup> ChildrenMutable => _children;
    internal List<AudioMixerSend> SendsMutable => _sends;
}

/// <summary>Saved parameter state for one <see cref="AudioMixerGroup"/> inside an <see cref="AudioMixerSnapshot"/>.</summary>
public sealed class AudioMixerGroupSnapshotState
{
    public float VolumeDb { get; set; }
    public float Pitch { get; set; } = 1f;
    public List<float> SendLevelsDb { get; set; } = [];
    public List<Dictionary<string, float>> EffectParameters { get; set; } = [];

    public AudioMixerGroupSnapshotState Clone() => new()
    {
        VolumeDb = VolumeDb,
        Pitch = Pitch,
        SendLevelsDb = [.. SendLevelsDb],
        EffectParameters = [.. EffectParameters.Select(d => new Dictionary<string, float>(d, StringComparer.OrdinalIgnoreCase))]
    };
}

/// <summary>
/// Named mix preset capturing volumes, pitches, sends, and DSP effect parameters across every group
/// (Unity's <c>AudioMixerSnapshot</c>). Unlocked at runtime so snapshots can also be authored or tweaked live.
/// </summary>
public sealed class AudioMixerSnapshot
{
    internal AudioMixerSnapshot(AudioMixer mixer, string name)
    {
        Mixer = mixer;
        Name = name;
    }

    public AudioMixer Mixer { get; }
    public string Name { get; set; }

    /// <summary>Captured values keyed by full group path (e.g. <c>"Master/Music"</c>).</summary>
    public Dictionary<string, AudioMixerGroupSnapshotState> GroupStates { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Captures the mixer's current group values into this snapshot.</summary>
    public void CaptureFromCurrent()
    {
        GroupStates.Clear();
        foreach (AudioMixerGroup group in Mixer.Groups)
        {
            AudioMixerGroupSnapshotState state = new()
            {
                VolumeDb = group.VolumeDb,
                Pitch = group.Pitch,
                SendLevelsDb = [.. group.Sends.Select(s => s.LevelDb)],
                EffectParameters = [.. group.Effects.Select(e => new Dictionary<string, float>(e.GetParameters(), StringComparer.OrdinalIgnoreCase))]
            };
            GroupStates[group.Path] = state;
        }
    }

    /// <summary>Records or overrides a group's fader volume inside this snapshot.</summary>
    public void SetGroupVolumeDb(AudioMixerGroup group, float volumeDb)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!GroupStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? state))
        {
            state = new AudioMixerGroupSnapshotState { Pitch = group.Pitch };
            GroupStates[group.Path] = state;
        }

        state.VolumeDb = Math.Clamp(AudioMath.Sanitize(volumeDb), AudioMath.MinDecibels, AudioMath.MaxDecibels);
    }

    /// <summary>Records or overrides an effect parameter inside this snapshot.</summary>
    public void SetEffectParameter(AudioMixerGroup group, int effectIndex, string parameterName, float value)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (effectIndex < 0) throw new ArgumentOutOfRangeException(nameof(effectIndex));

        if (!GroupStates.TryGetValue(group.Path, out AudioMixerGroupSnapshotState? state))
        {
            state = new AudioMixerGroupSnapshotState { VolumeDb = group.VolumeDb, Pitch = group.Pitch };
            GroupStates[group.Path] = state;
        }

        while (state.EffectParameters.Count <= effectIndex)
        {
            state.EffectParameters.Add(new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase));
        }

        state.EffectParameters[effectIndex][parameterName] = AudioMath.Sanitize(value);
    }

    /// <summary>Smoothly transitions the owning mixer to this snapshot over <paramref name="timeToReach"/> seconds.</summary>
    public void TransitionTo(float timeToReach) => Mixer.TransitionToSnapshot(this, timeToReach);
}
