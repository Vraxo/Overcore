using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using OvercoreEditorSession;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// Which fields the panel is mid-edit on, and what they show until the host confirms: the reset buttons' guessed
/// state, the text a pending reset is putting back, and the keys that force a rebuilt input after a refusal.
/// Every method here is a function of the pending state and the snapshot; the panel does the rendering.
/// </summary>
internal sealed class InspectorFieldEdits
{
    private readonly PendingResetStates _pendingResets = new();
    private HashSet<string> _editedFields = [];
    private int _editRevision;

    /// <summary>The reset button's state: the user's own answer while its command is unconfirmed.</summary>
    public bool ResetState(string key, bool snapshotCanReset) => _pendingResets.Value(key, snapshotCanReset);

    /// <summary>
    /// The key of a field: the field's own id, except for the one an edit came from, which changes so Blazor
    /// rebuilds it when the next snapshot arrives. That is how a refused value goes back to what the engine
    /// actually holds — an input's <c>value</c> attribute alone cannot, because the value it would be set back
    /// to is the one already in the render tree. Only the edited field is rebuilt, so nothing else loses focus.
    /// </summary>
    public string KeyFor(string field) => _editedFields.Contains(field)
        ? field + "#" + _editRevision.ToString(CultureInfo.InvariantCulture)
        : field;

    /// <summary>
    /// Makes the named fields new elements on the next render, so the snapshot's value shows even when the
    /// element holds text the author typed. The revision in each key is what makes them new.
    /// </summary>
    /// <param name="fields">Field keys, the same ones <see cref="KeyFor"/> is given.</param>
    public void Touched(params string[] fields)
    {
        _editedFields = [.. fields];
        _editRevision++;
    }

    public static string PropertyKey(SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property) =>
        node.Id.ToString() + ":" + component.TypeName + "." + property.Name;

    public static string TransformKey(Guid objectId, TransformRow row) =>
        objectId.ToString() + ":transform." + row.Field;

    /// <summary>Records an edit's button state at once, so it shows before the next snapshot is polled.</summary>
    public long Begin(string key, bool canReset, long frame, string? text = null) =>
        _pendingResets.Begin(key, canReset, frame, text);

    /// <summary>Drops a pending answer whose command the host refused.</summary>
    public void Cancel(string key, long revision) => _pendingResets.Cancel(key, revision);

    /// <summary>
    /// Notes that a reset edit has run on the render thread, so snapshots from before it stop overriding the
    /// button.
    /// </summary>
    public void Acknowledge(string key, long revision, long executedFrame, long? snapshotFrame)
    {
        _pendingResets.Acknowledge(key, revision, executedFrame);
        Reconcile(snapshotFrame);
    }

    /// <summary>Drops every pending answer a newer snapshot has overtaken.</summary>
    public void Reconcile(long? frame)
    {
        if (frame is { } current)
        {
            _pendingResets.Reconcile(current);
        }
    }

    /// <summary>
    /// The text a scalar field shows: the value a reset is putting back while it is unconfirmed, and the
    /// snapshot's own text the rest of the time.
    /// </summary>
    public string DisplayText(string key, PropertySnapshot property) =>
        _pendingResets.Text(key) ?? property.Text;

    /// <summary>One axis of a vector field, split out of the value <see cref="DisplayText"/> reports.</summary>
    public string DisplayAxisText(string key, PropertySnapshot property, int axis)
    {
        if (_pendingResets.Text(key) is { } pending)
        {
            // A vector's text is the components separated by ", ", the format an edit sends back.
            string[] parts = pending.Split(", ");
            if (axis < parts.Length)
            {
                return parts[axis];
            }
        }

        return InspectorFormatting.Format(property.Components[axis]);
    }

    /// <summary>
    /// One axis of a transform row: the whole row reads the default while a reset is unconfirmed, because
    /// <see cref="SceneNodeSnapshot"/> carries the three components and the edit writes all three.
    /// </summary>
    public string DisplayTransformText(string key, TransformRow row, int axis)
    {
        if (_pendingResets.Text(key) is not null)
        {
            return InspectorFormatting.Format(axis switch
            {
                0 => row.Default.X,
                1 => row.Default.Y,
                _ => row.Default.Z
            });
        }

        return InspectorFormatting.Format(row.Components[axis]);
    }

    /// <summary>The text a toggle or a dropdown shows, so a reset moves it with the arrow.</summary>
    public string DisplayChoiceText(string key, PropertySnapshot property) =>
        _pendingResets.Text(key) ?? property.Text;

    /// <summary>True when a toggle is on, reading the value a reset is putting back when there is one.</summary>
    public bool DisplayIsOn(string key, PropertySnapshot property) =>
        String.Equals(DisplayChoiceText(key, property), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>A colour's swatch, from the components a reset is putting back when there is one.</summary>
    public string DisplayHex(string key, PropertySnapshot property)
    {
        if (_pendingResets.Text(key) is { } pending)
        {
            string[] parts = pending.Split(", ");
            float[] components = new float[3];
            for (int axis = 0; axis < 3; axis++)
            {
                components[axis] = axis < parts.Length && Single.TryParse(
                    parts[axis], NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                    ? value
                    : property.Components[axis];
            }

            return InspectorFormatting.Hex(components);
        }

        return InspectorFormatting.Hex(property.Components);
    }

    /// <summary>
    /// True when the new text is away from the default, which is when resetting it does something. A toggle and a
    /// dropdown are named, so only their casing may differ: a checkbox hands back <c>True</c> for <c>true</c>.
    /// </summary>
    public static bool CanResetText(PropertySnapshot property, string newText) =>
        property.DefaultText is not null && !String.Equals(
            newText,
            property.DefaultText,
            property.Kind is PropertyKind.Boolean or PropertyKind.Choice
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    /// <summary>True when the new transform row is away from its default, with <see cref="TransformRow"/>'s tolerance.</summary>
    public static bool CanResetTransform(TransformRow row, Vector3 updated) =>
        MathF.Abs(updated.X - row.Default.X) > 0.001f ||
        MathF.Abs(updated.Y - row.Default.Y) > 0.001f ||
        MathF.Abs(updated.Z - row.Default.Z) > 0.001f;
}
