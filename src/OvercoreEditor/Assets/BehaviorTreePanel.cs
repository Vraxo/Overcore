using ImGuiNET;
using Overcore.AI;
using System.Numerics;

namespace OvercoreEditor.UI;

/// <summary>
/// YAML editing for <c>.behavior</c> assets in the native editor — the structured tree editor lives
/// in the web editor's Behavior Tree dialog; here the file is text, validated against the runtime
/// parser before every save. File saves are explicit, separate from scene Undo.
/// </summary>
internal sealed class BehaviorTreePanel
{
    private bool _open;
    private string? _path;
    private string _original = "";
    private string _draft = "";
    private string _status = "";

    public void Open(string projectRoot, string path)
    {
        try
        {
            if (_path is not null && _draft != _original)
            {
                _status = "Save or Reload the current draft before opening another behavior tree.";
                _open = true;
                return;
            }

            _original = _draft = File.ReadAllText(path);
            _path = path;
            _status = "";
            _open = true;
        }
        catch (Exception exception)
        {
            _status = exception.Message;
            _open = true;
        }
    }

    public void Draw(string projectRoot)
    {
        if (!_open)
        {
            return;
        }

        ImGui.SetNextWindowSize(new Vector2(850, 700), ImGuiCond.FirstUseEver);
        // Closing hides rather than discards a dirty draft; opening the tool again restores it.
        if (ImGui.Begin("Behavior Tree", ref _open))
        {
            if (_path is not null)
            {
                ImGui.TextWrapped(_path + (_draft != _original ? " *" : ""));
                ImGui.TextDisabled("YAML configuration; reload the scene to apply changes. File saves are separate from scene Undo. The web editor's Behavior Tree dialog edits the same file structurally.");
                if (ImGui.Button("Validate"))
                {
                    try
                    {
                        BehaviorTree tree = BehaviorTreeAsset.Deserialize(_draft);
                        _status = $"Valid: '{tree.Name}', {tree.BlackboardSchema.Count} blackboard keys, {CountNodes(tree.Root)} nodes.";
                    }
                    catch (Exception exception)
                    {
                        _status = exception.Message;
                    }
                }

                ImGui.SameLine();
                if (ImGui.Button("Save Behavior Tree"))
                {
                    try
                    {
                        // Parse first (a bad draft never reaches disk), then write through the
                        // asset writer so the .meta guid survives the save.
                        BehaviorTree tree = BehaviorTreeAsset.Deserialize(_draft);
                        BehaviorTreeAsset.Save(_path, tree);
                        _original = _draft = BehaviorTreeAsset.Serialize(tree);
                        _status = "Saved.";
                    }
                    catch (Exception exception)
                    {
                        _status = exception.Message;
                    }
                }

                ImGui.SameLine();
                if (ImGui.Button("Reload / Discard Draft"))
                {
                    try
                    {
                        _original = _draft = File.ReadAllText(_path);
                        _status = "Reloaded.";
                    }
                    catch (Exception exception)
                    {
                        _status = exception.Message;
                    }
                }

                ImGui.InputTextMultiline("##BehaviorYaml", ref _draft, 1024 * 1024,
                    new Vector2(-1, 480), ImGuiInputTextFlags.AllowTabInput);
            }
            else
            {
                ImGui.TextWrapped("Create a Behavior Tree in the Content Browser, or double-click a .behavior asset to edit it.");
            }

            if (_status.Length > 0)
            {
                ImGui.TextWrapped(_status);
            }
        }

        ImGui.End();
    }

    private static int CountNodes(BTNode node)
    {
        int count = 1;
        if (node is BTComposite composite)
        {
            foreach (BTNode child in composite.Children)
            {
                count += CountNodes(child);
            }
        }

        return count;
    }
}
