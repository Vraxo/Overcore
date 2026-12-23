using AwesomeAssertions;
using Overcore.Rendering.Pipeline;
using Overcore.Rendering.Shadows;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The §4.1 graph rules, pinned without a GPU: culling (unused-output passes skipped whole; side-effecting
/// passes explicit), read-before-write rejection, lifetime computation, transient aliasing by descriptor and
/// non-overlap, and the parity gate — two executors lowering one compiled description identically. The §1
/// frame builder's topology is asserted here too, including the MSAA/depth separation the old hand-written
/// sequences guarded by comment (OpenTKRenderer's depth-pass note): overlapping lifetimes, distinct pools.
/// </summary>
public sealed class RenderGraphTests
{
    private static RenderTargetDescriptor Desc(int size = 64) =>
        RenderTargetDescriptor.ColorOnly(size, size);

    private static FrameContext Frame() => new() { Width = 64, Height = 64 };

    private sealed class RecordingExecutor : IRenderBackendExecutor
    {
        public List<string> Ops { get; } = [];

        public void BeginFrame(CompiledGraph graph, FrameContext frame)
        {
            Ops.Add("begin");
            foreach (CompiledTarget target in graph.Targets)
            {
                Ops.Add($"target:{target.Name}:slot{target.Slot}");
            }
        }

        public void ExecutePass(CompiledPass pass, FrameContext frame) => Ops.Add($"pass:{pass.Name}");

        public void EndFrame(CompiledGraph graph, FrameContext frame) => Ops.Add("end");
    }

    [Fact]
    public void PassWhoseOutputNothingReadsIsCulledWhole()
    {
        var graph = new RenderGraph();
        RenderTargetHandle scratch = graph.CreateTransient("Scratch", Desc());
        RenderTargetHandle output = graph.ImportTarget("Out", Desc());
        graph.AddPass("Wasted", pass => pass.Writes(scratch));
        graph.AddPass("Shown", pass => pass.Writes(output));

        CompiledGraph compiled = graph.Compile();

        compiled.Passes.Select(p => p.Name).Should().BeEquivalentTo(["Shown"]);
        compiled.Targets.Select(t => t.Name).Should().BeEquivalentTo(["Out"]);
    }

    [Fact]
    public void CullingIsTransitive()
    {
        var graph = new RenderGraph();
        RenderTargetHandle x = graph.CreateTransient("X", Desc());
        RenderTargetHandle z = graph.CreateTransient("Z", Desc());
        RenderTargetHandle output = graph.ImportTarget("Out", Desc());
        graph.AddPass("Producer", pass => pass.Writes(x));
        graph.AddPass("Middle", pass => pass.Reads(x).Writes(z));
        graph.AddPass("Shown", pass => pass.Writes(output));

        CompiledGraph compiled = graph.Compile();

        // Middle is culled (Z is never read), and Producer falls with it: nothing kept reads X.
        compiled.Passes.Select(p => p.Name).Should().BeEquivalentTo(["Shown"]);
        compiled.Targets.Select(t => t.Name).Should().BeEquivalentTo(["Out"]);
    }

    [Fact]
    public void SideEffectingPassSurvivesCullingExplicitly()
    {
        var graph = new RenderGraph();
        RenderTargetHandle scratch = graph.CreateTransient("Scratch", Desc());
        graph.AddPass("UiIntoComposite", pass => pass.Writes(scratch).SideEffecting());

        CompiledGraph compiled = graph.Compile();

        compiled.Passes.Select(p => p.Name).Should().BeEquivalentTo(["UiIntoComposite"]);
        compiled.Passes[0].SideEffecting.Should().BeTrue();
        compiled.Targets.Select(t => t.Name).Should().BeEquivalentTo(["Scratch"]);
    }

    [Fact]
    public void TransitiveReadsKeepProducersInOrder()
    {
        var graph = new RenderGraph();
        RenderTargetHandle x = graph.CreateTransient("X", Desc());
        RenderTargetHandle y = graph.CreateTransient("Y", Desc());
        RenderTargetHandle output = graph.ImportTarget("Out", Desc());
        graph.AddPass("A", pass => pass.Writes(x));
        graph.AddPass("B", pass => pass.Reads(x).Writes(y));
        graph.AddPass("C", pass => pass.Reads(y).Writes(output));

        CompiledGraph compiled = graph.Compile();

        compiled.Passes.Select(p => p.Name).Should().Equal(["A", "B", "C"]);
        compiled.Passes.Select(p => p.Index).Should().Equal([0, 1, 2]);
    }

    [Fact]
    public void ReadingAnUnwrittenTransientThrowsAtCompile()
    {
        var graph = new RenderGraph();
        RenderTargetHandle x = graph.CreateTransient("X", Desc());
        graph.AddPass("Reader", pass => pass.Reads(x).Writes(x));

        Action compile = () => graph.Compile();

        compile.Should().Throw<InvalidOperationException>()
            .WithMessage("*Reader*before*");
    }

    [Fact]
    public void LifetimesSpanFirstToLastKeptUse()
    {
        var graph = new RenderGraph();
        RenderTargetHandle x = graph.CreateTransient("X", Desc());
        RenderTargetHandle y = graph.CreateTransient("Y", Desc());
        RenderTargetHandle output = graph.ImportTarget("Out", Desc());
        graph.AddPass("A", pass => pass.Writes(x));
        graph.AddPass("B", pass => pass.Reads(x).Writes(y));
        graph.AddPass("C", pass => pass.Reads(x, y).Writes(output));

        CompiledGraph compiled = graph.Compile();

        CompiledTarget cx = compiled.Targets.Single(t => t.Name == "X");
        CompiledTarget cy = compiled.Targets.Single(t => t.Name == "Y");
        cx.FirstUse.Should().Be(0);
        cx.LastUse.Should().Be(2);
        cy.FirstUse.Should().Be(1);
        cy.LastUse.Should().Be(2);
    }

    [Fact]
    public void DisjointLifetimesShareASlotOverlappingOnesDoNot()
    {
        var graph = new RenderGraph();
        RenderTargetHandle x = graph.CreateTransient("X", Desc());
        RenderTargetHandle y = graph.CreateTransient("Y", Desc());
        RenderTargetHandle output = graph.ImportTarget("Out", Desc());
        graph.AddPass("A", pass => pass.Writes(x));
        graph.AddPass("B", pass => pass.Reads(x).Writes(output));
        graph.AddPass("C", pass => pass.Writes(y));
        graph.AddPass("D", pass => pass.Reads(y).Writes(output));

        CompiledGraph disjoint = graph.Compile();
        disjoint.Targets.Single(t => t.Name == "X").Slot
            .Should().Be(disjoint.Targets.Single(t => t.Name == "Y").Slot, "their lifetimes never overlap");

        var overlapping = new RenderGraph();
        RenderTargetHandle ox = overlapping.CreateTransient("X", Desc());
        RenderTargetHandle oy = overlapping.CreateTransient("Y", Desc());
        RenderTargetHandle oout = overlapping.ImportTarget("Out", Desc());
        overlapping.AddPass("A", pass => pass.Writes(ox));
        overlapping.AddPass("B", pass => pass.Reads(ox).Writes(oy));
        overlapping.AddPass("C", pass => pass.Reads(ox, oy).Writes(oout));

        CompiledGraph oc = overlapping.Compile();
        oc.Targets.Single(t => t.Name == "X").Slot
            .Should().NotBe(oc.Targets.Single(t => t.Name == "Y").Slot, "both are live during B and C");
    }

    [Fact]
    public void DifferentDescriptorsNeverShareAPoolEntry()
    {
        var graph = new RenderGraph();
        RenderTargetHandle x = graph.CreateTransient("X", Desc(64));
        RenderTargetHandle y = graph.CreateTransient("Y", Desc(32));
        RenderTargetHandle output = graph.ImportTarget("Out", Desc());
        graph.AddPass("A", pass => pass.Writes(x));
        graph.AddPass("B", pass => pass.Reads(x).Writes(output));
        graph.AddPass("C", pass => pass.Writes(y));
        graph.AddPass("D", pass => pass.Reads(y).Writes(output));

        CompiledGraph compiled = graph.Compile();

        CompiledTarget cx = compiled.Targets.Single(t => t.Name == "X");
        CompiledTarget cy = compiled.Targets.Single(t => t.Name == "Y");
        (cx.Descriptor, cx.Slot).Should().NotBe((cy.Descriptor, cy.Slot));
    }

    [Fact]
    public void FrameGraphIsTheSection1Sequence()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            HasScene = true,
            RuntimeMode = true,
        });

        CompiledGraph compiled = result.Graph.Compile();

        compiled.Passes.Select(p => p.Name).Should().Equal(
            ["ShadowDepth", "Scene", "Resolve", "Bloom", "Composite", "UI", "Present"]);
        compiled.Passes.Select(p => p.Data.GetType()).Should().Equal(
            [typeof(ShadowDepthPassData), typeof(ScenePassData), typeof(ResolvePassData),
             typeof(BloomPassData), typeof(CompositePassData), typeof(UiPassData), typeof(PresentPassData)]);

        CompiledTarget composite = compiled.Targets.Single(t => t.Name == "Composite");
        composite.IsImported.Should().BeTrue("the host samples it; it is never pooled");
        composite.Slot.Should().Be(-1);
    }

    [Fact]
    public void GtaoAddsPrepassBeforeSceneAndGtaoAfterResolve()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            EnableGtao = true,
        });

        CompiledGraph compiled = result.Graph.Compile();

        compiled.Passes.Select(p => p.Name).Should().Equal(
            ["ShadowDepth", "Prepass", "Scene", "Resolve", "Gtao", "Bloom", "Composite", "UI"]);
        result.PrepassDepthNormal.Should().NotBeNull();
        result.GtaoOut.Should().NotBeNull();
        result.DofOut.Should().BeNull();
    }

    [Fact]
    public void DofAddsPrepassAndRunsAfterBloom()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            EnableDof = true,
        });

        CompiledGraph compiled = result.Graph.Compile();

        // DOF after bloom: bloom extracts from the sharp image, the gather happens after.
        compiled.Passes.Select(p => p.Name).Should().Equal(
            ["ShadowDepth", "Prepass", "Scene", "Resolve", "Bloom", "Dof", "Composite", "UI"]);
        result.PrepassDepthNormal.Should().NotBeNull();
        result.GtaoOut.Should().BeNull();
        result.DofOut.Should().NotBeNull();
    }

    [Fact]
    public void GtaoAndDofComposeBehindOnePrepass()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            EnableGtao = true,
            EnableDof = true,
        });

        CompiledGraph compiled = result.Graph.Compile();

        // One prepass serves both readers; GTAO feeds bloom, DOF gathers GTAO's output.
        compiled.Passes.Select(p => p.Name).Should().Equal(
            ["ShadowDepth", "Prepass", "Scene", "Resolve", "Gtao", "Bloom", "Dof", "Composite", "UI"]);
    }

    [Fact]
    public void NoEffectsNoPrepass()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions { Width = 640, Height = 360 });

        // §4.4: with Forward+ ranges CPU-side and no GTAO/DOF reader, the prepass node does not exist.
        result.PrepassDepthNormal.Should().BeNull();
        result.GtaoOut.Should().BeNull();
        result.DofOut.Should().BeNull();
        result.Graph.Compile().Passes.Select(p => p.Name).Should().NotContain("Prepass");
    }

    [Fact]
    public void GtaoOutputCannotAliasTheResolvedHdrItReads()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            EnableGtao = true,
        });

        CompiledGraph compiled = result.Graph.Compile();

        // Same descriptor, overlapping lifetimes (Gtao reads SceneHdr while writing GtaoOut): pooling by
        // (descriptor, slot) must keep them apart exactly as it keeps the MSAA target from the shadows.
        compiled.Targets.Single(t => t.Name == "SceneHdr").Slot
            .Should().NotBe(compiled.Targets.Single(t => t.Name == "GtaoOut").Slot);
    }

    [Fact]
    public void ShadowDepthCannotAliasTheMsaaSceneTarget()
    {
        // The OpenTKRenderer depth-pass note, retired by construction: the shadow texture is read by the
        // scene pass while the scene pass writes the MSAA target, so the lifetimes overlap and pooling
        // cannot alias them — and their descriptors differ on top of that.
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions { Width = 640, Height = 360 });
        CompiledGraph compiled = result.Graph.Compile();

        CompiledTarget shadow = compiled.Targets.Single(t => t.Name == "ShadowDepth");
        CompiledTarget msaa = compiled.Targets.Single(t => t.Name == "SceneHdrMsaa");
        shadow.LastUse.Should().BeGreaterThanOrEqualTo(msaa.FirstUse, "the scene pass reads shadows as it writes MSAA");
        (shadow.Descriptor, shadow.Slot).Should().NotBe((msaa.Descriptor, msaa.Slot));
    }

    [Fact]
    public void ScenelessFramesKeepUiAndPresentOnly()
    {
        FrameGraphResult editor = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640, Height = 360, HasScene = false, RuntimeMode = false,
        });
        editor.Graph.Compile().Passes.Select(p => p.Name).Should().Equal(["UI"]);

        FrameGraphResult runtime = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640, Height = 360, HasScene = false, RuntimeMode = true,
        });
        runtime.Graph.Compile().Passes.Select(p => p.Name).Should().Equal(["UI", "Present"]);
    }

    [Fact]
    public void BothExecutorsLowerTheSameCompiledDescription()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            HasScene = true,
            RuntimeMode = true,
        });

        var first = new RecordingExecutor();
        var second = new RecordingExecutor();
        result.Graph.Execute(first, Frame());
        result.Graph.Execute(second, Frame());

        second.Ops.Should().Equal(first.Ops);
        first.Ops.Should().StartWith("begin").And.EndWith("end");
        first.Ops.Count(op => op.StartsWith("pass:")).Should().Be(7);
    }

    [Fact]
    public void LocalShadowTargetIsTheSingleLayerAtlas()
    {
        FrameGraphResult result = FrameGraph.Build(new FrameGraphOptions
        {
            Width = 640,
            Height = 360,
            ShadowResolution = 2048,
            CascadeLayers = 3,
        });

        CompiledGraph compiled = result.Graph.Compile();

        compiled.Targets.Single(t => t.Name == "ShadowDepth").Descriptor
            .Should().Be(RenderTargetDescriptor.DepthArray(2048, 3));
        // The atlas is one layer at the constant side: faces are tiles now, so there is no layer count
        // (or resolution option) left for the frame to spell.
        compiled.Targets.Single(t => t.Name == "LocalShadowDepth").Descriptor
            .Should().Be(RenderTargetDescriptor.DepthOnly(LocalShadowAtlas.Side));
    }
}
