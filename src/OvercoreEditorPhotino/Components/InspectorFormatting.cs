using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using OvercoreEditorPhotino.Services;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// How the inspector turns a value into what it shows: a number at a fixed precision, a colour as hex, a name
/// as the words Unity would show, and a component as its glyph and theme colour.
/// </summary>
internal static class InspectorFormatting
{
    /// <summary>A number as the inspector shows and sends it: three decimals, invariant, trailing zeros dropped.</summary>
    public static string Format(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>A colour's swatch as <c>#rrggbb</c>, from normalized components.</summary>
    public static string Hex(IReadOnlyList<float> components)
    {
        static int Channel(float value) => (int)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);

        return String.Format(
            CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", Channel(components[0]), Channel(components[1]), Channel(components[2]));
    }

    /// <summary>
    /// Splits a PascalCase property or component name into the words Unity would show. An uppercase letter
    /// followed by a lowercase one starts a word; an acronym such as FOV stays one word. Short connecting
    /// words are lower-cased, so <c>FieldOfView</c> reads "Field of View" rather than "Field Of View".
    /// </summary>
    public static string DisplayName(string name)
    {
        string spaced = Regex.Replace(name, "(?<!^)([A-Z])(?=[a-z])", " $1");
        return Regex.Replace(spaced, @"\b(Of|The|And|To|In|On)\b", match => match.Value.ToLowerInvariant());
    }

    /// <summary>
    /// The Font Awesome glyph and theme colour for each component, from the mapping the hierarchy's rows also
    /// use (<see cref="ComponentGlyphs"/>).
    /// </summary>
    public static (string Glyph, string Color) IconFor(string typeName) => ComponentGlyphs.For(typeName);

    /// <summary>Compiled C# scripts get the script glyph even though their class names are project-specific.</summary>
    public static (string Glyph, string Color) IconFor(Type componentType) => ComponentGlyphs.For(componentType);

    public static string IconClass(string typeName) => IconFor(typeName).Glyph;

    public static string IconClass(Type componentType) => IconFor(componentType).Glyph;

    public static string IconColorClass(string typeName) => IconFor(typeName).Color;

    public static string IconColorClass(Type componentType) => IconFor(componentType).Color;

    /// <summary>A bound as an attribute value: empty means "none", which the drag script reads as no clamp.</summary>
    public static string RangeText(float? bound) => bound is float value ? Format(value) : string.Empty;

    /// <summary>Parses a field's text as a number, in the invariant format edits are sent in.</summary>
    public static bool TryParse(string? text, out float value) =>
        Single.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
