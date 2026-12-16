using Overcore;
using Overcore.Components;
using Overcore.Rendering.UI;
using System.Numerics;
using System.Text;

namespace Overcore.Core;

/// <summary>Builds glyph geometry and measures shaped text for the Veldrid UI renderer.</summary>
internal sealed class VeldridUITextRenderer
{
    private const float InputTextPadding = 8f;
    private readonly VeldridFontAtlas _fontAtlas;

    public VeldridUITextRenderer(VeldridFontAtlas fontAtlas) => _fontAtlas = fontAtlas;

    internal RectF? AppendText(List<VeldridUIRenderer.Vertex> vertices, UIElement element, Text text, int width, int height,
        string? contentOverride, Vector3? colorOverride, int? caretIndex, bool forceSingleLine, InputField? inputField = null)
    {
        string content = contentOverride ?? text.Content;
        if ((String.IsNullOrEmpty(content) && !caretIndex.HasValue) || !float.IsFinite(text.FontSize)
            || text.FontSize <= 0f || !float.IsFinite(text.Alpha) || text.Alpha <= 0f)
        {
            return null;
        }

        float canvasScale = element.Canvas.GetScale(width, height);
        float glyphScale = text.FontSize * canvasScale / MathF.Max(1f, _fontAtlas.GetFontPixelSize(text.FontName));
        float fontAscent = _fontAtlas.GetFontAscent(text.FontName);
        float characterSpacing = float.IsFinite(text.CharacterSpacing) ? text.CharacterSpacing * canvasScale : 0f;
        float lineSpacing = float.IsFinite(text.LineSpacing) ? text.LineSpacing * canvasScale : 0f;
        float lineAdvance = text.FontSize * canvasScale + lineSpacing;
        IReadOnlyList<string> lines = text.Wrap && !forceSingleLine
            ? TextLayout.Wrap(content, element.Rect.Width,
                line => MeasureLine(line, text.FontName, glyphScale, characterSpacing, text.Direction))
            : content.Replace("\r", String.Empty).Split('\n');
        VisualTextLine[] visualLines = lines.Select(line => ArabicTextLayout.ShapeLine(line, text.Direction)).ToArray();
        float[] lineWidths = visualLines.Select(line => MeasureLine(line, text.FontName, glyphScale, characterSpacing)).ToArray();
        float blockHeight = lines.Count == 0 ? 0f : text.FontSize * canvasScale + (lines.Count - 1) * lineAdvance;
        float verticalOffset = text.VerticalAlignment switch
        {
            VerticalTextAlignment.Middle => (element.Rect.Height - blockHeight) * 0.5f,
            VerticalTextAlignment.Bottom => element.Rect.Height - blockHeight,
            _ => 0f
        };
        Vector3 color = Vector3.Clamp(colorOverride ?? text.Color, Vector3.Zero, Vector3.One);
        float alpha = Math.Clamp(text.Alpha, 0f, 1f);
        float inputTextOffset = 0f;
        if (inputField is not null && visualLines.Length > 0)
        {
            float currentCaretOffset = visualLines[0].GetCaretOffset(inputField.CaretPosition,
                cluster => MeasureGlyphSequence(cluster, text.FontName, glyphScale, characterSpacing), characterSpacing);
            inputField.EnsureCaretVisible(currentCaretOffset, element.Rect.Width - InputTextPadding * 2f, lineWidths[0]);
            inputTextOffset = InputTextPadding - inputField.ScrollOffset;
        }

        for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            float horizontalOffset = ArabicTextLayout.GetAlignmentOffset(element.Rect.Width, lineWidths[lineIndex],
                text.HorizontalAlignment, visualLines[lineIndex].IsRightToLeft);
            float cursorX = element.Rect.X + horizontalOffset + inputTextOffset;
            // ImFontGlyph Y0/Y1 are baseline-relative; place the baseline one font ascent below the line top.
            float lineTop = element.Rect.Y + verticalOffset + lineIndex * lineAdvance + fontAscent * glyphScale;
            int visibleGlyphs = 0;
            foreach (VisualTextCluster cluster in visualLines[lineIndex].Clusters)
            foreach (Rune codepoint in cluster.Text.EnumerateRunes())
            {
                if (!_fontAtlas.TryGetGlyph(text.FontName, codepoint, out VeldridFontAtlas.Glyph glyph)) continue;
                float x0 = cursorX + glyph.X0 * glyphScale;
                float y0 = lineTop + glyph.Y0 * glyphScale;
                float x1 = cursorX + glyph.X1 * glyphScale;
                float y1 = lineTop + glyph.Y1 * glyphScale;
                if (x1 > x0 && y1 > y0)
                {
                    VeldridUIRenderer.AppendQuad(vertices, new RectF(x0, y0, x1 - x0, y1 - y0),
                        glyph.U0, glyph.V0, glyph.U1, glyph.V1, width, height, new Vector4(color, alpha));
                }
                if (glyph.AdvanceX > 0f)
                {
                    if (visibleGlyphs++ > 0) cursorX += characterSpacing;
                    cursorX += glyph.AdvanceX * glyphScale;
                }
            }
        }

        if (caretIndex is not { } requestedCaret || lines.Count == 0) return null;
        int caret = Math.Clamp(requestedCaret, 0, lines[0].Length);
        float caretOffset = ArabicTextLayout.GetAlignmentOffset(element.Rect.Width, lineWidths[0],
            text.HorizontalAlignment, visualLines[0].IsRightToLeft);
        float visualCaretOffset = visualLines[0].GetCaretOffset(caret,
            cluster => MeasureGlyphSequence(cluster, text.FontName, glyphScale, characterSpacing), characterSpacing);
        float caretX = element.Rect.X + caretOffset + inputTextOffset + visualCaretOffset;
        return new RectF(caretX, element.Rect.Y + verticalOffset, MathF.Max(1f, canvasScale), text.FontSize * canvasScale);
    }

    internal RectF? GetSelectionRect(UIElement element, Text text, InputField inputField, int width, int height)
    {
        if (!inputField.HasSelection) return null;
        float canvasScale = element.Canvas.GetScale(width, height);
        float glyphScale = text.FontSize * canvasScale / MathF.Max(1f, _fontAtlas.GetFontPixelSize(text.FontName));
        float characterSpacing = text.CharacterSpacing * canvasScale;
        VisualTextLine line = ArabicTextLayout.ShapeLine(inputField.Value, text.Direction);
        float lineWidth = MeasureLine(line, text.FontName, glyphScale, characterSpacing);
        float caretOffset = line.GetCaretOffset(inputField.CaretPosition,
            cluster => MeasureGlyphSequence(cluster, text.FontName, glyphScale, characterSpacing), characterSpacing);
        inputField.EnsureCaretVisible(caretOffset, element.Rect.Width - InputTextPadding * 2f, lineWidth);
        float first = line.GetCaretOffset(inputField.SelectionStart,
            cluster => MeasureGlyphSequence(cluster, text.FontName, glyphScale, characterSpacing), characterSpacing);
        float second = line.GetCaretOffset(inputField.SelectionEnd,
            cluster => MeasureGlyphSequence(cluster, text.FontName, glyphScale, characterSpacing), characterSpacing);
        float alignment = ArabicTextLayout.GetAlignmentOffset(element.Rect.Width, lineWidth,
            text.HorizontalAlignment, line.IsRightToLeft);
        float blockHeight = text.FontSize * canvasScale;
        float verticalOffset = text.VerticalAlignment switch
        {
            VerticalTextAlignment.Middle => (element.Rect.Height - blockHeight) * 0.5f,
            VerticalTextAlignment.Bottom => element.Rect.Height - blockHeight,
            _ => 0f
        };
        return new RectF(element.Rect.X + alignment + InputTextPadding - inputField.ScrollOffset + MathF.Min(first, second),
            element.Rect.Y + verticalOffset, MathF.Abs(second - first), blockHeight);
    }

    private float MeasureLine(string line, string? fontName, float glyphScale, float characterSpacing,
        TextDirection direction = TextDirection.Auto) =>
        MeasureLine(ArabicTextLayout.ShapeLine(line, direction), fontName, glyphScale, characterSpacing);

    private float MeasureLine(VisualTextLine line, string? fontName, float glyphScale, float characterSpacing)
    {
        float width = 0f;
        int visibleGlyphs = 0;
        foreach (VisualTextCluster cluster in line.Clusters)
        foreach (Rune codepoint in cluster.Text.EnumerateRunes())
        {
            if (_fontAtlas.TryGetGlyph(fontName, codepoint, out VeldridFontAtlas.Glyph glyph)
                && glyph.AdvanceX > 0f)
            {
                width += glyph.AdvanceX * glyphScale;
                visibleGlyphs++;
            }
        }
        return width + Math.Max(0, visibleGlyphs - 1) * characterSpacing;
    }

    private float MeasureGlyphSequence(string text, string? fontName, float glyphScale, float characterSpacing)
    {
        float width = 0f;
        int visibleGlyphs = 0;
        foreach (Rune codepoint in text.EnumerateRunes())
        {
            if (_fontAtlas.TryGetGlyph(fontName, codepoint, out VeldridFontAtlas.Glyph glyph)
                && glyph.AdvanceX > 0f)
            {
                if (visibleGlyphs++ > 0) width += characterSpacing;
                width += glyph.AdvanceX * glyphScale;
            }
        }
        return width;
    }

}
