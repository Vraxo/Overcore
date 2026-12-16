using AwesomeAssertions;
using Xunit;

namespace Overcore.Tests.Rendering;

public class UITextBaselineTests
{
    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Overcore.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }

    [Fact]
    public void BothUiRenderersOffsetBaselineRelativeGlyphsFromTheLineTop()
    {
        string root = RepositoryRoot();
        string veldridText = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "VeldridUITextRenderer.cs"));
        string openGlText = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "OpenTK", "OpenGLUIRenderer.cs"));
        string veldridFonts = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "VeldridFontAtlas.cs"));
        string openGlFonts = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "OpenTK", "ImGuiController.cs"));

        veldridText.Should().Contain("GetFontAscent(text.FontName)").And.Contain("fontAscent * glyphScale");
        openGlText.Should().Contain("GetFontAscent(text.FontName)").And.Contain("fontAscent * glyphScale");
        veldridFonts.Should().Contain("GetFontAscent(string? fontName) => GetFont(fontName).Ascent");
        openGlFonts.Should().Contain("GetFontAscent(string? fontName) => GetFont(fontName).Ascent");
    }
}
