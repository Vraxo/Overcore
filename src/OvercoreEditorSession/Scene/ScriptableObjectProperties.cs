using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Utils;
using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace OvercoreEditorSession;

/// <summary>
/// The reflection bridge between a live <see cref="ScriptableObject"/> and the inspector: which
/// properties it shows, how to read one as text, and how to write one back from text.
/// </summary>
/// <remarks>
/// <para>
/// The rules are <see cref="ComponentProperties"/>' rules, so both inspectors list the same
/// properties in the same order: public instance properties with a getter and a setter, minus
/// <see cref="HideInInspectorAttribute"/> and minus the asset's own identity (<see cref="ScriptableObject.Name"/>,
/// <see cref="ScriptableObject.AssetGuid"/>, <see cref="ScriptableObject.AssetPath"/>,
/// <see cref="ScriptableObject.IsAsset"/>). The name is drawn in the inspector header, not among the
/// properties, the way a component's enable toggle is.
/// </para>
/// <para>
/// Reading and writing go through text, because the UI is a text form and a command is a message;
/// the value is parsed exactly once, on the render thread. A data asset has no scene, so reference
/// choices come from the project (<c>*.asset</c> and <c>*.prefab</c> files), never from the hierarchy.
/// </para>
/// </remarks>
public static class ScriptableObjectProperties
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> EditableCache = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, string>> DefaultsCache = new();
    private static readonly IReadOnlyDictionary<string, string> NoDefaults = new Dictionary<string, string>();

    private static readonly HashSet<string> IdentityProperties = new(StringComparer.Ordinal)
    {
        nameof(ScriptableObject.Name),
        nameof(ScriptableObject.AssetGuid),
        nameof(ScriptableObject.AssetPath),
        nameof(ScriptableObject.IsAsset)
    };

    /// <summary>The properties the inspector shows for a data-asset type, in declaration order.</summary>
    /// <param name="assetType">A concrete <see cref="ScriptableObject"/> type.</param>
    public static IReadOnlyList<PropertyInfo> Editable(Type assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);

        return EditableCache.GetOrAdd(assetType, static type => type.GetProperties(Flags)
            .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
            .Where(property => !property.IsDefined(typeof(HideInInspectorAttribute), false))
            .Where(property => !IdentityProperties.Contains(property.Name))
            .Where(property => KindOf(property.PropertyType) is not null)
            .ToArray());
    }

    /// <summary>Reads every editable property of a data asset.</summary>
    /// <param name="asset">The asset.</param>
    public static IReadOnlyList<PropertySnapshot> Read(ScriptableObject asset)
    {
        ArgumentNullException.ThrowIfNull(asset);

        List<PropertySnapshot> properties = [];
        IReadOnlyDictionary<string, string> defaults = Defaults(asset.GetType());

        foreach (PropertyInfo property in Editable(asset.GetType()))
        {
            if (Read(asset, property, defaults) is { } snapshot)
            {
                properties.Add(snapshot);
            }
        }

        return properties;
    }

    /// <summary>The default of every editable property of a data-asset type, as text, keyed by property name.</summary>
    /// <param name="assetType">A concrete <see cref="ScriptableObject"/> type.</param>
    public static IReadOnlyDictionary<string, string> Defaults(Type assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);

        return DefaultsCache.GetOrAdd(assetType, BuildDefaults);
    }

    /// <summary>Reads one property, or null when it is not one the inspector shows.</summary>
    /// <param name="asset">The asset.</param>
    /// <param name="propertyName">Property name.</param>
    public static PropertySnapshot? Read(ScriptableObject asset, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(asset);

        PropertyInfo? property = Editable(asset.GetType())
            .FirstOrDefault(candidate => String.Equals(candidate.Name, propertyName, StringComparison.Ordinal));

        return property is null ? null : Read(asset, property, Defaults(asset.GetType()));
    }

    /// <summary>
    /// Reads one property as the text an edit would send back. The asset's <see cref="ScriptableObject.Name"/>
    /// is included even though the list view draws it in the header: the header's rename field is an edit
    /// like any other.
    /// </summary>
    /// <param name="asset">The asset.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The value as text.</param>
    /// <returns>False when the asset has no such property.</returns>
    public static bool TryReadText(ScriptableObject asset, string propertyName, out string text)
    {
        if (String.Equals(propertyName, nameof(ScriptableObject.Name), StringComparison.Ordinal))
        {
            text = asset.Name ?? string.Empty;
            return true;
        }

        if (Read(asset, propertyName) is { } snapshot)
        {
            text = snapshot.Text;
            return true;
        }

        text = string.Empty;
        return false;
    }

    /// <summary>Writes a property from the text an edit carries.</summary>
    /// <param name="asset">The asset to change.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The new value, in the format <see cref="PropertySnapshot.Text"/> uses.</param>
    /// <param name="error">Why the text was rejected, or null.</param>
    /// <returns>True when the property now holds the value.</returns>
    public static bool TryApply(ScriptableObject asset, string propertyName, string text, out string? error)
    {
        ArgumentNullException.ThrowIfNull(asset);

        if (String.Equals(propertyName, nameof(ScriptableObject.Name), StringComparison.Ordinal))
        {
            string name = (text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                error = "The name cannot be empty.";
                return false;
            }

            asset.Name = name;
            asset.OnValidate();
            error = null;
            return true;
        }

        PropertyInfo? property = Editable(asset.GetType())
            .FirstOrDefault(candidate => String.Equals(candidate.Name, propertyName, StringComparison.Ordinal));

        if (property is null)
        {
            error = $"'{asset.GetType().Name}' has no editable property named '{propertyName}'.";
            return false;
        }

        string trimmed = (text ?? string.Empty).Trim();
        PropertyKind? kind = KindOf(property.PropertyType);

        switch (kind)
        {
            case PropertyKind.Text:
                property.SetValue(asset, trimmed);
                asset.OnValidate();
                error = null;
                return true;

            case PropertyKind.Boolean:
                if (!Boolean.TryParse(trimmed, out bool flag))
                {
                    error = $"'{property.Name}' is a toggle, so it wants true or false, not '{text}'.";
                    return false;
                }

                property.SetValue(asset, flag);
                asset.OnValidate();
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

                property.SetValue(asset, parsed);
                asset.OnValidate();
                error = null;
                return true;

            case PropertyKind.Integer:
            case PropertyKind.Number:
            case PropertyKind.Vector2:
            case PropertyKind.Vector3:
            case PropertyKind.Vector4:
            {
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

                property.SetValue(asset, kind switch
                {
                    PropertyKind.Integer => property.PropertyType == typeof(LayerMask)
                        ? (object)new LayerMask((int)MathF.Round(numbers[0]))
                        : (int)MathF.Round(numbers[0]),
                    PropertyKind.Number => numbers[0],
                    _ => BuildValue(property.PropertyType, numbers)
                });
                asset.OnValidate();
                error = null;
                return true;
            }

            case PropertyKind.Numbers:
            {
                string[] items = trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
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
                    asset,
                    property.PropertyType == typeof(List<float>) ? new List<float>(values) : values);
                asset.OnValidate();
                error = null;
                return true;
            }

            case PropertyKind.ObjectReference:
                if (!ObjectReferenceResolver.TryResolveToken(
                        property.PropertyType,
                        trimmed,
                        candidates: null,
                        ProjectFiles.ProjectRoot,
                        out object? resolved,
                        out error))
                {
                    return false;
                }

                property.SetValue(asset, resolved);
                asset.OnValidate();
                error = null;
                return true;

            default:
                error = $"'{property.Name}' is a {property.PropertyType.Name}, which the inspector cannot edit.";
                return false;
        }
    }

    private static PropertyKind? KindOf(Type type)
    {
        if (type == typeof(string))
        {
            return PropertyKind.Text;
        }

        if (type == typeof(bool))
        {
            return PropertyKind.Boolean;
        }

        if (type == typeof(int) || type == typeof(LayerMask))
        {
            return PropertyKind.Integer;
        }

        if (type == typeof(float))
        {
            return PropertyKind.Number;
        }

        if (type.IsEnum)
        {
            return PropertyKind.Choice;
        }

        if (type == typeof(Vector2))
        {
            return PropertyKind.Vector2;
        }

        if (type == typeof(Vector3))
        {
            return PropertyKind.Vector3;
        }

        if (type == typeof(Vector4))
        {
            return PropertyKind.Vector4;
        }

        if (ObjectReferenceResolver.IsReferenceType(type))
        {
            return PropertyKind.ObjectReference;
        }

        return IsFloatList(type) ? PropertyKind.Numbers : null;
    }

    private static bool IsFloatList(Type type) => type == typeof(float[]) || type == typeof(List<float>);

    private static object? ParseChoice(Type type, string name) =>
        Enum.GetNames(type).Contains(name, StringComparer.Ordinal) ? Enum.Parse(type, name) : null;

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

    private static PropertySnapshot? Read(
        ScriptableObject asset, PropertyInfo property, IReadOnlyDictionary<string, string> defaults)
    {
        if (Read(asset, property) is not { } snapshot)
        {
            return null;
        }

        return defaults.TryGetValue(property.Name, out string? text) ? snapshot with { DefaultText = text } : snapshot;
    }

    private static IReadOnlyDictionary<string, string> BuildDefaults(Type assetType)
    {
        Dictionary<string, string> defaults = [];

        ScriptableObject? instance;
        try
        {
            instance = Activator.CreateInstance(assetType) as ScriptableObject;
        }
        catch (Exception)
        {
            return defaults;
        }

        if (instance is null)
        {
            return defaults;
        }

        foreach (PropertyInfo property in Editable(assetType))
        {
            try
            {
                if (Read(instance, property, NoDefaults) is { } snapshot)
                {
                    defaults[property.Name] = snapshot.Text;
                }
            }
            catch (Exception)
            {
                // A getter that throws on a bare instance: that property keeps no default.
            }
        }

        return defaults;
    }

    private static PropertySnapshot? Read(ScriptableObject asset, PropertyInfo property)
    {
        PropertyKind? kind = KindOf(property.PropertyType);
        if (kind is null)
        {
            return null;
        }

        object? value = property.GetValue(asset);
        if (kind == PropertyKind.ObjectReference)
        {
            return ObjectReferenceSnapshot(property, value);
        }

        if (value is null)
        {
            return null;
        }

        RangeAttribute? range = property.GetCustomAttribute<RangeAttribute>();
        bool isColor = property.GetCustomAttribute<ColorUsageAttribute>() is not null;
        int intValue = value is LayerMask mask ? mask.Value : (kind == PropertyKind.Integer ? (int)value : 0);

        return kind switch
        {
            PropertyKind.Text => new PropertySnapshot(property.Name, kind.Value, (string)value, [], [], range?.Min, range?.Max),
            PropertyKind.Boolean => new PropertySnapshot(
                property.Name, kind.Value, (bool)value ? "true" : "false", [], [], range?.Min, range?.Max),
            PropertyKind.Choice => new PropertySnapshot(
                property.Name, kind.Value, value.ToString() ?? string.Empty, [], Enum.GetNames(property.PropertyType),
                range?.Min, range?.Max),
            PropertyKind.Integer => new PropertySnapshot(
                property.Name, kind.Value, Format(intValue.ToString(CultureInfo.InvariantCulture)), [intValue], [],
                range?.Min, range?.Max),
            PropertyKind.Number => new PropertySnapshot(
                property.Name, kind.Value, Format(Number((float)value)), [(float)value], [], range?.Min, range?.Max),
            PropertyKind.Vector2 => new PropertySnapshot(
                property.Name, kind.Value, Format(Number(((Vector2)value).X), Number(((Vector2)value).Y)),
                [((Vector2)value).X, ((Vector2)value).Y], [], range?.Min, range?.Max),
            PropertyKind.Vector4 => new PropertySnapshot(
                property.Name, kind.Value,
                Format(Number(((Vector4)value).X), Number(((Vector4)value).Y), Number(((Vector4)value).Z), Number(((Vector4)value).W)),
                [((Vector4)value).X, ((Vector4)value).Y, ((Vector4)value).Z, ((Vector4)value).W], [], range?.Min, range?.Max, isColor),
            PropertyKind.Numbers => NumbersSnapshot(property, value, range),
            _ => new PropertySnapshot(
                property.Name, kind.Value,
                Format(Number(((Vector3)value).X), Number(((Vector3)value).Y), Number(((Vector3)value).Z)),
                [((Vector3)value).X, ((Vector3)value).Y, ((Vector3)value).Z], [], range?.Min, range?.Max, isColor)
        };
    }

    private static PropertySnapshot ObjectReferenceSnapshot(PropertyInfo property, object? value)
    {
        string token = ObjectReferenceResolver.FormatToken(value);
        (IReadOnlyList<string> tokens, IReadOnlyList<string> labels) = ObjectReferenceResolver.BuildChoices(
            property.PropertyType,
            sceneObjects: null,
            ProjectFiles.ProjectRoot);

        if (token.Length > 0 && !tokens.Contains(token, StringComparer.Ordinal))
        {
            List<string> extendedTokens = [.. tokens, token];
            List<string> extendedLabels = [.. labels, ObjectReferenceResolver.FormatDisplayLabel(value, property.PropertyType)];
            tokens = extendedTokens;
            labels = extendedLabels;
        }

        return new PropertySnapshot(
            property.Name,
            PropertyKind.ObjectReference,
            token,
            [],
            tokens,
            ChoiceLabels: labels);
    }

    private static PropertySnapshot NumbersSnapshot(PropertyInfo property, object value, RangeAttribute? range)
    {
        IEnumerable<float> elements = value switch
        {
            float[] array => array,
            List<float> list => list,
            _ => []
        };

        float[] numbers = [.. elements];

        return new PropertySnapshot(
            property.Name,
            PropertyKind.Numbers,
            String.Join(", ", numbers.Select(Number)),
            numbers,
            [],
            range?.Min,
            range?.Max);
    }

    private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Format(params string[] parts) => String.Join(", ", parts);
}
