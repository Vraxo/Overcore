using Overcore.Attributes;
using Overcore.Components;
using System.Reflection;

namespace OvercoreEditorSession;

/// <summary>The kinds of value the inspector knows how to draw and edit.</summary>
public enum PropertyKind
{
    /// <summary>A string.</summary>
    Text,

    /// <summary>A float; <see cref="PropertySnapshot.Minimum"/> and <see cref="PropertySnapshot.Maximum"/> are set when it has a range.</summary>
    Number,

    /// <summary>An integer.</summary>
    Integer,

    /// <summary>A toggle.</summary>
    Boolean,

    /// <summary>One name from <see cref="PropertySnapshot.Choices"/>, i.e. an enum.</summary>
    Choice,

    /// <summary>Two floats.</summary>
    Vector2,

    /// <summary>Three floats; <see cref="PropertySnapshot.IsColor"/> marks a colour.</summary>
    Vector3,

    /// <summary>Four floats; <see cref="PropertySnapshot.IsColor"/> marks an RGBA colour.</summary>
    Vector4,

    /// <summary>
    /// A list of floats, of any length, written and read as comma-separated numbers. The inspector did not have a
    /// list before, and it needs one for the same reason the serializer does: a value whose length is data rather than
    /// a type. Drawn and edited through the text field, which is what an edit command carries anyway.
    /// </summary>
    Numbers,

    /// <summary>
    /// A reference to a scene <see cref="GameObject"/>, <see cref="Transform"/>, <see cref="Component"/> (including
    /// <see cref="Script"/>), or a project <see cref="PrefabAsset"/>. <see cref="PropertySnapshot.Choices"/> holds
    /// candidate tokens and <see cref="PropertySnapshot.ChoiceLabels"/> holds the matching human-readable labels.
    /// </summary>
    ObjectReference
}

/// <summary>
/// One editable property of a component, flattened for the inspector.
/// </summary>
/// <param name="Name">Property name, which the edit command quotes back.</param>
/// <param name="Kind">How to draw it.</param>
/// <param name="Text">
/// The value in the format an edit sends back: the string itself, <c>true</c>/<c>false</c>, an enum name, or
/// the components separated by ", ". Kept as text because that is what the UI collects and what a command
/// carries; parsing happens once, on the render thread.
/// </param>
/// <param name="Components">Numeric components: none for text, toggle and choice; one or more otherwise.</param>
/// <param name="Minimum">Range lower bound, when the property declares one.</param>
/// <param name="Maximum">Range upper bound, when the property declares one.</param>
/// <param name="IsColor">True when a <see cref="Vector3"/> is marked <see cref="ColorUsageAttribute"/>.</param>
/// <param name="Choices">Enum names, for <see cref="PropertyKind.Choice"/>, or reference tokens for <see cref="PropertyKind.ObjectReference"/>.</param>
/// <param name="DefaultText">
/// The value a freshly constructed component of this type has, in the same format as <paramref name="Text"/>, or
/// null when the type cannot be constructed and so has no default to offer. The reset button restores it.
/// </param>
/// <param name="ChoiceLabels">Optional display labels parallel to <paramref name="Choices"/> (used by <see cref="PropertyKind.ObjectReference"/>).</param>
public sealed record PropertySnapshot(
    string Name,
    PropertyKind Kind,
    string Text,
    IReadOnlyList<float> Components,
    IReadOnlyList<string> Choices,
    float? Minimum = null,
    float? Maximum = null,
    bool IsColor = false,
    string? DefaultText = null,
    IReadOnlyList<string>? ChoiceLabels = null)
{
    /// <summary>True when a toggle is on, so markup can bind it without comparing strings.</summary>
    public bool IsOn => String.Equals(Text, "true", StringComparison.Ordinal);

    /// <summary>
    /// True when the property differs from the value a new component would have, which is when resetting it does
    /// something. Compared as text, because that is what an edit carries and what the field shows.
    /// </summary>
    public bool CanReset => DefaultText is not null && !String.Equals(Text, DefaultText, StringComparison.Ordinal);

    /// <summary>
    /// True when the declared range is one a slider can show. <c>[Range(0, float.MaxValue)]</c> (Light's
    /// intensity) is a clamp, not a slider, so such a property keeps the plain number field.
    /// </summary>
    public bool HasBoundedRange =>
        TryGetRange(out float minimum, out float maximum) &&
        Single.IsFinite(maximum) && maximum - minimum < 1_000_000f;

    /// <summary>The declared bounds, when the property declares both.</summary>
    /// <param name="minimum">Lower bound, or 0 when there is none.</param>
    /// <param name="maximum">Upper bound, or 0 when there is none.</param>
    public bool TryGetRange(out float minimum, out float maximum)
    {
        minimum = Minimum ?? 0f;
        maximum = Maximum ?? 0f;

        return Minimum is not null && Maximum is not null;
    }

    /// <summary>
    /// Per-pixel speed for dragging the value horizontally, mirroring the ImGui inspector: 0.01 for a plain
    /// float (its <c>DragFloat</c>), the spread of a bounded range over 200 pixels (so a 0…1 volume does not
    /// jump from end to end in ten), 1 for an integer (its <c>DragInt</c>), 0.1 for one vector component
    /// (its <c>DragFloat3</c>) and a 0…1 colour step of 1/255 for a colour (its <c>ColorEdit3</c>).
    /// </summary>
    public float DragSpeed => Kind switch
    {
        PropertyKind.Integer => 1f,
        PropertyKind.Number when HasBoundedRange && TryGetRange(out float minimum, out float maximum)
            => (maximum - minimum) / 200f,
        PropertyKind.Number => 0.01f,

        // A split boundary is a fraction of the shadow distance and wants finer steps than a metre-scale field.
        PropertyKind.Numbers => 0.001f,
        PropertyKind.Vector3 when IsColor => 1f / 255f,
        PropertyKind.Vector4 when IsColor => 1f / 255f,
        _ => 0.1f
    };
}

/// <summary>
/// The reflection bridge between a live <see cref="Component"/> and the inspector: which properties it shows,
/// how to read one as text, and how to write one back from text.
/// </summary>
/// <remarks>
/// <para>
/// The rules are the ImGui inspector's (<c>DefaultInspector</c>, <c>PropertyDrawer</c>), so both windows list
/// the same properties in the same order: public instance properties with a getter and a setter, minus
/// <see cref="HideInInspectorAttribute"/>.
/// </para>
/// <para>
/// Reading and writing both go through text, because the UI is a text form and a command is a message; the
/// value is parsed exactly once, on the render thread, where a failure is a logged line rather than an
/// exception in a render.
/// </para>
/// </remarks>
public static class ComponentProperties
{
    /// <summary>The properties the inspector shows for a component type, in declaration order.</summary>
    /// <param name="componentType">A concrete <see cref="Component"/> type.</param>
    public static IReadOnlyList<PropertyInfo> Editable(Type componentType) =>
        ComponentPropertyMetadata.Editable(componentType);

    /// <summary>Reads every editable property of a component.</summary>
    /// <param name="component">The component.</param>
    public static IReadOnlyList<PropertySnapshot> Read(Component component) =>
        ComponentPropertyReader.Read(component);

    /// <summary>The default of every editable property of a component type, as text, keyed by property name.</summary>
    /// <param name="componentType">A concrete <see cref="Component"/> type.</param>
    /// <remarks>
    /// The defaults come from one instance constructed the way the Add menu constructs a component, so they are
    /// the values its own initialisers write. A type that cannot be constructed that way has no defaults, and its
    /// properties offer no reset button rather than a wrong value.
    /// </remarks>
    public static IReadOnlyDictionary<string, string> Defaults(Type componentType) =>
        ComponentPropertyReader.Defaults(componentType);

    /// <summary>Reads the value a freshly constructed component of this type has for one property.</summary>
    /// <param name="componentType">A concrete <see cref="Component"/> type.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The default, in the format an edit sends.</param>
    /// <returns>False when the type has no default for that property.</returns>
    public static bool TryReadDefaultText(Type componentType, string propertyName, out string text) =>
        ComponentPropertyReader.TryReadDefaultText(componentType, propertyName, out text);

    /// <summary>Reads one property, or null when it is not one the inspector shows.</summary>
    /// <param name="component">The component.</param>
    /// <param name="propertyName">Property name.</param>
    public static PropertySnapshot? Read(Component component, string propertyName) =>
        ComponentPropertyReader.Read(component, propertyName);

    /// <summary>Reads one property as the text an edit would send back.</summary>
    /// <param name="component">The component.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The value as text.</param>
    /// <returns>False when the component has no such editable property.</returns>
    public static bool TryReadText(Component component, string propertyName, out string text) =>
        ComponentPropertyReader.TryReadText(component, propertyName, out text);

    /// <summary>Writes a property from the text an edit carries.</summary>
    /// <param name="component">The component to change.</param>
    /// <param name="propertyName">Property name.</param>
    /// <param name="text">The new value, in the format <see cref="PropertySnapshot.Text"/> uses.</param>
    /// <param name="error">Why the text was rejected, or null.</param>
    /// <returns>True when the property now holds the value.</returns>
    public static bool TryApply(Component component, string propertyName, string text, out string? error) =>
        ComponentPropertyEditor.TryApply(component, propertyName, text, out error);
}
