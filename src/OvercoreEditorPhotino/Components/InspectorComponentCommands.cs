using System;
using System.Linq;
using System.Numerics;
using OvercoreEditorSession;
using OvercoreEditorPhotino.Services;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// The edits a component and transform row take: a typed value, a drag, one axis of a vector, a colour pick, and
/// the two reset buttons. Each one records its button state first, sends the command to the host, and hands the
/// frame the host reports back to the panel so the pending answer can be retired.
/// </summary>
internal sealed class InspectorComponentCommands
{
    private readonly EditorHostService _host;
    private readonly InspectorFieldEdits _edits;

    public InspectorComponentCommands(EditorHostService host, InspectorFieldEdits edits)
    {
        _host = host;
        _edits = edits;
    }

    /// <summary>
    /// Puts a property back to the value a freshly constructed component of its type has — the same default the
    /// ImGui inspector's reset button restores. It is an ordinary edit, so it undoes in one step.
    /// </summary>
    public void ResetProperty(
        SceneNodeSnapshot node,
        ComponentSnapshot component,
        PropertySnapshot property,
        long frame,
        Action<string, long, long> acknowledge)
    {
        if (property.DefaultText is not { } text)
        {
            return;
        }

        // Show the reset at once; the snapshot confirms it a few frames later.
        string propertyKey = InspectorFieldEdits.PropertyKey(node, component, property);
        long revision = _edits.Begin(propertyKey, canReset: false, frame, text);

        if (!_host.SetProperty(node.Id, component.TypeName, property.Name, text,
                executed => acknowledge(propertyKey, revision, executed)))
        {
            _edits.Cancel(propertyKey, revision);
        }

        if (property.Kind is not (PropertyKind.Vector2 or PropertyKind.Vector3))
        {
            // A number has a field and a slider, so both are replaced; the others have one element.
            _edits.Touched(propertyKey, propertyKey + ".slider", propertyKey + ".swatch");
            return;
        }

        // A vector is one key per axis, and a colour is also a swatch, so every part of the row is rebuilt.
        string[] fields =
        [
            .. TransformRow.Axes.Take(property.Components.Count).Select(axis => propertyKey + "." + axis),
            propertyKey + ".swatch"
        ];

        _edits.Touched(fields);
    }

    /// <summary>Puts a transform row back to zero, the identity or one: what a new object starts with.</summary>
    public void ResetTransform(Guid objectId, TransformRow row, long frame, Action<string, long, long> acknowledge)
    {
        if (!row.CanReset)
        {
            return;
        }

        string resetKey = InspectorFieldEdits.TransformKey(objectId, row);
        long revision = _edits.Begin(resetKey, canReset: false, frame, row.DefaultText);

        if (!_host.SetTransform(objectId, row.Field, row.Default.X, row.Default.Y, row.Default.Z,
                executed => acknowledge(resetKey, revision, executed)))
        {
            _edits.Cancel(resetKey, revision);
        }

        string[] axes = [.. TransformRow.Axes.Select(axis => resetKey + "." + axis)];

        _edits.Touched(axes);
    }

    public void OnTransformChanged(
        SceneNodeSnapshot node, TransformRow row, int axis, string? text, long frame, Action<string, long, long> acknowledge)
    {
        if (!InspectorFormatting.TryParse(text, out float value))
        {
            return;
        }

        Vector3 updated = row.Value;
        updated = axis switch
        {
            0 => new Vector3(value, updated.Y, updated.Z),
            1 => new Vector3(updated.X, value, updated.Z),
            _ => new Vector3(updated.X, updated.Y, value)
        };

        // Show the reset button at once; the snapshot confirms it a few frames later.
        string resetKey = InspectorFieldEdits.TransformKey(node.Id, row);
        long revision = _edits.Begin(resetKey, InspectorFieldEdits.CanResetTransform(row, updated), frame);

        // Live: the row moves with the pointer, and the whole drag is one undo step.
        if (!_host.SetTransformLive(node.Id, row.Field, updated.X, updated.Y, updated.Z,
                executed => acknowledge(resetKey, revision, executed)))
        {
            _edits.Cancel(resetKey, revision);
        }
    }

    /// <summary>A checkbox or a dropdown: one value, one step.</summary>
    public void OnPropertyChanged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, string? text, long frame,
        Action<string, long, long> acknowledge)
    {
        string newText = text ?? string.Empty;
        string propertyKey = InspectorFieldEdits.PropertyKey(node, component, property);
        long revision = _edits.Begin(propertyKey, InspectorFieldEdits.CanResetText(property, newText), frame);

        if (!_host.SetProperty(node.Id, component.TypeName, property.Name, newText,
                executed => acknowledge(propertyKey, revision, executed)))
        {
            _edits.Cancel(propertyKey, revision);
        }

        _edits.Touched(propertyKey);
    }

    /// <summary>A number the pointer is moving: applied every frame, recorded once.</summary>
    public void OnPropertyDragged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, string? text, long frame,
        Action<string, long, long> acknowledge)
    {
        string newText = text ?? string.Empty;
        string propertyKey = InspectorFieldEdits.PropertyKey(node, component, property);
        long revision = _edits.Begin(propertyKey, InspectorFieldEdits.CanResetText(property, newText), frame);

        if (!_host.SetPropertyLive(node.Id, component.TypeName, property.Name, newText,
                executed => acknowledge(propertyKey, revision, executed)))
        {
            _edits.Cancel(propertyKey, revision);
        }
    }

    /// <summary>One axis of a vector: the other components come from the snapshot, so the row stays whole.</summary>
    public void OnVectorChanged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, int axis, string? text,
        long frame, Action<string, long, long> acknowledge)
    {
        if (!InspectorFormatting.TryParse(text, out float value))
        {
            return;
        }

        string[] parts = property.Components.Select(InspectorFormatting.Format).ToArray();
        parts[axis] = InspectorFormatting.Format(value);
        string newText = String.Join(", ", parts);

        string propertyKey = InspectorFieldEdits.PropertyKey(node, component, property);
        long revision = _edits.Begin(propertyKey, InspectorFieldEdits.CanResetText(property, newText), frame);

        if (!_host.SetPropertyLive(node.Id, component.TypeName, property.Name, newText,
                executed => acknowledge(propertyKey, revision, executed)))
        {
            _edits.Cancel(propertyKey, revision);
        }
    }

    /// <summary>A colour picker hands back #rrggbb; the property holds normalized components.</summary>
    public void OnColourChanged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, string? hex, long frame,
        Action<string, long, long> acknowledge)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#')
        {
            return;
        }

        string[] parts = new string[property.Components.Count];
        parts[0] = InspectorFormatting.Format(Convert.ToInt32(hex.Substring(1, 2), 16) / 255f);
        parts[1] = InspectorFormatting.Format(Convert.ToInt32(hex.Substring(3, 2), 16) / 255f);
        parts[2] = InspectorFormatting.Format(Convert.ToInt32(hex.Substring(5, 2), 16) / 255f);
        for (int i = 3; i < parts.Length; i++)
        {
            parts[i] = InspectorFormatting.Format(property.Components[i]);
        }

        string text = String.Join(", ", parts);

        string propertyKey = InspectorFieldEdits.PropertyKey(node, component, property);
        long revision = _edits.Begin(propertyKey, InspectorFieldEdits.CanResetText(property, text), frame);

        if (!_host.SetProperty(node.Id, component.TypeName, property.Name, text,
                executed => acknowledge(propertyKey, revision, executed)))
        {
            _edits.Cancel(propertyKey, revision);
        }
    }
}
