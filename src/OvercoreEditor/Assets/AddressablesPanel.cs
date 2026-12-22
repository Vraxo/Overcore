using Overcore.Addressables;
using Overcore.Core.Logging;
using ImGuiNET;

namespace OvercoreEditor.Assets;

/// <summary>
/// Editor window for <c>.addressables.yaml</c>: author addresses, labels and bundle groups,
/// inspect the static dependency graph, build split bundles, and watch live handle ref counts.
/// </summary>
public sealed class AddressablesPanel
{
    private readonly Editor _editor;
    private bool _visible;
    private string _newAddress = string.Empty;
    private string _newPath = string.Empty;
    private string _newGroup = "Default";
    private string _newLabels = string.Empty;
    private string _selectedAsset = string.Empty;
    private AddressablesConfig? _config;
    private AssetDependencyGraph? _graph;
    private string? _graphRoot;
    private string _status = string.Empty;

    public AddressablesPanel(Editor editor)
    {
        _editor = editor;
    }

    public void Show()
    {
        _visible = true;
        Reload();
    }

    public void Draw()
    {
        if (!_visible)
        {
            return;
        }

        ImGui.SetNextWindowSize(new System.Numerics.Vector2(760, 520), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Addressables", ref _visible))
        {
            ImGui.End();
            return;
        }

        string? root = _editor.ProjectManager.CurrentProject?.RootPath;
        if (string.IsNullOrEmpty(root))
        {
            ImGui.Text("No project loaded.");
            ImGui.End();
            return;
        }

        if (_graph is null || !string.Equals(_graphRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            Reload();
        }

        if (ImGui.Button("Refresh"))
        {
            Reload();
        }

        ImGui.SameLine();
        if (ImGui.Button("Save .addressables.yaml"))
        {
            Save(root);
        }

        ImGui.SameLine();
        if (ImGui.Button("Build Split Bundles"))
        {
            BuildBundles(root);
        }

        if (!string.IsNullOrEmpty(_status))
        {
            ImGui.TextWrapped(_status);
        }

        ImGui.Separator();

        DrawAddresses(root);
        ImGui.Separator();
        DrawDependencies(root);
        ImGui.Separator();
        DrawRuntimeHandles();

        ImGui.End();
    }

    private void Reload()
    {
        string? root = _editor.ProjectManager.CurrentProject?.RootPath;
        if (string.IsNullOrEmpty(root))
        {
            return;
        }

        _config = AddressablesConfig.TryLoad(root) ?? new AddressablesConfig();
        _graphRoot = root;
        try
        {
            _graph = AssetDependencyGraph.Build(root);
        }
        catch (Exception exception)
        {
            _graph = null;
            _status = $"Dependency scan failed: {exception.Message}";
        }
    }

    private void Save(string root)
    {
        try
        {
            (_config ??= new AddressablesConfig()).Save(Path.Combine(root, AddressablesConfig.FileName));
            _status = "Saved .addressables.yaml";
        }
        catch (Exception exception)
        {
            Logger.Error($"[Addressables] Save failed: {exception.Message}");
            _status = $"Save failed: {exception.Message}";
        }
    }

    private void BuildBundles(string root)
    {
        try
        {
            BundleBuildResult result = AddressablesBuilder.Build(new BundleBuildOptions
            {
                ProjectRoot = root,
                OutputDirectory = Path.Combine(root, "Build", "Addressables")
            });

            _status = $"Built {result.BundleCount} bundles for {result.AssetCount} assets ({result.Warnings.Count} warnings).";
        }
        catch (Exception exception)
        {
            Logger.Error($"[Addressables] Build failed: {exception.Message}");
            _status = $"Build failed: {exception.Message}";
        }
    }

    private void DrawAddresses(string root)
    {
        if (ImGui.CollapsingHeader("Addresses", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.InputText("Address", ref _newAddress, 256);
            ImGui.InputText("Asset Path", ref _newPath, 512);
            ImGui.InputText("Group", ref _newGroup, 128);
            ImGui.InputText("Labels (comma-separated)", ref _newLabels, 256);

            if (ImGui.Button("Add Address"))
            {
                AddAddress(root);
            }

            foreach (AddressGroup group in _config?.Groups ?? [])
            {
                for (int index = 0; index < group.Entries.Count; index++)
                {
                    AddressEntry entry = group.Entries[index];
                    ImGui.PushID($"{group.Name}:{index}");
                    ImGui.Text($"{entry.Address}  ->  {entry.Path}  [{group.Name}]");
                    ImGui.SameLine();
                    if (ImGui.Button("Remove"))
                    {
                        group.Entries.RemoveAt(index);
                        index--;
                    }

                    ImGui.PopID();
                }
            }

            ImGui.TextDisabled("Any asset is also addressable by its project-relative path without an entry here.");
        }
    }

    private void AddAddress(string root)
    {
        string address = _newAddress.Trim();
        string path = AddressCatalog.NormalizePath(_newPath.Trim());
        if (address.Length == 0 || path.Length == 0)
        {
            _status = "An address and asset path are both required.";
            return;
        }

        string full = Path.Combine(root, path);
        if (!File.Exists(full))
        {
            _status = $"Asset not found: {path}";
            return;
        }

        _config ??= new AddressablesConfig();
        string groupName = _newGroup.Trim().Length > 0 ? _newGroup.Trim() : "Default";
        AddressGroup? group = _config.Groups.FirstOrDefault(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));
        if (group is null)
        {
            group = new AddressGroup { Name = groupName };
            _config.Groups.Add(group);
        }

        List<string> labels = _newLabels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        string? guid = Overcore.Utils.AssetMeta.TryGet(full, out string found) ? found : null;

        group.Entries.RemoveAll(e => string.Equals(e.Address, address, StringComparison.OrdinalIgnoreCase)
            || string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        group.Entries.Add(new AddressEntry
        {
            Address = address,
            Path = path,
            Guid = guid,
            Group = groupName,
            Labels = labels
        });

        _status = $"Added '{address}' (save to persist).";
        _newAddress = string.Empty;
        _newPath = string.Empty;
        _newLabels = string.Empty;
    }

    private void DrawDependencies(string root)
    {
        if (!ImGui.CollapsingHeader("Dependency Graph"))
        {
            return;
        }

        ImGui.InputText("Asset Path", ref _selectedAsset, 512);
        string normalized = AddressCatalog.NormalizePath(_selectedAsset.Trim());
        if (_graph is null || normalized.Length == 0
            || !_graph.Paths.Any(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            ImGui.TextDisabled("Enter a project-relative asset path to inspect its dependencies.");
        }
        else
        {
            ImGui.Text($"Direct dependencies ({_graph.GetDependencies(normalized).Count}):");
            foreach (string dependency in _graph.GetDependencies(normalized))
            {
                ImGui.Text($"  - {dependency}");
            }

            IReadOnlyList<string> closure = _graph.GetClosure([normalized]);
            ImGui.Text($"Transitive closure: {closure.Count} assets");
        }

        if (_graph is { Warnings.Count: > 0 })
        {
            ImGui.TextWrapped($"Warnings ({_graph.Warnings.Count}): {_graph.Warnings[0]}");
        }
    }

    private void DrawRuntimeHandles()
    {
        if (!ImGui.CollapsingHeader("Live Handles & Bundles"))
        {
            return;
        }

        AssetService? service = _editor.AssetService;
        IReadOnlyList<string> active = service?.ActiveHandleKeys ?? [];
        ImGui.Text($"Active handles: {active.Count}");
        foreach (string key in active)
        {
            ImGui.Text($"  - {key}");
        }

        IReadOnlyDictionary<string, int> bundles = service?.LoadedBundleRefCounts ?? new Dictionary<string, int>();
        ImGui.Text($"Loaded bundles: {bundles.Count}");
        foreach ((string name, int refs) in bundles)
        {
            ImGui.Text($"  - {name} (refs: {refs})");
        }
    }
}
