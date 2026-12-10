using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Utils;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace OvercoreEditorSession;

/// <summary>Applies inspector text edits to reflected component properties.</summary>
internal static class ComponentPropertyEditor
{
    internal static bool TryApply(Component component, string propertyName, string text, out string? error)
    {
        ArgumentNullException.ThrowIfNull(component);

        PropertyInfo? property = ComponentPropertyMetadata.Editable(component.GetType())
            .FirstOrDefault(candidate => String.Equals(candidate.Name, propertyName, StringComparison.Ordinal));

        if (property is null)
        {
            error = $"'{component.GetType().Name}' has no editable property named '{propertyName}'.";
            return false;
        }

        string trimmed = (text ?? string.Empty).Trim();

        PropertyKind? kind = ComponentPropertyMetadata.KindOf(property.PropertyType);

        switch (kind)
        {
            case PropertyKind.Text:
                property.SetValue(component, trimmed);
                error = null;
                return true;

            case PropertyKind.Boolean:
                if (!Boolean.TryParse(trimmed, out bool flag))
                {
                    error = $"'{property.Name}' is a toggle, so it wants true or false, not '{text}'.";
                    return false;
                }

                property.SetValue(component, flag);
                error = null;
                return true;

            case PropertyKind.Choice:
                object? parsed = ParseChoice(property.PropertyType, trimmed);

                if (parsed is null)
                {
                    error = $"'{property.Name}' does not have a value called '{text}'. " +
                        $"It takes one of: {String.Join(", ", Enum.GetNames(property.PropertyType))}.";
                    return false;
                }

                property.SetValue(component, parsed);
                error = null;
                return true;

            case PropertyKind.Integer:
            case PropertyKind.Number:
            case PropertyKind.Vector2:
            case PropertyKind.Vector3:
            case PropertyKind.Vector4:
                string[] parts = trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                int expected = kind == PropertyKind.Vector4 ? 4 : kind == PropertyKind.Vector3 ? 3 : kind == PropertyKind.Vector2 ? 2 : 1;

                if (parts.Length != expected)
                {
                    error = $"'{property.Name}' wants {expected} number{(expected == 1 ? string.Empty : "s")}, not '{text}'.";
                    return false;
                }

                float[] numbers = new float[expected];

                for (int index = 0; index < expected; index++)
                {
                    if (!Single.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[index]))
                    {
                        error = $"'{property.Name}' wants numbers, and '{parts[index]}' is not one.";
                        return false;
                    }
                }

                RangeAttribute? range = property.GetCustomAttribute<RangeAttribute>();

                for (int index = 0; index < expected; index++)
                {
                    numbers[index] = range is null ? numbers[index] : Math.Clamp(numbers[index], range.Min, range.Max);
                }

                property.SetValue(component, kind switch
                {
                    PropertyKind.Integer => property.PropertyType == typeof(LayerMask)
                        ? (object)new LayerMask((int)MathF.Round(numbers[0]))
                        : (int)MathF.Round(numbers[0]),
                    PropertyKind.Number => numbers[0],
                    _ => BuildValue(property.PropertyType, numbers)
                });
                error = null;
                return true;

            case PropertyKind.Numbers:
                // Split on commas, and accept an empty string as the empty list: a shadow-split list of one cascade
                // has no boundaries, and clearing the field is how a person says so.
                string[] items = trimmed.Split(
                    ',',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

                float[] values = new float[items.Length];

                for (int index = 0; index < items.Length; index++)
                {
                    if (!Single.TryParse(items[index], NumberStyles.Float, CultureInfo.InvariantCulture, out values[index]))
                    {
                        error = $"'{property.Name}' wants a list of numbers, and '{items[index]}' is not one.";
                        return false;
                    }
                }

                property.SetValue(
                    component,
                    property.PropertyType == typeof(List<float>) ? new List<float>(values) : values);
                error = null;
                return true;

            case PropertyKind.ObjectReference:
                IEnumerable<GameObject>? candidates = ComponentObjectReferenceContext.CollectCandidateObjects(component);
                if (!ObjectReferenceResolver.TryResolveToken(
                        property.PropertyType,
                        trimmed,
                        candidates,
                        ProjectFiles.ProjectRoot,
                        out object? resolved,
                        out error))
                {
                    return false;
                }

                property.SetValue(component, resolved);
                error = null;
                return true;

            default:
                error = $"'{property.Name}' is a {property.PropertyType.Name}, which the inspector cannot edit.";
                return false;
        }
    }
    private static object? ParseChoice(Type type, string name)
    {
        return Enum.GetNames(type).Contains(name, StringComparer.Ordinal)
            ? Enum.Parse(type, name)
            : null;
    }

    private static object BuildValue(Type type, float[] numbers)
    {
        if (type == typeof(Vector2))
        {
            return new Vector2(numbers[0], numbers[1]);
        }

        if (type == typeof(Vector4))
        {
            return new Vector4(numbers[0], numbers[1], numbers[2], numbers[3]);
        }

        return new Vector3(numbers[0], numbers[1], numbers[2]);
    }
}
