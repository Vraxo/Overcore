using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Overcore.Audio;

/// <summary>How an <see cref="AudioRandomContainer"/> chooses its next clip.</summary>
public enum AudioRandomSelectionMode
{
    /// <summary>Uniform random selection (optionally avoiding immediate repeat).</summary>
    Random,

    /// <summary>Fisher-Yates shuffled bag that plays every enabled clip once before reshuffling.</summary>
    ShuffleNoRepeat,

    /// <summary>Plays enabled clips in list order, wrapping around to the first.</summary>
    Sequential,

    /// <summary>Random selection weighted by each entry's <see cref="AudioRandomEntry.Weight"/>.</summary>
    WeightedRandom
}

/// <summary>Whether an <see cref="AudioRandomContainer"/> fires only on <c>Play()</c> or re-triggers automatically.</summary>
public enum AudioRandomTriggerMode
{
    Manual,
    Automatic
}

/// <summary>One candidate clip inside an <see cref="AudioRandomContainer"/>.</summary>
public sealed class AudioRandomEntry
{
    public string ClipPath { get; set; } = string.Empty;

    [HideInInspector]
    public AudioClip? Clip { get; set; }

    public float Weight { get; set; } = 1f;
    public float VolumeOffsetDb { get; set; }
    public float PitchOffsetSemitones { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>Resolved clip + randomized volume/pitch returned by <see cref="AudioRandomContainer.TryPick"/>.</summary>
public readonly record struct AudioRandomPick(
    AudioClip? Clip,
    string ClipPath,
    float VolumeLinear,
    float PitchRatio,
    int EntryIndex);

/// <summary>
/// First-class clip pool with weighted/shuffle-no-repeat selection, volume &amp; pitch jitter,
/// cooldown throttling, polyphony caps, and optional automatic ambient re-triggering
/// (reversing Unity 6's <c>AudioRandomContainer</c> with deterministic seeding support).
/// </summary>
[CreateAssetMenu("Audio/Audio Random Container", "NewAudioRandomContainer", 1)]
public sealed class AudioRandomContainer : ScriptableObject
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly List<AudioRandomEntry> _entries = [];
    private readonly List<int> _shuffleBag = [];
    private Random? _rng;
    private int _lastPickedIndex = -1;
    private int _sequentialCursor;
    private double _lastTriggerTime = double.NegativeInfinity;
    private int _seed;

    public AudioRandomContainer()
    {
        Name = "NewAudioRandomContainer";
    }

    public AudioRandomSelectionMode SelectionMode { get; set; } = AudioRandomSelectionMode.ShuffleNoRepeat;
    public AudioRandomTriggerMode TriggerMode { get; set; } = AudioRandomTriggerMode.Manual;

    [Range(-80f, 12f, 0.1f)]
    public float VolumeDb { get; set; }

    [Range(-24f, 0f, 0.1f)]
    public float VolumeJitterMinDb { get; set; }

    [Range(0f, 24f, 0.1f)]
    public float VolumeJitterMaxDb { get; set; }

    [Range(-24f, 24f, 0.1f)]
    public float PitchSemitones { get; set; }

    [Range(-24f, 0f, 0.1f)]
    public float PitchJitterMinSemitones { get; set; }

    [Range(0f, 24f, 0.1f)]
    public float PitchJitterMaxSemitones { get; set; }

    /// <summary>Minimum seconds required between consecutive triggers (<c>0</c> disables cooldown).</summary>
    [Range(0f, 60f, 0.01f)]
    public float CooldownSeconds { get; set; }

    /// <summary>Maximum concurrent voices spawned by this container (<c>0</c> = unlimited).</summary>
    [Range(0, 64, 1)]
    public int MaxActiveVoices { get; set; }

    /// <summary>Base interval between automatic ambient triggers when <see cref="TriggerMode"/> is <c>Automatic</c>.</summary>
    [Range(0.05f, 120f, 0.05f)]
    public float AutoTriggerIntervalSeconds { get; set; } = 2.0f;

    /// <summary>Random +/- jitter added to <see cref="AutoTriggerIntervalSeconds"/>.</summary>
    [Range(0f, 60f, 0.05f)]
    public float AutoTriggerJitterSeconds { get; set; } = 0.5f;

    /// <summary>Avoids playing the exact same entry twice in a row when at least two entries are enabled.</summary>
    public bool AvoidImmediateRepeat { get; set; } = true;

    /// <summary>Non-zero seed enables deterministic repeatable picks (useful for automated tests &amp; replays).</summary>
    public int Seed
    {
        get => _seed;
        set
        {
            if (_seed == value) return;
            _seed = value;
            _rng = value == 0 ? null : new Random(value);
        }
    }

    /// <summary>Live list of entries managed by this container.</summary>
    [HideInInspector]
    public IList<AudioRandomEntry> Entries => _entries;

    /// <summary>YAML representation of <see cref="Entries"/> persisted automatically in <c>.asset</c> files.</summary>
    public string EntriesYaml
    {
        get
        {
            if (_entries.Count == 0) return string.Empty;
            List<EntryDocument> docs =
            [
                .. _entries.Select(e => new EntryDocument
                {
                    ClipPath = e.ClipPath,
                    Weight = e.Weight,
                    VolumeOffsetDb = e.VolumeOffsetDb,
                    PitchOffsetSemitones = e.PitchOffsetSemitones,
                    Enabled = e.Enabled
                })
            ];
            return Serializer.Serialize(docs);
        }
        set
        {
            _entries.Clear();
            ResetSequence();
            if (string.IsNullOrWhiteSpace(value)) return;
            List<EntryDocument>? docs = Deserializer.Deserialize<List<EntryDocument>>(value);
            if (docs is null) return;
            foreach (EntryDocument d in docs)
            {
                _entries.Add(new AudioRandomEntry
                {
                    ClipPath = d.ClipPath ?? string.Empty,
                    Weight = MathF.Max(0f, AudioMath.Sanitize(d.Weight, 1f)),
                    VolumeOffsetDb = AudioMath.Sanitize(d.VolumeOffsetDb),
                    PitchOffsetSemitones = AudioMath.Sanitize(d.PitchOffsetSemitones),
                    Enabled = d.Enabled
                });
            }
        }
    }

    /// <summary>Adds an entry with an in-memory <see cref="AudioClip"/> and optional weight/offsets.</summary>
    public AudioRandomEntry AddClip(
        AudioClip clip,
        float weight = 1f,
        float volumeOffsetDb = 0f,
        float pitchOffsetSemitones = 0f)
    {
        ArgumentNullException.ThrowIfNull(clip);
        AudioRandomEntry entry = new()
        {
            Clip = clip,
            ClipPath = clip.SourcePath,
            Weight = MathF.Max(0f, weight),
            VolumeOffsetDb = volumeOffsetDb,
            PitchOffsetSemitones = pitchOffsetSemitones,
            Enabled = true
        };
        _entries.Add(entry);
        _shuffleBag.Clear();
        return entry;
    }

    /// <summary>Adds an entry referenced by project-relative clip path.</summary>
    public AudioRandomEntry AddClipPath(
        string clipPath,
        float weight = 1f,
        float volumeOffsetDb = 0f,
        float pitchOffsetSemitones = 0f)
    {
        AudioRandomEntry entry = new()
        {
            ClipPath = clipPath ?? string.Empty,
            Weight = MathF.Max(0f, weight),
            VolumeOffsetDb = volumeOffsetDb,
            PitchOffsetSemitones = pitchOffsetSemitones,
            Enabled = true
        };
        _entries.Add(entry);
        _shuffleBag.Clear();
        return entry;
    }

    /// <summary>Resets shuffle history, sequential cursor, RNG seed sequence, and cooldown timer.</summary>
    public void ResetSequence()
    {
        _shuffleBag.Clear();
        _lastPickedIndex = -1;
        _sequentialCursor = 0;
        _lastTriggerTime = double.NegativeInfinity;
        _rng = _seed == 0 ? null : new Random(_seed);
    }

    /// <summary>Computes the next randomized interval in seconds for <see cref="AudioRandomTriggerMode.Automatic"/>.</summary>
    public float NextAutoTriggerDelay()
    {
        float baseDelay = MathF.Max(0.01f, AudioMath.Sanitize(AutoTriggerIntervalSeconds, 2f));
        float jitter = MathF.Max(0f, AudioMath.Sanitize(AutoTriggerJitterSeconds));
        if (jitter <= 1.0e-5f) return baseDelay;

        Random rng = GetRng();
        float delta = ((float)rng.NextDouble() * 2f - 1f) * jitter;
        return MathF.Max(0.01f, baseDelay + delta);
    }

    /// <summary>
    /// Attempts to pick the next clip honoring cooldown and polyphony limits.
    /// Returns <c>false</c> when suppressed by cooldown, voice limit, or when no enabled entries exist.
    /// </summary>
    public bool TryPick(
        double currentTimeSeconds,
        int currentActiveVoices,
        out AudioRandomPick pick,
        Func<string, AudioClip?>? clipResolver = null)
    {
        pick = default;

        if (MaxActiveVoices > 0 && currentActiveVoices >= MaxActiveVoices)
        {
            return false;
        }

        if (CooldownSeconds > 0f &&
            double.IsFinite(_lastTriggerTime) &&
            (currentTimeSeconds - _lastTriggerTime) < CooldownSeconds)
        {
            return false;
        }

        List<int> enabledIndices = [];
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Enabled && (_entries[i].Clip is not null || !string.IsNullOrWhiteSpace(_entries[i].ClipPath)))
            {
                enabledIndices.Add(i);
            }
        }

        if (enabledIndices.Count == 0)
        {
            return false;
        }

        int chosen = SelectIndex(enabledIndices);
        AudioRandomEntry entry = _entries[chosen];
        AudioClip? clip = entry.Clip;
        if (clip is null && !string.IsNullOrWhiteSpace(entry.ClipPath) && clipResolver is not null)
        {
            clip = clipResolver(entry.ClipPath);
            entry.Clip = clip;
        }

        Random rng = GetRng();
        float volMin = MathF.Min(VolumeJitterMinDb, VolumeJitterMaxDb);
        float volMax = MathF.Max(VolumeJitterMinDb, VolumeJitterMaxDb);
        float volJitter = volMin + ((volMax - volMin) * (float)rng.NextDouble());
        float totalDb = VolumeDb + entry.VolumeOffsetDb + volJitter;

        float pitchMin = MathF.Min(PitchJitterMinSemitones, PitchJitterMaxSemitones);
        float pitchMax = MathF.Max(PitchJitterMinSemitones, PitchJitterMaxSemitones);
        float pitchJitter = pitchMin + ((pitchMax - pitchMin) * (float)rng.NextDouble());
        float totalSemi = PitchSemitones + entry.PitchOffsetSemitones + pitchJitter;

        _lastPickedIndex = chosen;
        _lastTriggerTime = currentTimeSeconds;

        pick = new AudioRandomPick(
            Clip: clip,
            ClipPath: entry.ClipPath,
            VolumeLinear: AudioMath.DecibelsToLinear(totalDb),
            PitchRatio: AudioMath.SemitonesToPitchRatio(totalSemi),
            EntryIndex: chosen);
        return true;
    }

    private int SelectIndex(List<int> enabled)
    {
        if (enabled.Count == 1)
        {
            return enabled[0];
        }

        Random rng = GetRng();
        switch (SelectionMode)
        {
            case AudioRandomSelectionMode.Sequential:
            {
                int idx = enabled[_sequentialCursor % enabled.Count];
                _sequentialCursor = (_sequentialCursor + 1) % enabled.Count;
                return idx;
            }

            case AudioRandomSelectionMode.ShuffleNoRepeat:
            {
                if (_shuffleBag.Count == 0 || !_shuffleBag.TrueForAll(enabled.Contains))
                {
                    _shuffleBag.Clear();
                    _shuffleBag.AddRange(enabled);
                    // Fisher-Yates shuffle.
                    for (int i = _shuffleBag.Count - 1; i > 0; i--)
                    {
                        int j = rng.Next(i + 1);
                        (_shuffleBag[i], _shuffleBag[j]) = (_shuffleBag[j], _shuffleBag[i]);
                    }

                    // Avoid repeating the last clip from the previous bag on the first pull of the new bag.
                    if (AvoidImmediateRepeat && _shuffleBag.Count > 1 && _shuffleBag[^1] == _lastPickedIndex)
                    {
                        int swapIdx = rng.Next(_shuffleBag.Count - 1);
                        (_shuffleBag[^1], _shuffleBag[swapIdx]) = (_shuffleBag[swapIdx], _shuffleBag[^1]);
                    }
                }

                int picked = _shuffleBag[^1];
                _shuffleBag.RemoveAt(_shuffleBag.Count - 1);
                return picked;
            }

            case AudioRandomSelectionMode.WeightedRandom:
            {
                double totalWeight = 0d;
                foreach (int idx in enabled)
                {
                    if (AvoidImmediateRepeat && idx == _lastPickedIndex) continue;
                    totalWeight += Math.Max(0.0, _entries[idx].Weight);
                }

                if (totalWeight <= 1.0e-9)
                {
                    // Fall back to uniform non-repeating if all weights were zero.
                    return PickUniform(enabled, rng);
                }

                double roll = rng.NextDouble() * totalWeight;
                double acc = 0d;
                int lastValid = enabled[0];
                foreach (int idx in enabled)
                {
                    if (AvoidImmediateRepeat && idx == _lastPickedIndex) continue;
                    double w = Math.Max(0.0, _entries[idx].Weight);
                    if (w <= 0d) continue;
                    lastValid = idx;
                    acc += w;
                    if (roll <= acc) return idx;
                }

                return lastValid;
            }

            default:
                return PickUniform(enabled, rng);
        }
    }

    private int PickUniform(List<int> enabled, Random rng)
    {
        if (!AvoidImmediateRepeat || enabled.Count <= 1 || !enabled.Contains(_lastPickedIndex))
        {
            return enabled[rng.Next(enabled.Count)];
        }

        int raw = rng.Next(enabled.Count - 1);
        foreach (int idx in enabled)
        {
            if (idx == _lastPickedIndex) continue;
            if (raw == 0) return idx;
            raw--;
        }

        return enabled[0];
    }

    private Random GetRng()
    {
        if (_rng is not null) return _rng;
        _rng = _seed == 0 ? Random.Shared : new Random(_seed);
        return _rng;
    }

    private sealed class EntryDocument
    {
        public string? ClipPath { get; set; }
        public float Weight { get; set; } = 1f;
        public float VolumeOffsetDb { get; set; }
        public float PitchOffsetSemitones { get; set; }
        public bool Enabled { get; set; } = true;
    }
}
