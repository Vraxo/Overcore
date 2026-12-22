using Overcore.Core;
using Overcore.Rendering;
using OvercoreEditor.Undo;
using ImGuiNET;
using System.Numerics;

namespace OvercoreEditor.Inspectors;

/// <summary>
/// Widgets for the uniforms a material's custom shader declares, drawn under the component that owns the material.
/// A value shows the shader's default until it is changed; reset removes the override.
/// </summary>
internal sealed class ShaderParameterInspector(EditorTextureManager textures, HistoryManager history)
{
    private readonly EditorTextureManager _textures = textures;
    private readonly HistoryManager _history = history;

    // What the item being edited held before the edit began, which is what undo restores.
    private float[]? _numbersBefore;
    private string? _textureBefore;

    /// <summary>Returns true when a value changed.</summary>
    public bool Draw(Material material)
    {
        if (!CustomShaderLibrary.IsShaderPath(material.ShaderName))
        {
            return false;
        }

        CustomShaderSource source = CustomShaderLibrary.Load(material.ShaderName).Source;
        ImGui.Spacing();
        ImGui.TextDisabled("Shader Parameters");

        if (ReferenceEquals(source, CustomShaderSource.Error))
        {
            ImGui.TextDisabled($"'{material.ShaderName}' could not be read.");
            return false;
        }

        if (source.Properties.Count == 0 || !ImGui.BeginTable("ShaderParameters", 3))
        {
            return false;
        }

        ImGui.TableSetupColumn("Parameter", ImGuiTableColumnFlags.WidthStretch, 0.475f);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.475f);
        ImGui.TableSetupColumn("##Reset", ImGuiTableColumnFlags.WidthStretch, 0.05f);

        bool dirty = false;
        foreach (ShaderProperty property in source.Properties)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.Text(property.Name);

            ImGui.PushID(property.Name);
            ImGui.TableSetColumnIndex(1);
            ImGui.PushItemWidth(-1);
            dirty |= property.Type == ShaderPropertyType.Texture
                ? DrawTexture(material, property.Name)
                : DrawNumbers(material, property);
            ImGui.PopItemWidth();

            ImGui.TableSetColumnIndex(2);
            dirty |= DrawReset(material, property);
            ImGui.PopID();
        }

        ImGui.EndTable();
        return dirty;
    }

    private bool DrawNumbers(Material material, ShaderProperty property)
    {
        float[]? set = material.ShaderParameters.GetValueOrDefault(property.Name);
        float[] value = [.. property.Default];
        for (int i = 0; set is not null && i < value.Length && i < set.Length; i++)
        {
            value[i] = set[i];
        }

        bool changed = DrawWidget(property, value);

        if (ImGui.IsItemActivated())
        {
            _numbersBefore = set;
        }

        if (changed)
        {
            material.ShaderParameters[property.Name] = value;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            _history.Execute(new ChangeShaderParameterCommand(
                material, property.Name, _numbersBefore, material.ShaderParameters.GetValueOrDefault(property.Name)));
        }

        return changed;
    }

    private static bool DrawWidget(ShaderProperty property, float[] value)
    {
        bool isColor = property.Name.Contains("color", StringComparison.OrdinalIgnoreCase)
            || property.Name.Contains("colour", StringComparison.OrdinalIgnoreCase)
            || property.Name.Contains("tint", StringComparison.OrdinalIgnoreCase);
        const ImGuiColorEditFlags colorFlags = ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR;
        bool changed;

        switch (property.Type)
        {
            case ShaderPropertyType.Int:
                int integer = (int)value[0];
                changed = ImGui.DragInt("##val", ref integer);
                value[0] = integer;
                return changed;

            case ShaderPropertyType.Bool:
                bool flag = value[0] != 0f;
                changed = ImGui.Checkbox("##val", ref flag);
                value[0] = flag ? 1f : 0f;
                return changed;

            case ShaderPropertyType.Vector2:
                Vector2 two = new(value[0], value[1]);
                changed = ImGui.DragFloat2("##val", ref two, 0.01f);
                two.CopyTo(value);
                return changed;

            case ShaderPropertyType.Vector3:
                Vector3 three = new(value[0], value[1], value[2]);
                changed = isColor
                    ? ImGui.ColorEdit3("##val", ref three, colorFlags)
                    : ImGui.DragFloat3("##val", ref three, 0.01f);
                three.CopyTo(value);
                return changed;

            case ShaderPropertyType.Vector4:
                Vector4 four = new(value[0], value[1], value[2], value[3]);
                changed = isColor
                    ? ImGui.ColorEdit4("##val", ref four, colorFlags)
                    : ImGui.DragFloat4("##val", ref four, 0.01f);
                four.CopyTo(value);
                return changed;

            default:
                return ImGui.DragFloat("##val", ref value[0], 0.01f);
        }
    }

    private unsafe bool DrawTexture(Material material, string name)
    {
        string? set = material.ShaderTextures.GetValueOrDefault(name);
        string value = set ?? string.Empty;
        bool changed = ImGui.InputText("##val", ref value, 256);

        if (ImGui.IsItemActivated())
        {
            _textureBefore = set;
        }

        if (changed)
        {
            material.ShaderTextures[name] = value;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            _history.Execute(new ChangeShaderTextureCommand(
                material, name, _textureBefore, material.ShaderTextures.GetValueOrDefault(name)));
        }

        if (ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload(EditorConstants.DragDropPayloads.Texture);
            if (payload.NativePtr != null)
            {
                string path = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(payload.Data) ?? string.Empty;
                if (path.Length > 0)
                {
                    _history.Execute(new ChangeShaderTextureCommand(
                        material, name, set, Path.GetFileNameWithoutExtension(path)));
                    changed = true;
                }
            }

            ImGui.EndDragDropTarget();
        }

        return changed;
    }

    private bool DrawReset(Material material, ShaderProperty property)
    {
        float size = ImGui.GetFrameHeight() - 4;
        if (!ImGui.ImageButton("Reset", _textures.GetTexture("Reset"), new Vector2(size, size)))
        {
            return false;
        }

        if (property.Type == ShaderPropertyType.Texture)
        {
            if (material.ShaderTextures.GetValueOrDefault(property.Name) is not { } texture)
            {
                return false;
            }

            _history.Execute(new ChangeShaderTextureCommand(material, property.Name, texture, null));
        }
        else
        {
            if (material.ShaderParameters.GetValueOrDefault(property.Name) is not { } numbers)
            {
                return false;
            }

            _history.Execute(new ChangeShaderParameterCommand(material, property.Name, numbers, null));
        }

        return true;
    }

    private sealed class ChangeShaderParameterCommand(Material material, string name, float[]? before, float[]? after)
        : ICommand
    {
        public void Execute() => Apply(after);

        public void Undo() => Apply(before);

        private void Apply(float[]? value)
        {
            if (value is null)
            {
                material.ShaderParameters.Remove(name);
            }
            else
            {
                material.ShaderParameters[name] = value;
            }
        }
    }

    private sealed class ChangeShaderTextureCommand(Material material, string name, string? before, string? after)
        : ICommand
    {
        public void Execute() => Apply(after);

        public void Undo() => Apply(before);

        private void Apply(string? value)
        {
            if (value is null)
            {
                material.ShaderTextures.Remove(name);
            }
            else
            {
                material.ShaderTextures[name] = value;
            }
        }
    }
}
