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

public sealed class PropertyDrawer
{
    private readonly HistoryManager _history;
    private readonly ComponentValueDrawer _componentValues;
    private readonly AssetValueDrawer _assetValues;

    public PropertyDrawer(Editor editor, EditorTextureManager textures, HistoryManager history)
    {
        _history = history;
        ObjectReferenceField references = new(editor);
        _componentValues = new ComponentValueDrawer(editor, textures, references);
        _assetValues = new AssetValueDrawer(editor, references);
    }

    public void Draw(Component component, PropertyInfo prop)
    {
        object currentValue = prop.GetValue(component) ?? CreateDefault(prop.PropertyType);
        bool changed = false;

        ImGui.PushID(prop.Name);

        if (prop.PropertyType == typeof(float))
        {
            changed = _componentValues.DrawFloat(component, prop, (float)currentValue);
        }
        else if (prop.PropertyType == typeof(int))
        {
            changed = _componentValues.DrawInt(component, prop, (int)currentValue);
        }
        else if (prop.PropertyType == typeof(bool))
        {
            changed = _componentValues.DrawBool(component, prop, (bool)currentValue);
        }
        else if (prop.PropertyType == typeof(string))
        {
            changed = _componentValues.DrawString(component, prop, (string)currentValue);
        }
        else if (prop.PropertyType.IsEnum)
        {
            changed = _componentValues.DrawEnum(component, prop, (Enum)currentValue);
        }
        else if (prop.PropertyType == typeof(Vector2))
        {
            changed = _componentValues.DrawVector2(component, prop, (Vector2)currentValue);
        }
        else if (prop.PropertyType == typeof(Vector3))
        {
            changed = _componentValues.DrawVector3(component, prop, (Vector3)currentValue);
        }
        else if (prop.PropertyType == typeof(Vector4))
        {
            changed = _componentValues.DrawVector4(component, prop, (Vector4)currentValue);
        }
        else if (prop.PropertyType == typeof(LayerMask))
        {
            changed = _componentValues.DrawLayerMask(component, prop, (LayerMask)currentValue);
        }
        else if (ObjectReferenceResolver.IsReferenceType(prop.PropertyType))
        {
            changed = _componentValues.DrawObjectReference(component, prop, currentValue);
        }
        else if (prop.PropertyType == typeof(float[]) || prop.PropertyType == typeof(List<float>))
        {
            changed = _componentValues.DrawNumbers(component, prop, currentValue);
        }
        else if (prop.PropertyType == typeof(ITexture))
        {
            changed = _componentValues.DrawTexture(component, prop, (ITexture)currentValue);
        }

        ImGui.PopID();

        if (changed && ImGui.IsItemDeactivatedAfterEdit())
        {
            RecordUndo(component, prop, currentValue);
        }
    }

    /// <summary>Draws one property of a data asset, for the asset inspector.</summary>
    public void Draw(ScriptableObject asset, PropertyInfo prop)
    {
        bool changed = _assetValues.Draw(asset, prop);

        if (changed && ImGui.IsItemDeactivatedAfterEdit())
        {
            asset.OnValidate();
        }
    }

    private void RecordUndo(Component component, PropertyInfo prop, object oldValue)
    {
        object? newValue = prop.GetValue(component);
        if (newValue is not null && !Equals(oldValue, newValue))
        {
            _history.Execute(new Undo.Commands.ChangePropertyCommand(component, prop, oldValue, newValue));
        }
    }


    internal static object CreateDefault(Type type)
    {
        if (type == typeof(string))
        {
            return "";
        }

        if (type == typeof(Vector2))
        {
            return Vector2.Zero;
        }

        if (type == typeof(Vector3))
        {
            return Vector3.Zero;
        }

        return Activator.CreateInstance(type) ?? new object();
    }
}
