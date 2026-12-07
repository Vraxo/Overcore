using Overcore.Core.Logging;
using Overcore.Utils;
using System.Collections.Concurrent;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Overcore.Audio;

/// <summary>
/// Versioned YAML serializer and shared cache for standalone <c>.mixer</c> assets (and the embedded
/// graph payload of <see cref="AudioMixer"/> <c>.asset</c> files), with <c>.meta</c> GUID sidecars.
/// </summary>
public static class AudioMixerAsset
{
    public const string Extension = ".mixer";
    public const string DragDropPayload = "ASSET_PATH_AUDIO_MIXER";
    public const int FormatVersion = 1;

    private static readonly ConcurrentDictionary<string, AudioMixer> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    /// <summary>Writes <paramref name="mixer"/> as a versioned <c>.mixer</c> YAML file and stamps its <c>.meta</c> GUID.</summary>
    public static void Save(AudioMixer mixer, string filePath)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string yaml = SerializeToYaml(mixer);
        File.WriteAllText(filePath, yaml);
        string guid = AssetMeta.GetOrCreate(filePath);
        mixer.AssetGuid = guid;
        mixer.AssetPath = filePath.Replace('\\', '/');
        Cache[NormalizeKey(filePath)] = mixer;
    }

    /// <summary>Loads an <see cref="AudioMixer"/> from a <c>.mixer</c> or <c>.asset</c> file path via <see cref="ProjectFiles"/>.</summary>
    public static AudioMixer? Load(string path, bool useCache = true)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string key = NormalizeKey(path);
        if (useCache && Cache.TryGetValue(key, out AudioMixer? cached))
        {
            return cached;
        }

        if (path.EndsWith(Core.ScriptableObjectAsset.Extension, StringComparison.OrdinalIgnoreCase))
        {
            Core.ScriptableObjectAsset handle = Core.ScriptableObjectAsset.FromPath(path);
            AudioMixer? fromAsset = handle.Load() as AudioMixer;
            if (fromAsset is not null && useCache)
            {
                Cache[key] = fromAsset;
            }

            return fromAsset;
        }

        using Stream? stream = ProjectFiles.Open(path);
        if (stream is null)
        {
            return null;
        }

        using StreamReader reader = new(stream);
        string yaml = reader.ReadToEnd();
        AudioMixer mixer = LoadFromYaml(yaml, Path.GetFileNameWithoutExtension(path));

        string? diskPath = ProjectFiles.Find(path);
        if (!string.IsNullOrWhiteSpace(diskPath) && File.Exists(diskPath))
        {
            mixer.AssetGuid = AssetMeta.GetOrCreate(diskPath);
        }

        mixer.AssetPath = path.Replace('\\', '/');
        if (useCache)
        {
            Cache[key] = mixer;
        }

        return mixer;
    }

    /// <summary>Clears cached mixer instances (used on project switch or test teardown).</summary>
    public static void ClearCache() => Cache.Clear();

    /// <summary>Serializes an <see cref="AudioMixer"/> graph to human-readable YAML.</summary>
    public static string SerializeToYaml(AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);

        MixerDocument doc = new()
        {
            Version = FormatVersion,
            Name = mixer.Name,
            CurrentSnapshot = mixer.CurrentSnapshot?.Name,
            Groups =
            [
                .. mixer.Groups.Select(g => new GroupDocument
                {
                    Name = g.Name,
                    ParentPath = g.Parent?.Path,
                    VolumeDb = g.VolumeDb,
                    Pitch = g.Pitch,
                    Mute = g.Mute,
                    Solo = g.Solo,
                    BypassEffects = g.BypassEffects,
                    DuckSource = string.IsNullOrEmpty(g.DuckSourceGroupPath) ? null : g.DuckSourceGroupPath,
                    Sends = g.Sends.Count == 0
                        ? null
                        : [.. g.Sends.Select(s => new SendDocument
                        {
                            Target = s.TargetGroupPath,
                            LevelDb = s.LevelDb,
                            PreFader = s.PreFader
                        })],
                    Effects = g.Effects.Count == 0
                        ? null
                        : [.. g.Effects.Select(e => new EffectDocument
                        {
                            Type = e.TypeName,
                            Name = e.Name,
                            Bypass = e.Bypass,
                            Parameters = new Dictionary<string, float>(e.GetParameters(), StringComparer.OrdinalIgnoreCase)
                        })]
                })
            ],
            Snapshots = mixer.Snapshots.Count == 0
                ? null
                : [.. mixer.Snapshots.Select(s => new SnapshotDocument
                {
                    Name = s.Name,
                    Groups = s.GroupStates.ToDictionary(
                        kvp => kvp.Key,
                        kvp => new GroupStateDocument
                        {
                            VolumeDb = kvp.Value.VolumeDb,
                            Pitch = kvp.Value.Pitch,
                            SendLevelsDb = kvp.Value.SendLevelsDb.Count == 0 ? null : [.. kvp.Value.SendLevelsDb],
                            EffectParameters = kvp.Value.EffectParameters.Count == 0
                                ? null
                                : [.. kvp.Value.EffectParameters.Select(d => new Dictionary<string, float>(d, StringComparer.OrdinalIgnoreCase))]
                        },
                        StringComparer.OrdinalIgnoreCase)
                })],
            ExposedParameters = mixer.ExposedParameters.Count == 0
                ? null
                : [.. mixer.ExposedParameters.Values.Select(p => new ExposedParameterDocument
                {
                    Name = p.Name,
                    GroupPath = p.GroupPath,
                    Kind = p.Kind.ToString(),
                    TargetIndex = p.TargetIndex,
                    ParameterName = string.IsNullOrEmpty(p.ParameterName) ? null : p.ParameterName
                })]
        };

        return Serializer.Serialize(doc);
    }

    /// <summary>Creates a new <see cref="AudioMixer"/> from YAML text.</summary>
    public static AudioMixer LoadFromYaml(string yaml, string fallbackName = "AudioMixer")
    {
        AudioMixer mixer = new() { Name = fallbackName };
        ApplyYamlTo(mixer, yaml);
        return mixer;
    }

    /// <summary>Replaces <paramref name="mixer"/>'s entire bus/effect/snapshot graph from YAML text.</summary>
    public static void ApplyYamlTo(AudioMixer mixer, string yaml)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return;
        }

        MixerDocument? doc = Deserializer.Deserialize<MixerDocument>(yaml);
        if (doc is null)
        {
            return;
        }

        mixer.ResetForDeserialization();
        if (!string.IsNullOrWhiteSpace(doc.Name))
        {
            mixer.Name = doc.Name.Trim();
        }

        List<GroupDocument> groupDocs = doc.Groups ?? [];
        List<(AudioMixerGroup Group, GroupDocument Doc)> created = [];

        // Pass 1: apply Master first, then iteratively resolve child groups regardless of YAML ordering.
        GroupDocument? masterDoc = groupDocs.FirstOrDefault(g =>
            string.IsNullOrEmpty(g.ParentPath) &&
            string.Equals(g.Name, AudioMixer.MasterGroupName, StringComparison.OrdinalIgnoreCase));
        if (masterDoc is not null)
        {
            ApplyGroupProperties(mixer.MasterGroup, masterDoc);
            created.Add((mixer.MasterGroup, masterDoc));
        }

        List<GroupDocument> pending = groupDocs.Where(g => !ReferenceEquals(g, masterDoc)).ToList();
        bool progressed = true;
        while (pending.Count > 0 && progressed)
        {
            progressed = false;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                GroupDocument gd = pending[i];
                if (string.IsNullOrWhiteSpace(gd.Name))
                {
                    pending.RemoveAt(i);
                    continue;
                }

                AudioMixerGroup? parent = string.IsNullOrWhiteSpace(gd.ParentPath)
                    ? mixer.MasterGroup
                    : mixer.FindGroup(gd.ParentPath);
                if (parent is null) continue;

                AudioMixerGroup group = mixer.CreateGroup(gd.Name, parent);
                ApplyGroupProperties(group, gd);
                created.Add((group, gd));
                pending.RemoveAt(i);
                progressed = true;
            }
        }

        // Any orphaned group (missing parent path) attaches directly under Master rather than vanishing silently.
        foreach (GroupDocument orphan in pending)
        {
            if (string.IsNullOrWhiteSpace(orphan.Name)) continue;
            Logger.Warning($"[AudioMixerAsset] Group '{orphan.Name}' parent '{orphan.ParentPath}' not found; attaching to Master.");
            AudioMixerGroup group = mixer.CreateGroup(orphan.Name, mixer.MasterGroup);
            ApplyGroupProperties(group, orphan);
            created.Add((group, orphan));
        }

        // Pass 2: wire sends and sidechain ducking now that all target groups exist.
        foreach ((AudioMixerGroup group, GroupDocument gd) in created)
        {
            if (gd.Sends is not null)
            {
                foreach (SendDocument sd in gd.Sends)
                {
                    AudioMixerGroup? target = mixer.FindGroup(sd.Target);
                    if (target is null)
                    {
                        Logger.Warning($"[AudioMixerAsset] Send target '{sd.Target}' on group '{group.Path}' not found.");
                        continue;
                    }

                    try
                    {
                        mixer.AddSend(group, target, sd.LevelDb, sd.PreFader);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Logger.Warning($"[AudioMixerAsset] Skipped cyclic send: {ex.Message}");
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(gd.DuckSource))
            {
                AudioMixerGroup? key = mixer.FindGroup(gd.DuckSource);
                if (key is not null)
                {
                    try
                    {
                        mixer.SetDuckSource(group, key);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Logger.Warning($"[AudioMixerAsset] Skipped cyclic duck route: {ex.Message}");
                    }
                }
            }
        }

        // Pass 3: snapshots.
        if (doc.Snapshots is not null)
        {
            foreach (SnapshotDocument sd in doc.Snapshots)
            {
                if (string.IsNullOrWhiteSpace(sd.Name)) continue;
                AudioMixerSnapshot snap = mixer.CreateSnapshot(sd.Name, captureCurrent: false);
                if (sd.Groups is null) continue;
                foreach ((string path, GroupStateDocument gs) in sd.Groups)
                {
                    snap.GroupStates[path] = new AudioMixerGroupSnapshotState
                    {
                        VolumeDb = gs.VolumeDb,
                        Pitch = gs.Pitch <= 0f ? 1f : gs.Pitch,
                        SendLevelsDb = gs.SendLevelsDb is null ? [] : [.. gs.SendLevelsDb],
                        EffectParameters = gs.EffectParameters is null
                            ? []
                            : [.. gs.EffectParameters.Select(d => new Dictionary<string, float>(d, StringComparer.OrdinalIgnoreCase))]
                    };
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(doc.CurrentSnapshot) &&
            mixer.FindSnapshot(doc.CurrentSnapshot) is { } current)
        {
            mixer.SetCurrentSnapshotReference(current);
        }

        // Pass 4: exposed parameters.
        if (doc.ExposedParameters is not null)
        {
            foreach (ExposedParameterDocument ep in doc.ExposedParameters)
            {
                if (string.IsNullOrWhiteSpace(ep.Name) || string.IsNullOrWhiteSpace(ep.GroupPath)) continue;
                AudioMixerGroup? target = mixer.FindGroup(ep.GroupPath);
                if (target is null) continue;
                if (!Enum.TryParse(ep.Kind, ignoreCase: true, out AudioMixerParameterKind kind)) continue;
                mixer.ExposeParameter(ep.Name, target, kind, ep.TargetIndex, ep.ParameterName ?? string.Empty);
            }
        }

        mixer.MarkTopologyDirty();
    }

    private static void ApplyGroupProperties(AudioMixerGroup group, GroupDocument doc)
    {
        group.VolumeDb = doc.VolumeDb;
        group.Pitch = doc.Pitch <= 0f ? 1f : doc.Pitch;
        group.Mute = doc.Mute;
        group.Solo = doc.Solo;
        group.BypassEffects = doc.BypassEffects;

        if (doc.Effects is null) return;
        foreach (EffectDocument ed in doc.Effects)
        {
            if (string.IsNullOrWhiteSpace(ed.Type)) continue;
            IAudioDspEffect? effect = AudioDspEffectFactory.Create(ed.Type);
            if (effect is null)
            {
                Logger.Warning($"[AudioMixerAsset] Unknown DSP effect type '{ed.Type}' on group '{group.Path}'.");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(ed.Name))
            {
                effect.Name = ed.Name;
            }

            effect.Bypass = ed.Bypass;
            if (ed.Parameters is not null)
            {
                foreach ((string pName, float pVal) in ed.Parameters)
                {
                    effect.TrySetParameter(pName, pVal);
                }
            }

            group.Effects.Add(effect);
        }
    }

    private static string NormalizeKey(string path) => path.Trim().Replace('\\', '/');

    private sealed class MixerDocument
    {
        public int Version { get; set; } = FormatVersion;
        public string? Name { get; set; }
        public string? CurrentSnapshot { get; set; }
        public List<GroupDocument>? Groups { get; set; }
        public List<SnapshotDocument>? Snapshots { get; set; }
        public List<ExposedParameterDocument>? ExposedParameters { get; set; }
    }

    private sealed class GroupDocument
    {
        public string? Name { get; set; }
        public string? ParentPath { get; set; }
        public float VolumeDb { get; set; }
        public float Pitch { get; set; } = 1f;
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        public bool BypassEffects { get; set; }
        public string? DuckSource { get; set; }
        public List<SendDocument>? Sends { get; set; }
        public List<EffectDocument>? Effects { get; set; }
    }

    private sealed class SendDocument
    {
        public string Target { get; set; } = string.Empty;
        public float LevelDb { get; set; }
        public bool PreFader { get; set; }
    }

    private sealed class EffectDocument
    {
        public string? Type { get; set; }
        public string? Name { get; set; }
        public bool Bypass { get; set; }
        public Dictionary<string, float>? Parameters { get; set; }
    }

    private sealed class SnapshotDocument
    {
        public string? Name { get; set; }
        public Dictionary<string, GroupStateDocument>? Groups { get; set; }
    }

    private sealed class GroupStateDocument
    {
        public float VolumeDb { get; set; }
        public float Pitch { get; set; } = 1f;
        public List<float>? SendLevelsDb { get; set; }
        public List<Dictionary<string, float>>? EffectParameters { get; set; }
    }

    private sealed class ExposedParameterDocument
    {
        public string? Name { get; set; }
        public string? GroupPath { get; set; }
        public string? Kind { get; set; }
        public int TargetIndex { get; set; }
        public string? ParameterName { get; set; }
    }
}
