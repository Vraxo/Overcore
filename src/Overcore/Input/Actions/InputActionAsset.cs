using System.Text.Json;
using Overcore.Utils;
using YamlDotNet.Serialization;

namespace Overcore.InputSystem;

/// <summary>
/// Versioned YAML configuration, independent of live device/action state. Load returns a fresh instance;
/// PlayerInput clones configuration so two players never share action state or binding overrides.
/// </summary>
public sealed class InputActionAsset : IDisposable
{
    public const string Extension = ".inputactions";
    public const string DragDropPayload = "INPUT_ACTIONS";
    private readonly List<InputActionMap> _maps = [];
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public string Name { get; set; } = "Controls";
    public IReadOnlyList<InputActionMap> ActionMaps => _maps;
    public List<InputControlScheme> ControlSchemes { get; } = [];

    public InputActionMap AddActionMap(string name)
    {
        if (_maps.Any(map => string.Equals(map.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Action map '{name}' already exists.", nameof(name));
        InputActionMap map = new(name);
        _maps.Add(map);
        return map;
    }

    public InputActionMap? FindActionMap(string nameOrId) => _maps.FirstOrDefault(map =>
        string.Equals(map.Name, nameOrId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(map.Id.ToString(), nameOrId, StringComparison.OrdinalIgnoreCase));

    public InputAction? FindAction(string nameOrId)
    {
        int slash = nameOrId.IndexOf('/');
        if (slash >= 0) return FindActionMap(nameOrId[..slash])?.FindAction(nameOrId[(slash + 1)..]);
        InputAction[] matches = _maps.SelectMany(map => map.Actions).Where(action =>
            string.Equals(action.Name, nameOrId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(action.Id.ToString(), nameOrId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1) throw new ArgumentException($"Action '{nameOrId}' is ambiguous. Use Map/Action.", nameof(nameOrId));
        return matches.FirstOrDefault();
    }

    public InputAction this[string nameOrId] => FindAction(nameOrId)
        ?? throw new KeyNotFoundException($"No input action '{nameOrId}' exists.");

    public void Enable(InputRuntime? runtime = null) { foreach (InputActionMap map in _maps) map.Enable(runtime); }
    public void Disable() { foreach (InputActionMap map in _maps) map.Disable(); }

    public InputActionAsset Clone()
    {
        InputActionAsset copy = new() { Id = Id, Name = Name };
        copy._maps.AddRange(_maps.Select(map => map.Clone()));
        copy.ControlSchemes.AddRange(ControlSchemes.Select(scheme => scheme.Clone()));
        return copy;
    }

    public static InputActionAsset Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using Stream stream = ProjectFiles.Open(path) ?? throw new FileNotFoundException("Input action asset not found.", path);
        using StreamReader reader = new(stream);
        return FromYaml(reader.ReadToEnd());
    }

    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string yaml = ToYaml();
        using InputActionAsset validated = FromYaml(yaml);
        string full = Path.IsPathRooted(path) ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(ProjectFiles.ProjectRoot ?? Environment.CurrentDirectory, path));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, yaml);
            File.Move(temporary, full, overwrite: true);
            AssetMeta.GetOrCreate(full);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public string ToYaml() => new SerializerBuilder().Build().Serialize(ToDocument());

    public static InputActionAsset FromYaml(string yaml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(yaml);
        AssetDocument document;
        try { document = new DeserializerBuilder().Build().Deserialize<AssetDocument>(yaml) ?? throw new FormatException("Empty input asset."); }
        catch (YamlDotNet.Core.YamlException exception) { throw new FormatException("Invalid input action YAML: " + exception.Message, exception); }
        if (document.Version != 1) throw new FormatException($"Unsupported input action asset version {document.Version}.");
        HashSet<Guid> ids = [];
        void Identity(Guid id)
        {
            if (id == Guid.Empty || !ids.Add(id)) throw new FormatException("Input assets require nonempty, globally unique IDs.");
        }
        Identity(document.Id);
        InputActionAsset asset = new() { Id = document.Id, Name = document.Name };
        try
        {
            foreach (MapDocument sourceMap in document.Maps)
            {
                Identity(sourceMap.Id);
                if (!Enum.IsDefined(sourceMap.Context)) throw new FormatException("Invalid input map context.");
                InputActionMap map = asset.AddActionMap(sourceMap.Name);
                map.Id = sourceMap.Id;
                map.Context = sourceMap.Context;
                foreach (ActionDocument source in sourceMap.Actions)
                {
                    Identity(source.Id);
                    if (!Enum.IsDefined(source.Type) || !Enum.IsDefined(source.ValueType)
                        || source.Interaction is null || !Enum.IsDefined(source.Interaction.Type)
                        || !Enum.IsDefined(source.Interaction.PressBehavior)) throw new FormatException("Invalid action or interaction type.");
                    if (!float.IsFinite(source.PressPoint) || source.PressPoint <= 0
                        || !float.IsFinite(source.ReleaseThreshold) || source.ReleaseThreshold <= 0 || source.ReleaseThreshold > 1
                        || !double.IsFinite(source.Interaction.Duration) || source.Interaction.Duration <= 0
                        || !double.IsFinite(source.Interaction.TapDelay) || source.Interaction.TapDelay <= 0
                        || source.Interaction.TapCount < 1) throw new FormatException("Invalid action thresholds or interaction timings.");
                    InputAction action = map.AddAction(source.Name, source.Type, source.ValueType);
                    action.Id = source.Id; action.PressPoint = source.PressPoint; action.ReleaseThreshold = source.ReleaseThreshold;
                    action.Interaction = source.Interaction.Clone();
                    foreach (BindingDocument bindingSource in source.Bindings)
                    {
                        Identity(bindingSource.Id);
                        if (!Enum.IsDefined(bindingSource.Composite)) throw new FormatException("Invalid composite type.");
                        InputBinding binding = new()
                        {
                            Id = bindingSource.Id, Path = ValidatePath(bindingSource.Path), Groups = bindingSource.Groups,
                            Composite = bindingSource.Composite, NormalizeComposite = bindingSource.NormalizeComposite
                        };
                        foreach (PartDocument part in bindingSource.Parts)
                        {
                            Identity(part.Id);
                            binding.Parts.Add(new() { Id = part.Id, Name = part.Name, Path = ValidatePath(part.Path) });
                        }
                        string[] requiredParts = binding.Composite switch
                        {
                            InputCompositeType.Axis => ["Positive", "Negative"],
                            InputCompositeType.Vector2 => ["Up", "Down", "Left", "Right"],
                            InputCompositeType.Modifier => ["Modifier", "Binding"],
                            _ => []
                        };
                        if (binding.Parts.Any(part => !requiredParts.Contains(part.Name, StringComparer.OrdinalIgnoreCase))
                            || requiredParts.Any(name => !binding.Parts.Any(part => string.Equals(part.Name, name, StringComparison.OrdinalIgnoreCase))))
                            throw new FormatException("A composite must contain its named parts (Axis: Positive/Negative; Vector2: Up/Down/Left/Right; Modifier: Modifier/Binding).");
                        foreach (InputProcessor processor in bindingSource.Processors)
                        {
                            if (!Enum.IsDefined(processor.Type) || !float.IsFinite(processor.X) || !float.IsFinite(processor.Y)
                                || !float.IsFinite(processor.Min) || !float.IsFinite(processor.Max)
                                || (processor.Type == InputProcessorType.DeadZone && (processor.Min < 0 || processor.Max <= processor.Min))
                                || (processor.Type == InputProcessorType.Clamp && processor.Max < processor.Min))
                                throw new FormatException("Invalid input processor parameters.");
                            binding.Processors.Add(processor.Clone());
                        }
                        action.AddBinding(binding);
                    }
                }
            }
            HashSet<string> schemes = new(StringComparer.OrdinalIgnoreCase);
            foreach (InputControlScheme scheme in document.ControlSchemes)
            {
                if (string.IsNullOrWhiteSpace(scheme.Name) || !schemes.Add(scheme.Name)
                    || string.IsNullOrWhiteSpace(scheme.BindingGroup) || scheme.RequiredDevices.Any(layout => !Enum.IsDefined(layout)))
                    throw new FormatException("Control schemes need unique names, a binding group, and valid layouts.");
                asset.ControlSchemes.Add(scheme.Clone());
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NullReferenceException)
        {
            throw new FormatException("Invalid input action asset: " + exception.Message, exception);
        }
        return asset;
    }

    private static string ValidatePath(string? path) => string.IsNullOrEmpty(path) ? "" : InputControlPath.Normalize(path);

    public string SaveBindingOverridesAsJson()
    {
        List<BindingOverride> overrides = [];
        foreach (InputAction action in _maps.SelectMany(map => map.Actions))
            foreach (InputBinding binding in action.Bindings)
            {
                if (binding.OverridePath is not null) overrides.Add(new() { Id = binding.Id, Path = binding.OverridePath });
                overrides.AddRange(binding.Parts.Where(part => part.OverridePath is not null)
                    .Select(part => new BindingOverride { Id = part.Id, Path = part.OverridePath! }));
            }
        return JsonSerializer.Serialize(new OverrideDocument { AssetId = Id, Bindings = overrides }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Unknown IDs are ignored for forward-compatible settings. Invalid input is validated before any mutation.</summary>
    public void LoadBindingOverridesFromJson(string json, bool removeExisting = true)
    {
        OverrideDocument data;
        try { data = JsonSerializer.Deserialize<OverrideDocument>(json) ?? throw new FormatException("Empty binding overrides."); }
        catch (JsonException exception) { throw new FormatException("Invalid binding override JSON.", exception); }
        if (data.Version != 1 || data.AssetId != Id || data.Bindings is null) throw new FormatException("Binding overrides belong to a different asset or version.");
        HashSet<Guid> ids = [];
        foreach (BindingOverride item in data.Bindings)
        {
            if (item is null || !ids.Add(item.Id) || item.Path is null) throw new FormatException("Invalid or duplicate binding override.");
            if (_maps.SelectMany(map => map.Actions).SelectMany(action => action.Bindings)
                .Any(binding => binding.Id == item.Id && binding.Composite != InputCompositeType.None))
                throw new FormatException("Rebind a composite part, not its root.");
            try { _ = ValidatePath(item.Path); }
            catch (ArgumentException exception) { throw new FormatException("Invalid override path.", exception); }
        }
        if (removeExisting) RemoveAllBindingOverrides();
        foreach (BindingOverride item in data.Bindings)
        {
            InputAction? action = _maps.SelectMany(map => map.Actions).FirstOrDefault(action => action.Bindings.Any(binding =>
                binding.Id == item.Id || binding.Parts.Any(part => part.Id == item.Id)));
            action?.ApplyBindingOverride(item.Id, item.Path);
        }
    }

    public void RemoveAllBindingOverrides()
    {
        foreach (InputAction action in _maps.SelectMany(map => map.Actions))
        {
            foreach (InputBinding binding in action.Bindings)
            {
                binding.OverridePath = null;
                foreach (InputBindingPart part in binding.Parts) part.OverridePath = null;
            }
            action.Reset(action.Runtime?.Time ?? 0);
            action.WaitForNeutral();
        }
    }

    private AssetDocument ToDocument() => new()
    {
        Id = Id, Name = Name, ControlSchemes = ControlSchemes.Select(scheme => scheme.Clone()).ToList(),
        Maps = _maps.Select(map => new MapDocument
        {
            Id = map.Id, Name = map.Name, Context = map.Context,
            Actions = map.Actions.Select(action => new ActionDocument
            {
                Id = action.Id, Name = action.Name, Type = action.Type, ValueType = action.ValueType,
                PressPoint = action.PressPoint, ReleaseThreshold = action.ReleaseThreshold, Interaction = action.Interaction.Clone(),
                Bindings = action.Bindings.Select(binding => new BindingDocument
                {
                    Id = binding.Id, Path = binding.Path, Groups = binding.Groups, Composite = binding.Composite,
                    NormalizeComposite = binding.NormalizeComposite,
                    Processors = binding.Processors.Select(processor => processor.Clone()).ToList(),
                    Parts = binding.Parts.Select(part => new PartDocument { Id = part.Id, Name = part.Name, Path = part.Path }).ToList()
                }).ToList()
            }).ToList()
        }).ToList()
    };

    // Explicit DTOs keep enabled state, delegates, device filters and user overrides out of authored YAML.
    public sealed class AssetDocument
    {
        public int Version { get; set; } = 1;
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "Controls";
        public List<MapDocument> Maps { get; set; } = [];
        public List<InputControlScheme> ControlSchemes { get; set; } = [];
    }
    public sealed class MapDocument
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "";
        public InputActionContext Context { get; set; }
        public List<ActionDocument> Actions { get; set; } = [];
    }
    public sealed class ActionDocument
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "";
        public InputActionType Type { get; set; }
        public InputValueType ValueType { get; set; }
        public float PressPoint { get; set; } = 0.5f;
        public float ReleaseThreshold { get; set; } = 0.75f;
        public InputInteraction Interaction { get; set; } = new();
        public List<BindingDocument> Bindings { get; set; } = [];
    }
    public sealed class BindingDocument
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Path { get; set; } = "";
        public string Groups { get; set; } = "";
        public InputCompositeType Composite { get; set; }
        public bool NormalizeComposite { get; set; } = true;
        public List<PartDocument> Parts { get; set; } = [];
        public List<InputProcessor> Processors { get; set; } = [];
    }
    public sealed class PartDocument
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
    }
    public sealed class OverrideDocument
    {
        public int Version { get; set; } = 1;
        public Guid AssetId { get; set; }
        public List<BindingOverride> Bindings { get; set; } = [];
    }
    public sealed class BindingOverride
    {
        public Guid Id { get; set; }
        public string Path { get; set; } = "";
    }
    public void Dispose() => Disable();
}
