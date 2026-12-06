using ImGuiNET;
using Overcore.InputSystem;
using System.Numerics;

namespace OvercoreEditor.UI;

/// <summary>Validated YAML authoring and live input inspection. File saves are explicit, separate from scene Undo.</summary>
internal sealed class InputActionsPanel
{
    private bool _open;
    private string? _path;
    private string? _projectRoot;
    private string _original = "";
    private string _draft = "";
    private string _status = "";

    public void ShowDebugger() => _open = true;
    public void Open(string projectRoot, string path)
    {
        try
        {
            if (_path is not null && _draft != _original)
            {
                _status = "Save or Reload the current draft before opening another input asset.";
                _open = true;
                return;
            }
            _original = _draft = InputActionAssetFile.Read(projectRoot, path);
            _projectRoot = projectRoot;
            _path = path; _status = ""; _open = true;
        }
        catch (Exception exception) { _status = exception.Message; _open = true; }
    }

    public void Draw(string projectRoot)
    {
        if (!_open) return;
        ImGui.SetNextWindowSize(new Vector2(850, 700), ImGuiCond.FirstUseEver);
        // Closing hides rather than discards a dirty draft; opening the tool again restores it.
        if (ImGui.Begin("Input Actions & Debugger", ref _open))
        {
            if (_path is not null)
            {
                ImGui.TextWrapped(_path + (_draft != _original ? " *" : ""));
                ImGui.TextDisabled("YAML configuration; reload the scene to apply changes. File saves are separate from scene Undo.");
                if (ImGui.Button("Validate"))
                {
                    try { using InputActionAsset asset = InputActionAsset.FromYaml(_draft); _status = $"Valid: {asset.ActionMaps.Count} maps, {asset.ActionMaps.Sum(map => map.Actions.Count)} actions."; }
                    catch (Exception exception) { _status = exception.Message; }
                }
                ImGui.SameLine();
                if (ImGui.Button("Save Input Asset"))
                {
                    try { _original = _draft = InputActionAssetFile.Save(_projectRoot ?? projectRoot, _path, _draft, _original); _status = "Saved."; }
                    catch (Exception exception) { _status = exception.Message; }
                }
                ImGui.SameLine();
                if (ImGui.Button("Reload / Discard Draft"))
                {
                    try { _original = _draft = InputActionAssetFile.Read(_projectRoot ?? projectRoot, _path); _status = "Reloaded."; }
                    catch (Exception exception) { _status = exception.Message; }
                }
                ImGui.InputTextMultiline("##InputYaml", ref _draft, InputActionAssetFile.MaximumEditorCharacters,
                    new Vector2(-1, 320), ImGuiInputTextFlags.AllowTabInput);
            }
            else ImGui.TextWrapped("Create Input Actions in the Content Browser, or double-click an .inputactions asset to edit it.");
            if (_status.Length > 0) ImGui.TextWrapped(_status);
            if (ImGui.CollapsingHeader("Live Devices & Actions", ImGuiTreeNodeFlags.DefaultOpen))
                ImGui.TextUnformatted(InputDiagnostics.Capture(global::Overcore.InputSystem.InputSystem.Default));
        }
        ImGui.End();
    }
}
