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

/// <summary>Produces inspector snapshots and cached component defaults from reflected component values.</summary>
internal static class ComponentPropertyReader
{
    // What a reset puts back: the value a freshly constructed component of the type has, which is the rule the
    // ImGui inspector's reset button follows (Activator.CreateInstance, then read the property). Cached per type
    // because the snapshot is rebuilt every frame and constructing a component is not free.
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, string>> DefaultsCache = new();

    // Handed to the readers that build the cache: the defaults of a default instance are what is being computed.
    private static readonly IReadOnlyDictionary<string, string> NoDefaults = new Dictionary<string, string>();
    /// <summary>Reads every editable property of a component.</summary>
    /// <param name="component">The component.</param>
    internal static IReadOnlyList<PropertySnapshot> Read(Component component)
    {
        ArgumentNullException.ThrowIfNull(component);

        List<PropertySnapshot> properties = [];
        IReadOnlyDictionary<string, string> defaults = Defaults(component.GetType());

        foreach (PropertyInfo property in ComponentPropertyMetadata.Editable(component.GetType()))
        {
            if (Read(component, property, defaults) is { } snapshot)
            {
                properties.Add(snapshot);
            }
        }

        return properties;
    }

    /// <summary>The default of every editable property of a component type, as text, keyed by property name.</summary>
    /// <param name="componentType">A concrete <see cref="Component"/> type.</param>
    /// <remarks>
    /// The defaults come from one instance constructed the way the Add menu constructs a component, so they are
    /// the values its own initialisers write. A type that cannot be constructed that way has no defaults, and its
    /// properties offer no reset button rather than a wrong value.
    /// </remarks>
    internal static IReadOnlyDictionary<string, string> Defaults(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        return DefaultsCache.GetOrAdd(componentType, BuildDefaults);
    }

    /// <summary>Reads the value a freshly constructed component of this type has for one property.</summary>
    /// <param name="componentType">A concrete <see cref="Component"/> type.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The default, in the format an edit sends.</param>
    /// <returns>False when the type has no default for that property.</returns>
    internal static bool TryReadDefaultText(Type componentType, string propertyName, out string text)
    {
        if (Defaults(componentType).TryGetValue(propertyName, out string? value))
        {
            text = value;
            return true;
        }

        text = string.Empty;
        return false;
    }

    /// <summary>Reads one property, or null when it is not one the inspector shows.</summary>
    /// <param name="component">The component.</param>
    /// <param name="propertyName">Property name.</param>
    internal static PropertySnapshot? Read(Component component, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(component);

        PropertyInfo? property = ComponentPropertyMetadata.Editable(component.GetType())
            .FirstOrDefault(candidate => String.Equals(candidate.Name, propertyName, StringComparison.Ordinal));

        return property is null ? null : Read(component, property, Defaults(component.GetType()));
    }

    /// <summary>Reads one property as the text an edit would send back.</summary>
    /// <param name="component">The component.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The value as text.</param>
    /// <returns>False when the component has no such editable property.</returns>
    internal static bool TryReadText(Component component, string propertyName, out string text)
    {
        if (Read(component, propertyName) is { } snapshot)
        {
            text = snapshot.Text;
            return true;
        }

        text = string.Empty;
        return false;
    }
    /// <summary>Reads one property and states the default it would be reset to, when its type has one.</summary>
    private static PropertySnapshot? Read(
        Component component, PropertyInfo property, IReadOnlyDictionary<string, string> defaults)
    {
        if (Read(component, property) is not { } snapshot)
        {
            return null;
        }

        return defaults.TryGetValue(property.Name, out string? text) ? snapshot with { DefaultText = text } : snapshot;
    }

    /// <summary>Reads every editable property of a default instance, as the text a reset would write.</summary>
    private static IReadOnlyDictionary<string, string> BuildDefaults(Type componentType)
    {
        Dictionary<string, string> defaults = [];

        Component? instance;

        try
        {
            instance = Activator.CreateInstance(componentType) as Component;
        }
        catch (Exception)
        {
            // No parameterless constructor, or one that cannot run without a file: nothing to reset to.
            return defaults;
        }

        if (instance is null)
        {
            return defaults;
        }

        foreach (PropertyInfo property in ComponentPropertyMetadata.Editable(componentType))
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

    private static PropertySnapshot? Read(Component component, PropertyInfo property)
    {
        PropertyKind? kind = ComponentPropertyMetadata.KindOf(property.PropertyType);
        if (kind is null)
        {
            return null;
        }

        object? value = property.GetValue(component);
        if (kind == PropertyKind.ObjectReference)
        {
            return ObjectReferenceSnapshot(component, property, value);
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

            // A list has no fixed arity, so both the text and Components carry every element. Components is what a
            // vector row draws one field per entry of; the text field is what carries an edit, because a list whose
            // length is data cannot be edited a field at a time without deciding what a new element means.
            PropertyKind.Numbers => NumbersSnapshot(property, value, range),

            _ => new PropertySnapshot(
                property.Name, kind.Value,
                Format(Number(((Vector3)value).X), Number(((Vector3)value).Y), Number(((Vector3)value).Z)),
                [((Vector3)value).X, ((Vector3)value).Y, ((Vector3)value).Z], [], range?.Min, range?.Max, isColor)
        };
    }

    private static PropertySnapshot ObjectReferenceSnapshot(Component component, PropertyInfo property, object? value)
    {
        string token = ObjectReferenceResolver.FormatToken(value);
        (IReadOnlyList<string> tokens, IReadOnlyList<string> labels) = ObjectReferenceResolver.BuildChoices(
            property.PropertyType,
            ComponentObjectReferenceContext.CollectCandidateObjects(component),
            ProjectFiles.ProjectRoot);

        // Ensure the currently assigned value is always selectable/displayable even if detached or from an unloaded root.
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
    /// <summary>One <see cref="PropertyKind.Numbers"/> row: every element, as text and as floats.</summary>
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
