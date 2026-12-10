using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Serialization;
using OvercoreEditor.Undo;
using ImGuiNET;
using System.Numerics;
using System.Reflection;

namespace OvercoreEditor.Inspectors;

/// <summary>Draws one property of a <see cref="ScriptableObject"/> and writes the edited value back.</summary>
internal sealed class AssetValueDrawer
{
    private readonly Editor _editor;
    private readonly ObjectReferenceField _references;

    public AssetValueDrawer(Editor editor, ObjectReferenceField references)
    {
        _editor = editor;
        _references = references;
    }

    internal bool Draw(ScriptableObject asset, PropertyInfo prop)
    {
        object currentValue = prop.GetValue(asset) ?? PropertyDrawer.CreateDefault(prop.PropertyType);
        bool changed = false;

        ImGui.PushID(prop.Name);

        if (prop.PropertyType == typeof(float))
        {
            float value = (float)currentValue;
            var range = prop.GetCustomAttribute<RangeAttribute>();
            float newValue = value;
            changed = range != null
                ? ImGui.SliderFloat("##val", ref newValue, range.Min, range.Max)
                : ImGui.DragFloat("##val", ref newValue, 0.01f);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType == typeof(int))
        {
            int newValue = (int)currentValue;
            changed = ImGui.DragInt("##val", ref newValue);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType == typeof(bool))
        {
            bool newValue = (bool)currentValue;
            changed = ImGui.Checkbox("##val", ref newValue);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType == typeof(string))
        {
            string newValue = (string)currentValue ?? "";
            changed = ImGui.InputText("##val", ref newValue, 256);
            if (changed)
            {
                prop.SetValue(asset, newValue);
            }
        }
        else if (prop.PropertyType.IsEnum)
        {
            var names = Enum.GetNames(prop.PropertyType);
            int index = Array.IndexOf(names, currentValue.ToString());
            changed = ImGui.Combo("##val", ref index, names, names.Length);
            if (changed)
            {
                prop.SetValue(asset, Enum.Parse(prop.PropertyType, names[index]));
            }
        }
        else if (prop.PropertyType == typeof(Vector2))
        {
            System.Numerics.Vector2 vec = (Vector2)currentValue;
            changed = ImGui.DragFloat2("##val", ref vec, 0.1f);
            if (changed)
            {
                prop.SetValue(asset, vec);
            }
        }
        else if (prop.PropertyType == typeof(Vector3))
        {
            bool isColor = prop.GetCustomAttribute<ColorUsageAttribute>() is not null;
            System.Numerics.Vector3 vec = (Vector3)currentValue;
            changed = isColor
                ? ImGui.ColorEdit3("##val", ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
                : ImGui.DragFloat3("##val", ref vec, 0.1f);
            if (changed)
            {
                prop.SetValue(asset, vec);
            }
        }
        else if (prop.PropertyType == typeof(Vector4))
        {
            bool isColor = prop.GetCustomAttribute<ColorUsageAttribute>() is not null;
            System.Numerics.Vector4 vec = (Vector4)currentValue;
            changed = isColor
                ? ImGui.ColorEdit4("##val", ref vec, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
                : ImGui.DragFloat4("##val", ref vec, 0.1f);
            if (changed)
            {
                prop.SetValue(asset, vec);
            }
        }
        else if (prop.PropertyType == typeof(LayerMask))
        {
            int raw = ((LayerMask)currentValue).Value;
            changed = ImGui.DragInt("##val", ref raw);
            if (changed)
            {
                prop.SetValue(asset, new LayerMask(raw));
            }
        }
        else if (ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
        {
            changed = _references.DrawAsset(prop.PropertyType, currentValue, _editor.ProjectManager.CurrentProject?.RootPath, value => prop.SetValue(asset, value));
        }
        else if (prop.PropertyType == typeof(float[]) || prop.PropertyType == typeof(List<float>))
        {
            changed = DrawAssetNumbers(asset, prop, currentValue);
        }

        ImGui.PopID();

        return changed;
    }

    private bool DrawAssetNumbers(ScriptableObject asset, PropertyInfo prop, object currentValue)
    {
        IEnumerable<float> elements = currentValue switch
        {
            float[] array => array,
            List<float> list => list,
            _ => []
        };

        string text = String.Join(", ", elements.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
        string newText = text;
        bool changed = ImGui.InputText("##val", ref newText, 256);
        if (changed)
        {
            string[] items = newText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            float[] values = new float[items.Length];
            bool ok = true;
            for (int i = 0; i < items.Length; i++)
            {
                if (!Single.TryParse(items[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i]))
                {
                    ok = false;
                    break;
                }
            }

            if (ok)
            {
                prop.SetValue(asset, prop.PropertyType == typeof(List<float>) ? new List<float>(values) : values);
            }
        }

        return changed;
    }
}
