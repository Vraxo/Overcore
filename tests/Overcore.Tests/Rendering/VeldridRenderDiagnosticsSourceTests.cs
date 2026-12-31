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

        // The uniform rides the lighting block, which the upload sizes to match: eight vec4s through the
        // debug channel, then the storm's three (colour+density, centre+radius, clock) after it.
        source.Should().Contain("vec4 DebugSettings;");
        source.Should().Contain("vec4 StormColorDensity;");
        source.Should().Contain("data[7] = new Vector4((float)RenderDiagnostics.View, 0f, 0f, 0f);");
        source.Should().Contain("new Vector4[11]");

        // Channels 1-8 answer in the fragment stage; 9 is the wireframe view, which is a fill mode rather than a
        // branch, so the shading path is left alone for it (see the pipeline test below).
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
    public void VeldridWireframeIsAPipelineTwinOfEveryColourState()
    {
        string root = RepositoryRoot();
        string pipelines = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "SceneRendererPipelines.cs"));
        string pass = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "SceneRendererRenderPass.cs"));

        // A Veldrid pipeline bakes its fill mode, so the channel cannot be the one polygon-mode switch OpenGL spends:
        // it is ten twins — opaque, transparent and skinned in both cull modes, plus the instanced pair. A twin that
        // went missing would be a draw that silently stayed solid.
        (pipelines.Split("PolygonFillMode.Wireframe").Length - 1).Should().Be(10);

        // Cooked on first use and only where the device can fill lines at all: ten pipelines at a device call each is
        // a cost a session that never opens the view should not pay, and a device that cannot fill lines needs a
        // warning rather than a channel that draws nothing.
        pipelines.Should().Contain("Features.FillModeWireframe");
        pipelines.Should().Contain("void EnsureWireframe()");

        // Every colour-pass draw asks for the pipeline of its channel, and the twins are built before the first of
        // them — SetPipeline before EnsureWireframe would draw one solid frame on each switch into the view.
        int ensure = pass.IndexOf("EnsureWireframe();", StringComparison.Ordinal);
        int firstSetPipeline = pass.IndexOf("commandList.SetPipeline(", StringComparison.Ordinal);
        ensure.Should().BeGreaterThan(-1);
        ensure.Should().BeLessThan(firstSetPipeline);
        pass.Should().Contain("_renderer.MaterialPipeline(");
        pass.Should().Contain("_renderer.InstancedPipeline(");
        pass.Should().NotContain("_renderer._instancedPipeline");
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
