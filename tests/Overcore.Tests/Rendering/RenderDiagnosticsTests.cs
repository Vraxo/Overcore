using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The diagnostics contract: the enum's numbers are the shader's numbers, a frame's counters add up, and the cycle
/// a key binding calls visits every view exactly once and comes home.
/// </summary>
public class RenderDiagnosticsTests
{
    [Fact]
    public void DebugView_NumbersAreTheShaderContract()
    {
        // scene.frag and skin.frag compare uDebugView against these values by number. Inserting a member anywhere
        // but the end would silently change what an existing channel means, so the numbers are pinned here.
        ((int)DebugView.Off).Should().Be(0);
        ((int)DebugView.Albedo).Should().Be(1);
        ((int)DebugView.Normals).Should().Be(2);
        ((int)DebugView.Roughness).Should().Be(3);
        ((int)DebugView.Metallic).Should().Be(4);
        ((int)DebugView.Occlusion).Should().Be(5);
        ((int)DebugView.Shadow).Should().Be(6);
        ((int)DebugView.Emission).Should().Be(7);
        ((int)DebugView.Indirect).Should().Be(8);

        // The rasteriser view, which the shader leaves alone — so it is last, and the shader's chain of compares
        // ends at Indirect rather than at the end of the enum.
        ((int)DebugView.Wireframe).Should().Be(9);
        Enum.GetValues<DebugView>()[^1].Should().Be(DebugView.Wireframe);
    }

    [Fact]
    public void GpuPasses_DescribeMostExpensiveFirstAndNothingWhenUnmeasured()
    {
        RenderDiagnostics.DescribeGpuPasses([]).Should().BeEmpty("a backend without timestamps has no breakdown");

        GpuPassSample[] passes =
        [
            new("shadow", 1.10, 1.20),
            new("scene", 3.40, 3.60),
            new("composite", 0.20, 0.20),
        ];

        RenderDiagnostics.DescribeGpuPasses(passes, maxPasses: 2).Should().Be("scene 3.40 · shadow 1.10");
        RenderDiagnostics.DescribeGpuPasses(passes, maxPasses: 0).Should().BeEmpty();
    }

    [Fact]
    public void DebugView_CycleVisitsEveryViewOnceAndReturnsToOff()
    {
        DebugView original = RenderDiagnostics.View;
        try
        {
            RenderDiagnostics.View = DebugView.Off;
            List<DebugView> seen = [];
            int count = Enum.GetValues<DebugView>().Length;
            for (int i = 0; i < count; i++)
            {
                seen.Add(RenderDiagnostics.Cycle());
            }

            seen.Should().BeEquivalentTo(Enum.GetValues<DebugView>());
            seen[^1].Should().Be(DebugView.Off, "the cycle that started at Off comes home");
            RenderDiagnostics.View.Should().Be(DebugView.Off);

            RenderDiagnostics.View = DebugView.Indirect;
            RenderDiagnostics.IsViewActive.Should().BeTrue();
            RenderDiagnostics.Cycle().Should().Be(DebugView.Wireframe, "the last step of the cycle");
            RenderDiagnostics.View = DebugView.Off;
            RenderDiagnostics.IsViewActive.Should().BeFalse();
            RenderDiagnostics.Describe(DebugView.Off).Should().Be("Off");
        }
        finally
        {
            RenderDiagnostics.View = original;
        }
    }

    [Fact]
    public void FrameCounters_AddUpPerDrawAndPerFrame()
    {
        FrameCounters empty = FrameCounters.Empty;
        empty.DrawCalls.Should().Be(0);
        empty.Triangles.Should().Be(0);
        empty.Instances.Should().Be(0);

        // A plain draw of 100 triangles: one call, one instance. Plus counts triangles — the index-to-triangle
        // division belongs to the renderer's CountDraw, which knows what it is counting.
        FrameCounters one = empty.Plus(100);
        one.Should().Be(new FrameCounters(1, 100, 1));

        // An instanced run: one call, and the instances counted once each.
        FrameCounters run = one.Plus(600, 12);
        run.Should().Be(new FrameCounters(2, 700, 13));

        // Frames add to frames, which is what a benchmark's totals do.
        run.Plus(one).Should().Be(new FrameCounters(3, 800, 14));

        run.ToString().Should().Contain("2 calls").And.Contain("700 tris").And.Contain("13 instances");
    }

    [Fact]
    public void FrameCounters_NeverCountsNegativeGeometry()
    {
        // A renderer that computes an index count can produce nonsense; counting it must not make the totals lie in
        // the other direction.
        FrameCounters counters = FrameCounters.Empty.Plus(-3, -1);
        counters.DrawCalls.Should().Be(1);
        counters.Triangles.Should().Be(0);
        counters.Instances.Should().Be(0);
    }
}
