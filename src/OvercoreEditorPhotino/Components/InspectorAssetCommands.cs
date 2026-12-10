using System;
using System.Linq;
using OvercoreEditorSession;
using OvercoreEditorPhotino.Services;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// Editing the data asset the inspector has open: its header name, its properties, the live drag path, and the
/// colour and vector rows a picker or an axis edit sends back. Every command goes to the host; this type only
/// shapes what a field hands over into the text an edit carries.
/// </summary>
internal sealed class InspectorAssetCommands
{
    private readonly EditorHostService _host;
    private readonly InspectorFieldEdits _edits;

    public InspectorAssetCommands(EditorHostService host, InspectorFieldEdits edits)
    {
        _host = host;
        _edits = edits;
    }

    /// <summary>The field-key prefix an asset's rows use, so they never collide with the scene's.</summary>
    public static string AssetKey(ScriptableObjectSnapshot asset) => "asset:" + asset.AssetPath;

    /// <summary>Renames the open asset, through the header's name field.</summary>
    public void Rename(ScriptableObjectSnapshot asset, string? name)
    {
        if (name is null || String.Equals(name, asset.Name, StringComparison.Ordinal))
        {
            return;
        }

        _host.SetScriptableObjectProperty(asset.AssetPath, "Name", name);
        _edits.Touched(AssetKey(asset) + ":name");
    }

    /// <summary>Writes the asset's live values back to its file: the inspector's Save button.</summary>
    public void Save(ScriptableObjectSnapshot asset)
    {
        _host.SaveScriptableObject(asset.AssetPath);
    }

    /// <summary>Closes the asset: the inspector goes back to the scene's selection.</summary>
    public void Close()
    {
        _host.SelectAsset(null);
    }

    /// <summary>
    /// A data-asset field the pointer is not moving (a click, a keystroke, a pick): one value, one undo
    /// step. The next snapshot shows the result.
    /// </summary>
    public void OnPropertyChanged(ScriptableObjectSnapshot asset, PropertySnapshot property, string? text)
    {
        if (!_host.SetScriptableObjectProperty(asset.AssetPath, property.Name, text ?? string.Empty))
        {
            return;
        }

        _edits.Touched(AssetKey(asset) + ":" + property.Name);
    }

    /// <summary>
    /// A number the pointer is moving: applied every frame, recorded once. The field follows the snapshot
    /// rather than being rebuilt, the way the component inspector's dragged fields do.
    /// </summary>
    public void OnPropertyChangedLive(ScriptableObjectSnapshot asset, PropertySnapshot property, string? text)
    {
        _host.SetScriptableObjectPropertyLive(asset.AssetPath, property.Name, text ?? string.Empty);
    }

    /// <summary>One axis of an asset vector the pointer is moving: the other components come from the snapshot.</summary>
    public void OnVectorChangedLive(ScriptableObjectSnapshot asset, PropertySnapshot property, int axis, string? text)
    {
        string[]? parts = VectorParts(property, axis, text);
        if (parts is null)
        {
            return;
        }

        _host.SetScriptableObjectPropertyLive(asset.AssetPath, property.Name, String.Join(", ", parts));
    }

    /// <summary>A colour picker hands back #rrggbb; the property holds normalized components. One value, one step.</summary>
    public void OnColourChanged(ScriptableObjectSnapshot asset, PropertySnapshot property, string? hex)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#')
        {
            return;
        }

        string[] parts = new string[Math.Max(3, property.Components.Count)];
        parts[0] = InspectorFormatting.Format(Convert.ToInt32(hex.Substring(1, 2), 16) / 255f);
        parts[1] = InspectorFormatting.Format(Convert.ToInt32(hex.Substring(3, 2), 16) / 255f);
        parts[2] = InspectorFormatting.Format(Convert.ToInt32(hex.Substring(5, 2), 16) / 255f);
        for (int i = 3; i < parts.Length; i++)
        {
            parts[i] = i < property.Components.Count ? InspectorFormatting.Format(property.Components[i]) : string.Empty;
        }

        OnPropertyChanged(asset, property, String.Join(", ", parts));
    }

    /// <summary>
    /// Puts an asset property back to the value a freshly constructed asset of its type has: the same default
    /// the ImGui inspector's reset button restores. An ordinary edit, so it undoes in one step.
    /// </summary>
    public void ResetProperty(ScriptableObjectSnapshot asset, PropertySnapshot property)
    {
        if (property.DefaultText is not { } text)
        {
            return;
        }

        OnPropertyChanged(asset, property, text);
    }

    /// <summary>The row a vector edit sends: the touched axis replaced, the others as the snapshot holds them.</summary>
    private static string[]? VectorParts(PropertySnapshot property, int axis, string? text)
    {
        if (!InspectorFormatting.TryParse(text, out float value))
        {
            return null;
        }

        string[] parts = property.Components.Select(InspectorFormatting.Format).ToArray();
        if (axis < 0 || axis >= parts.Length)
        {
            return null;
        }

        parts[axis] = InspectorFormatting.Format(value);
        return parts;
    }
}
