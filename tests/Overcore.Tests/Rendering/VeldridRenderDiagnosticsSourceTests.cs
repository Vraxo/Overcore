using AwesomeAssertions;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The Veldrid backend's half of <c>docs/render-diagnostics.md</c>: the debug channel the fragment stage branches on
/// and the counters the colour pass publishes. Both are source-pinned the way <see cref="VeldridPbrSourceTests"/> pins
/// the PBR bindings — the shader is a string and the counters are four increments, so nothing else would notice a
/// channel silently going missing.
/// </summary>
public class VeldridRenderDiagnosticsSourceTests
{
    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Overcore.slnx")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }

    [Fact]
    public void VeldridSceneShaderHonoursEveryDebugChannel()
    {
        string source = RendererUnit.Veldrid(RepositoryRoot());

        // The uniform rides the lighting block, which the upload sizes to match.
        source.Should().Contain("vec4 DebugSettings;");
        source.Should().Contain("data[7] = new Vector4((float)RenderDiagnostics.View, 0f, 0f, 0f);");
        source.Should().Contain("new Vector4[8]");

        // Channels 1-8 answer; 9 is the wireframe view, which this backend leaves to the shading path.
        source.Should().Contain("vec3 debugColor = base.rgb;");
        foreach (int channel in new[] { 2, 3, 4, 5, 6, 7, 8 })
        {
            source.Should().Contain($"channel == {channel}");
        }

        // The debug block sits ahead of the lightmap's early return: a lightmapped surface has to answer the same
        // question a lit one does, or the view is a lie about most of a baked scene.
        int debugBlock = source.IndexOf("if (DebugSettings.x > 0.5)", StringComparison.Ordinal);
        int lightmapReturn = source.IndexOf("if (!mixedLightmap)", StringComparison.Ordinal);
        debugBlock.Should().BeGreaterThan(-1);
        lightmapReturn.Should().BeGreaterThan(-1);
        debugBlock.Should().BeLessThan(lightmapReturn);
    }

    [Fact]
    public void VeldridColourPassCountsWhatItDraws()
    {
        string source = RendererUnit.Veldrid(RepositoryRoot());

        // Three colour-pass draw sites: the script run, the instanced run and the per-material draw.
        int countCalls = source.Split("CountDraw((uint)").Length - 1;
        countCalls.Should().Be(3);

        // Reset with the pass, published when it finishes — and published after the draws, not before.
        int reset = source.IndexOf("_drawCalls = 0;", StringComparison.Ordinal);
        int publish = source.IndexOf("RenderDiagnostics.LastFrame = new FrameCounters(", StringComparison.Ordinal);
        int lastDraw = source.LastIndexOf("commandList.DrawIndexed(", StringComparison.Ordinal);
        reset.Should().BeGreaterThan(-1);
        publish.Should().BeGreaterThan(-1);
        reset.Should().BeLessThan(publish);
        publish.Should().BeLessThan(lastDraw);
    }

    [Fact]
    public void VeldridLightingUploadCarriesTheDebugChannel()
    {
        string source = RendererUnit.Veldrid(RepositoryRoot());
        source.Should().Contain("UploadLighting");
        source.Should().Contain("RenderDiagnostics.View");
    }
}
