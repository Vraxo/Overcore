using ImGuiNET;
using Overcore.Animation;
using Overcore.Components;
using System.Runtime.CompilerServices;

namespace OvercoreEditor.Inspectors;

/// <summary>
/// The humanoid mapping editor's ImGui face (docs/avatar.md §6): the bone-by-bone table over a selected
/// animator's avatar, with auto-map, validation, `.avatar` save/load and an apply around it. All the behavior
/// lives in <see cref="AvatarMappingEditor"/>; this is widgets only.
/// </summary>
internal static class AvatarMappingInspector
{
    private sealed class MappingState
    {
        public MappingState(Avatar avatar) =>
            Editor = new AvatarMappingEditor(AvatarMappingEditor.Copy(avatar.Description));

        public AvatarMappingEditor Editor { get; }

        public string FilePath { get; set; } = string.Empty;

        public string Message { get; set; } = string.Empty;
    }

    private static readonly ConditionalWeakTable<Animator, MappingState> s_states = new();

    /// <summary>Draws the mapping table; true when the animator's avatar was replaced.</summary>
    public static bool Draw(Animator animator)
    {
        if (!ImGui.TreeNode("Humanoid Mapping"))
        {
            return false;
        }

        bool dirty = false;

        if (animator.Avatar is not { } avatar)
        {
            ImGui.TextWrapped("No avatar is assigned to this animator; there is no mapping to edit.");
            ImGui.TreePop();
            return false;
        }

        MappingState state = StateFor(animator, avatar);
        AvatarMappingEditor editor = state.Editor;

        foreach (HumanBodyBones bone in Enum.GetValues<HumanBodyBones>())
        {
            if (bone == HumanBodyBones.LastBone)
            {
                continue;
            }

            string current = editor.GetAssignment(bone);

            ImGui.Text(HumanTrait.GetBoneName(bone));
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-60f);

            if (ImGui.BeginCombo($"##Mapping{bone}", current.Length == 0 ? "(unmapped)" : current))
            {
                if (ImGui.Selectable("(unmapped)", current.Length == 0))
                {
                    editor.Clear(bone);
                }

                foreach (string row in editor.RowNames)
                {
                    if (ImGui.Selectable(row, string.Equals(row, current, StringComparison.Ordinal)))
                    {
                        editor.Assign(bone, row);
                    }
                }

                ImGui.EndCombo();
            }
        }

        ImGui.Spacing();

        if (ImGui.Button("Auto-Map From Names"))
        {
            editor.AutoMap();
            state.Message = "The names' guess is in; check the table and validate.";
        }

        ImGui.SameLine();

        if (ImGui.Button("Validate"))
        {
            AvatarBuildResult result = editor.Validate();
            state.Message = result.IsHuman
                ? $"'{editor.AvatarName}' builds: the mapping is valid."
                : string.Join(" ", result.Errors);
        }

        if (state.Message.Length > 0)
        {
            ImGui.TextWrapped(state.Message);
        }

        string path = state.FilePath;

        if (ImGui.InputText(".avatar File", ref path, 512))
        {
            state.FilePath = path;
        }

        ImGui.SameLine();

        if (ImGui.Button("Save") && state.FilePath.Length > 0)
        {
            editor.Save(state.FilePath);
            state.Message = $"Saved '{state.FilePath}'.";
        }

        ImGui.SameLine();

        if (ImGui.Button("Load") && state.FilePath.Length > 0)
        {
            editor.Load(state.FilePath);
            state.Message = $"Loaded '{state.FilePath}'.";
        }

        ImGui.SameLine();

        if (ImGui.Button("Apply to Animator"))
        {
            AvatarBuildResult result = editor.Validate();

            if (result.Avatar is { } built)
            {
                animator.Avatar = built;
                state.Message = $"Applied '{built.Name}' to the animator.";
                dirty = true;
            }
            else
            {
                state.Message = string.Join(" ", result.Errors);
            }
        }

        ImGui.TreePop();
        return dirty;
    }

    private static MappingState StateFor(Animator animator, Avatar avatar)
    {
        if (s_states.TryGetValue(animator, out MappingState? state))
        {
            return state;
        }

        state = new MappingState(avatar);
        s_states.Add(animator, state);
        return state;
    }
}
