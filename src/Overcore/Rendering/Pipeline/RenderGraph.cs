using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Shadows;
using System.Numerics;

namespace Overcore.Rendering.Pipeline;

/// <summary>
/// One render target's shape, backend-neutral: size, array layers, colour and depth formats, MSAA samples.
/// Record equality is the pooling key — two transients share a pool slot only when their descriptors are
/// identical, so a pooled target is always shape-compatible with the pass that reuses it. Width 0 is never
/// valid here; callers pass real pixel sizes (the frame builder does, from the viewport).
/// </summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Layers">Array layers (shadow cascade/layer targets use more than one; everything else 1).</param>
/// <param name="Color">Colour attachment format, or <see cref="TargetColorFormat.None"/> for depth-only targets.</param>
/// <param name="Depth">Depth attachment format, or <see cref="TargetDepthFormat.None"/> for colour-only targets.</param>
/// <param name="Samples">MSAA sample count (1 = none).</param>
public readonly record struct RenderTargetDescriptor(
    int Width,
    int Height,
    int Layers,
    TargetColorFormat Color,
    TargetDepthFormat Depth,
    int Samples)
{
    /// <summary>A single-sample colour target with no depth — the resolved-HDR shape.</summary>
    public static RenderTargetDescriptor ColorOnly(int width, int height, TargetColorFormat color = TargetColorFormat.Rgba16Float)
        => new(width, height, 1, color, TargetDepthFormat.None, 1);

    /// <summary>A depth-only array target — the shadow-map shape.</summary>
    public static RenderTargetDescriptor DepthArray(int size, int layers)
        => new(size, size, layers, TargetColorFormat.None, TargetDepthFormat.Depth32Float, 1);

    /// <summary>A single-layer depth-only target — the local shadow atlas shape (faces are tiles, not layers).</summary>
    public static RenderTargetDescriptor DepthOnly(int size)
        => new(size, size, 1, TargetColorFormat.None, TargetDepthFormat.Depth32Float, 1);
}

/// <summary>Colour formats a <see cref="RenderTargetDescriptor"/> can ask an executor for.</summary>
public enum TargetColorFormat
{
    /// <summary>No colour attachment (depth-only target).</summary>
    None,
    /// <summary>Half-float HDR — the scene and bloom targets.</summary>
    Rgba16Float,
    /// <summary>8-bit LDR — the composite the host samples.</summary>
    Rgba8,
}

/// <summary>Depth formats a <see cref="RenderTargetDescriptor"/> can ask an executor for.</summary>
public enum TargetDepthFormat
{
    /// <summary>No depth attachment.</summary>
    None,
    /// <summary>32-bit float depth — shadow maps.</summary>
    Depth32Float,
    /// <summary>24-bit depth + stencil — the scene target.</summary>
    Depth24Stencil8,
}

/// <summary>
/// Identity of one target declared in a <see cref="RenderGraph"/>. Transients are pooled by lifetime;
/// imported targets are supplied by the host/backend (the composite the editor samples, the swapchain) and
/// are never pooled, culled or resized by the graph.
/// </summary>
public readonly record struct RenderTargetHandle(int Id)
{
    /// <summary>Whether this handle names a declared target.</summary>
    public bool IsValid => Id >= 0;
}

/// <summary>Identity of one pass added to a <see cref="RenderGraph"/>.</summary>
public readonly record struct PassHandle(int Id)
{
    /// <summary>Whether this handle names an added pass.</summary>
    public bool IsValid => Id >= 0;
}

/// <summary>
/// The frame's pass DAG (docs/render-pipeline.md §4.1): built per frame by a pipeline definition, compiled
/// (culling, lifetimes, transient pooling) and executed by a backend executor. Every pass declares its
/// reads and writes; that declaration — not the bodies — is what the graph reasons about, which is what makes
/// both backends lower the same description and pooling fall out of first/last use.
/// </summary>
/// <remarks>
/// <para>
/// Culling is graph culling first: a pass whose written targets nothing kept reads — and which is not marked
/// side-effecting — is skipped whole at compile time. A pass with side effects (UI into the composite, a
/// present blit) must say so via <see cref="PassBuilder.SideEffecting"/>; relying on the culler to keep it by
/// accident is exactly the bug class §4.1 names, so the flag is explicit and pinned by tests.
/// </para>
/// <para>
/// Transient aliasing is lifetime-based: two transients with identical descriptors whose use intervals
/// (first to last pass, over kept passes) do not overlap share a pool slot. The MSAA/depth ownership hazard
/// the old hand-written sequences carried (a depth pass must never share the MSAA colour target) is retired
/// by construction here: the shadow texture is still being read while the scene pass writes the MSAA target,
/// so their intervals overlap and they can never alias — quite apart from their descriptors differing.
/// </para>
/// </remarks>
public sealed class RenderGraph
{
    internal sealed class TargetRecord
    {
        public required int Id;
        public required string Name;
        public required RenderTargetDescriptor Descriptor;
        public required bool Imported;
    }

    internal sealed class PassRecord
    {
        public required int Id;
        public required string Name;
        public required object Data;
        public required List<RenderTargetHandle> Reads;
        public required List<RenderTargetHandle> Writes;
        public required bool SideEffecting;
    }

    private readonly List<TargetRecord> _targets = [];
    private readonly List<PassRecord> _passes = [];

    /// <summary>Declares a pooled transient target. Its native allocation is the executor's, per compiled slot.</summary>
    public RenderTargetHandle CreateTransient(string name, RenderTargetDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (descriptor.Width <= 0 || descriptor.Height <= 0 || descriptor.Layers <= 0 || descriptor.Samples <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(descriptor), descriptor, "A render target needs positive size, layers and samples.");
        }

        var handle = new RenderTargetHandle(_targets.Count);
        _targets.Add(new TargetRecord { Id = handle.Id, Name = name, Descriptor = descriptor, Imported = false });
        return handle;
    }

    /// <summary>
    /// Declares an externally owned target (framebuffer, swapchain, host-sampled composite). The graph keeps
    /// every pass that writes one — it is, by definition, consumed outside the frame — and never pools it.
    /// </summary>
    public RenderTargetHandle ImportTarget(string name, RenderTargetDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(name);
        RenderTargetHandle handle = CreateTransient(name, descriptor);
        _targets[handle.Id].Imported = true;
        return handle;
    }

    /// <summary>Adds a pass with no payload. Such a pass still declares reads/writes (and usually side effects);
    /// reaching execution without a payload is a definition error the executors report loudly.</summary>
    public PassHandle AddPass(string name, Action<PassBuilder> build)
        => AddPass<UnitPassData>(name, UnitPassData.Value, build);

    /// <summary>Adds a pass carrying a data payload the backend executor dispatches on.</summary>
    public PassHandle AddPass<T>(string name, T data, Action<PassBuilder> build) where T : class
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(build);

        var builder = new PassBuilder();
        build(builder);
        var handle = new PassHandle(_passes.Count);
        _passes.Add(new PassRecord
        {
            Id = handle.Id,
            Name = name,
            Data = data,
            Reads = builder.ReadsList,
            Writes = builder.WritesList,
            SideEffecting = builder.SideEffectingValue,
        });
        return handle;
    }

    /// <summary>
    /// Validates the graph and lowers it to the kept passes in execution order with lifetimes and pool slots
    /// resolved. Throws when a pass reads a transient no earlier pass writes — reads must be producible by
    /// construction order, which is the order passes are added in.
    /// </summary>
    public CompiledGraph Compile()
    {
        // Read-before-write validation over the full declaration order: a transient read must have been
        // written by an earlier pass; imported targets are readable from the start.
        var produced = new HashSet<int>();
        foreach (TargetRecord target in _targets)
        {
            if (target.Imported)
            {
                produced.Add(target.Id);
            }
        }

        foreach (PassRecord pass in _passes)
        {
            foreach (RenderTargetHandle read in pass.Reads)
            {
                if (!read.IsValid || read.Id >= _targets.Count)
                {
                    throw new InvalidOperationException($"Pass '{pass.Name}' reads an undeclared target ({read}).");
                }

                if (!produced.Contains(read.Id))
                {
                    throw new InvalidOperationException(
                        $"Pass '{pass.Name}' reads target '{_targets[read.Id].Name}' before any pass writes it.");
                }
            }

            foreach (RenderTargetHandle write in pass.Writes)
            {
                if (!write.IsValid || write.Id >= _targets.Count)
                {
                    throw new InvalidOperationException($"Pass '{pass.Name}' writes an undeclared target ({write}).");
                }

                produced.Add(write.Id);
            }
        }

        // Graph culling, backwards: imported targets are needed from the start (consumed outside the frame);
        // a pass is kept when it is side-effecting or writes something needed, and its reads become needed.
        var needed = new HashSet<int>();
        foreach (TargetRecord target in _targets)
        {
            if (target.Imported)
            {
                needed.Add(target.Id);
            }
        }

        var kept = new bool[_passes.Count];
        for (int i = _passes.Count - 1; i >= 0; i--)
        {
            PassRecord pass = _passes[i];
            bool writesNeeded = pass.Writes.Any(w => needed.Contains(w.Id));
            if (!pass.SideEffecting && !writesNeeded)
            {
                continue;
            }

            kept[i] = true;
            foreach (RenderTargetHandle read in pass.Reads)
            {
                needed.Add(read.Id);
            }
        }

        // Lifetimes and pooling over kept passes, in kept order.
        var keptPasses = new List<CompiledPass>();
        var firstUse = new Dictionary<int, int>();
        var lastUse = new Dictionary<int, int>();
        for (int i = 0; i < _passes.Count; i++)
        {
            if (!kept[i])
            {
                continue;
            }

            PassRecord pass = _passes[i];
            int index = keptPasses.Count;
            foreach (RenderTargetHandle used in pass.Reads.Concat(pass.Writes))
            {
                if (!firstUse.ContainsKey(used.Id))
                {
                    firstUse[used.Id] = index;
                }

                lastUse[used.Id] = index;
            }

            keptPasses.Add(new CompiledPass(
                pass.Name, pass.Data, pass.Reads, pass.Writes, pass.SideEffecting, index));
        }

        // A kept pass must never read a target whose only writers were culled: the backwards walk keeps
        // writers of everything a kept pass reads, so reaching this means the graph logic above is broken.
        foreach (CompiledPass pass in keptPasses)
        {
            foreach (RenderTargetHandle read in pass.Reads)
            {
                if (!firstUse.ContainsKey(read.Id))
                {
                    throw new InvalidOperationException(
                        $"Pass '{pass.Name}' reads target '{_targets[read.Id].Name}' but no kept pass produces it.");
                }
            }
        }

        var slotByTarget = new Dictionary<int, int>();
        var slotsByDescriptor = new Dictionary<RenderTargetDescriptor, List<int>>();
        foreach (TargetRecord target in _targets
                     .Where(t => !t.Imported && firstUse.ContainsKey(t.Id))
                     .OrderBy(t => firstUse[t.Id]))
        {
            if (!slotsByDescriptor.TryGetValue(target.Descriptor, out List<int>? occupantLastUses))
            {
                occupantLastUses = [];
                slotsByDescriptor[target.Descriptor] = occupantLastUses;
            }

            int slot = occupantLastUses.FindIndex(last => last < firstUse[target.Id]);
            if (slot < 0)
            {
                slot = occupantLastUses.Count;
                occupantLastUses.Add(lastUse[target.Id]);
            }
            else
            {
                occupantLastUses[slot] = lastUse[target.Id];
            }

            slotByTarget[target.Id] = slot;
        }

        var compiledTargets = new List<CompiledTarget>();
        foreach (TargetRecord target in _targets)
        {
            if (!firstUse.TryGetValue(target.Id, out int first))
            {
                continue;
            }

            compiledTargets.Add(new CompiledTarget(
                new RenderTargetHandle(target.Id),
                target.Name,
                target.Descriptor,
                target.Imported,
                target.Imported ? -1 : slotByTarget[target.Id],
                first,
                lastUse[target.Id]));
        }

        return new CompiledGraph(keptPasses, compiledTargets);
    }

    /// <summary>Compiles and executes the graph on a backend executor.</summary>
    public void Execute(IRenderBackendExecutor backend, FrameContext frame)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(frame);

        CompiledGraph compiled = Compile();
        backend.BeginFrame(compiled, frame);
        foreach (CompiledPass pass in compiled.Passes)
        {
            backend.ExecutePass(pass, frame);
        }

        backend.EndFrame(compiled, frame);
    }
}

/// <summary>Declares one pass's reads, writes and side-effect nature. See <see cref="RenderGraph"/>.</summary>
public sealed class PassBuilder
{
    internal readonly List<RenderTargetHandle> ReadsList = [];
    internal readonly List<RenderTargetHandle> WritesList = [];
    internal bool SideEffectingValue;

    /// <summary>Targets this pass samples. Each must be imported or written by an earlier pass.</summary>
    public PassBuilder Reads(params RenderTargetHandle[] targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ReadsList.AddRange(targets);
        return this;
    }

    /// <summary>Targets this pass renders into.</summary>
    public PassBuilder Writes(params RenderTargetHandle[] targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        WritesList.AddRange(targets);
        return this;
    }

    /// <summary>
    /// Marks the pass as having effects beyond its declared targets (UI drawn into the composite, a present
    /// blit). Such passes are never culled; not marking one is how a pass silently disappears, so the explicit
    /// flag is the contract §4.1 asks for.
    /// </summary>
    public PassBuilder SideEffecting(bool value = true)
    {
        SideEffectingValue = value;
        return this;
    }
}

/// <summary>Payload marker for passes added without data. Executors treat reaching one as a definition error.</summary>
public sealed record UnitPassData
{
    public static readonly UnitPassData Value = new();
}

/// <summary>A compiled pass: kept by culling, in execution order, with its declared targets and payload.</summary>
/// <param name="Name">The pass's declared name.</param>
/// <param name="Data">The payload object the executor dispatches on.</param>
/// <param name="Reads">Targets the pass samples.</param>
/// <param name="Writes">Targets the pass renders into.</param>
/// <param name="SideEffecting">Whether the pass was declared side-effecting (never culled).</param>
/// <param name="Index">Position in the kept execution order.</param>
public sealed record CompiledPass(
    string Name,
    object Data,
    IReadOnlyList<RenderTargetHandle> Reads,
    IReadOnlyList<RenderTargetHandle> Writes,
    bool SideEffecting,
    int Index);

/// <summary>A compiled target: descriptor, pool slot (transients) and lifetime over kept passes.</summary>
/// <param name="Handle">The declared handle.</param>
/// <param name="Name">The declared name.</param>
/// <param name="Descriptor">The declared shape.</param>
/// <param name="IsImported">Whether the host/backend owns this target (never pooled; slot −1).</param>
/// <param name="Slot">Pool slot within the descriptor group (transients only; −1 for imported).</param>
/// <param name="FirstUse">First kept pass index reading or writing this target.</param>
/// <param name="LastUse">Last kept pass index reading or writing this target.</param>
public sealed record CompiledTarget(
    RenderTargetHandle Handle,
    string Name,
    RenderTargetDescriptor Descriptor,
    bool IsImported,
    int Slot,
    int FirstUse,
    int LastUse);

/// <summary>The lowered graph an executor runs: kept passes in order, targets with slots and lifetimes.</summary>
public sealed class CompiledGraph
{
    internal CompiledGraph(List<CompiledPass> passes, List<CompiledTarget> targets)
    {
        Passes = passes;
        Targets = targets;
    }

    /// <summary>Kept passes, in execution order.</summary>
    public IReadOnlyList<CompiledPass> Passes { get; }

    /// <summary>Targets used by kept passes, with pool slots and lifetimes resolved.</summary>
    public IReadOnlyList<CompiledTarget> Targets { get; }

    /// <summary>The compiled record for a handle, or null when no kept pass uses the target.</summary>
    public CompiledTarget? FindTarget(RenderTargetHandle handle)
        => Targets.FirstOrDefault(t => t.Handle == handle);
}

/// <summary>
/// The neutral per-frame inputs every pass of a frame shares: viewport, scene, camera and matrices. Backends
/// read what their pass handlers need from here; pass-specific knobs ride on the pass payloads instead.
/// </summary>
public sealed class FrameContext
{
    /// <summary>Viewport width in pixels (the framebuffer the graph's descriptors were sized for).</summary>
    public required int Width { get; init; }

    /// <summary>Viewport height in pixels.</summary>
    public required int Height { get; init; }

    /// <summary>The frame's objects (the scene as the renderer received it).</summary>
    public IReadOnlyList<GameObject> Objects { get; init; } = [];

    /// <summary>The frame's lights, unfiltered (mask filtering is the scene pass's business, as today).</summary>
    public IReadOnlyList<Light> Lights { get; init; } = [];

    /// <summary>The frame's camera, when the frame has one.</summary>
    public Camera? Camera { get; init; }

    /// <summary>View matrix, or identity without a camera.</summary>
    public Matrix4x4 View { get; init; } = Matrix4x4.Identity;

    /// <summary>Projection matrix for <see cref="Width"/>/<see cref="Height"/>, or identity without a camera.</summary>
    public Matrix4x4 Projection { get; init; } = Matrix4x4.Identity;

    /// <summary>Exposure for the composite pass.</summary>
    public float Exposure { get; init; } = 1f;

    /// <summary>
    /// The frame's resolved uber settings (the driver's Volume stack evaluated for this frame; the default
    /// reproduces today's finish exactly — §4.5's compatibility pin). Handlers read this rather than
    /// <see cref="Exposure"/>, which remains the fallback the stack was evaluated against.
    /// </summary>
    public UberSettings Uber { get; init; } = UberSettings.Default();

    /// <summary>Whether this frame presents to the window (runtime) rather than to a host-sampled texture (editor).</summary>
    public bool RuntimeMode { get; init; }
}

/// <summary>
/// Executes a <see cref="CompiledGraph"/> on one backend. Implementations own the native target pool:
/// <see cref="BeginFrame"/> acquires every slot the compiled graph resolved, <see cref="ExecutePass"/> runs
/// each kept pass in order, <see cref="EndFrame"/> releases the frame's targets back to the pool for reuse.
/// Both backends execute the same compiled description — that identity is the parity mechanism (§4.1).
/// </summary>
public interface IRenderBackendExecutor
{
    /// <summary>Prepares the frame: native targets for the graph's pool slots are acquired.</summary>
    void BeginFrame(CompiledGraph graph, FrameContext frame);

    /// <summary>Runs one kept pass.</summary>
    void ExecutePass(CompiledPass pass, FrameContext frame);

    /// <summary>Ends the frame; pooled targets return for the next frame's reuse.</summary>
    void EndFrame(CompiledGraph graph, FrameContext frame);
}

/// <summary>Shadow depth pass payload: renders every cascade and local-light face into the declared depth targets.</summary>
public sealed record ShadowDepthPassData;

/// <summary>Scene pass payload: skybox, grid/editor aids, opaque, skinned, transparent and particles into the MSAA HDR target.</summary>
public sealed record ScenePassData;

/// <summary>Resolve pass payload: MSAA colour resolved into the single-sample HDR target. Generic per backend.</summary>
public sealed record ResolvePassData;

/// <summary>Bloom pass payload: brightpass + blur from the resolved HDR into the bloom target. Internal ping-pong stays the backend's.</summary>
public sealed record BloomPassData;

/// <summary>Prepass pass payload (§4.4): colourless depth + world normal into the prepass target, drawn from the
/// same render list as the scene pass. Exists only when GTAO or DOF does — with neither enabled the node (and its
/// extra geometry pass) is skipped whole, as §4.4 contracts.</summary>
public sealed record PrepassPassData;

/// <summary>GTAO payload (§4.5): hemisphere-sample occlusion from the prepass depth/normals, multiplying the
/// resolved HDR on its way into the GTAO target (bloom extracts from that target).</summary>
public sealed record GtaoPassData;

/// <summary>DOF payload (§4.5): depth-of-field gather from the prepass depth. Runs after bloom extraction,
/// before composite, so bloom is computed from the sharp image.</summary>
public sealed record DofPassData;

/// <summary>Composite pass payload: exposure + tonemap (+ bloom add) into the composite target, exposure read
/// from the <see cref="FrameContext"/>. UI is not graded (§1).</summary>
public sealed record CompositePassData;

/// <summary>UI pass payload: drawn into the composite after tonemapping, never graded. Declared side-effecting.</summary>
public sealed record UiPassData;

/// <summary>Present pass payload: blits the composite to the window framebuffer (runtime frames only). Declared side-effecting.</summary>
public sealed record PresentPassData;

/// <summary>Knobs for <see cref="FrameGraph.Build"/>: the §1 frame shape at a given viewport.</summary>
public sealed record FrameGraphOptions
{
    /// <summary>Viewport width in pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Viewport height in pixels.</summary>
    public required int Height { get; init; }

    /// <summary>
    /// Composite width in pixels, when the composite is not the size of the viewport. The scene passes draw at
    /// <see cref="Width"/>; a reduced render scale (docs/adaptive-quality.md) draws the world smaller and upscales
    /// once, in the composite, so what is imported and what the UI draws into stays the window's size. Defaults to
    /// the viewport, which is what full-resolution drawing and every caller that does not scale wants.
    /// </summary>
    public int? OutputWidth { get; init; }

    /// <summary>Composite height in pixels; see <see cref="OutputWidth"/>.</summary>
    public int? OutputHeight { get; init; }

    /// <summary>Whether the frame renders a scene (a camera exists). Without one only UI (and present) remain.</summary>
    public bool HasScene { get; init; } = true;

    /// <summary>Whether the frame presents to the window; adds the present pass.</summary>
    public bool RuntimeMode { get; init; }

    /// <summary>MSAA samples on the scene target.</summary>
    public int MsaaSamples { get; init; } = 4;

    /// <summary>Directional shadow cascades' side length.</summary>
    public int ShadowResolution { get; init; } = 2048;

    /// <summary>Directional cascade array layers.</summary>
    public int CascadeLayers { get; init; } = 4;

    /// <summary>Whether screen-space AO runs (§4.5): adds the prepass and GTAO nodes. Drivers set this from the
    /// frame's resolved <see cref="UberSettings.AmbientOcclusion"/>; off keeps today's frame byte-identical.</summary>
    public bool EnableGtao { get; init; }

    /// <summary>Whether depth of field runs (§4.5): adds the prepass (shared with GTAO) and DOF nodes.</summary>
    public bool EnableDof { get; init; }
}

/// <summary>The handles <see cref="FrameGraph.Build"/> declared, for callers (and executors) that need them.</summary>
public sealed record FrameGraphResult(
    RenderGraph Graph,
    RenderTargetHandle ShadowDepth,
    RenderTargetHandle LocalShadowDepth,
    RenderTargetHandle SceneHdrMsaa,
    RenderTargetHandle SceneHdr,
    RenderTargetHandle Bloom,
    RenderTargetHandle Composite,
    RenderTargetHandle Screen,
    RenderTargetHandle? PrepassDepthNormal,
    RenderTargetHandle? GtaoOut,
    RenderTargetHandle? DofOut);

/// <summary>
/// Builds the frame both backends run today (§1) as a graph: shadow depth → scene (MSAA HDR) → resolve →
/// bloom → composite → UI → present. One definition, executed by either backend's executor — the parity
/// mechanism §4.1 asks for. Targets the host samples (composite) and the window (screen) are imported;
/// everything else is a pooled transient whose lifetime the graph resolves.
/// </summary>
public static class FrameGraph
{
    /// <summary>Builds the §1 frame graph for the given viewport and mode flags.</summary>
    public static FrameGraphResult Build(FrameGraphOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var graph = new RenderGraph();
        RenderTargetHandle shadowDepth = graph.CreateTransient(
            "ShadowDepth",
            RenderTargetDescriptor.DepthArray(options.ShadowResolution, options.CascadeLayers));
        // One layer: the atlas packs every local face as a tile of a single texture, so the texel budget,
        // not a layer count, is the limit (LocalShadowAtlas). The side is the atlas constant, not an option —
        // there is no per-frame choice left to spell.
        RenderTargetHandle localShadowDepth = graph.CreateTransient(
            "LocalShadowDepth",
            RenderTargetDescriptor.DepthOnly(LocalShadowAtlas.Side));
        RenderTargetHandle sceneHdrMsaa = graph.CreateTransient(
            "SceneHdrMsaa",
            new RenderTargetDescriptor(options.Width, options.Height, 1,
                TargetColorFormat.Rgba16Float, TargetDepthFormat.Depth24Stencil8, options.MsaaSamples));
        RenderTargetHandle sceneHdr = graph.CreateTransient(
            "SceneHdr",
            RenderTargetDescriptor.ColorOnly(options.Width, options.Height));
        RenderTargetHandle bloom = graph.CreateTransient(
            "Bloom",
            RenderTargetDescriptor.ColorOnly(
                Math.Max(1, options.Width / 2), Math.Max(1, options.Height / 2)));
        // The §4.4 prepass target (world normal in colour, sampleable depth beside it) and the §4.5 GTAO/DOF
        // outputs. All three exist as handles unconditionally — descriptors are free until a pass writes them —
        // but only the enabled passes are added below, and the result reports nulls for the disabled routes.
        RenderTargetHandle prepassDepthNormal = graph.CreateTransient(
            "PrepassDepthNormal",
            new RenderTargetDescriptor(options.Width, options.Height, 1,
                TargetColorFormat.Rgba16Float, TargetDepthFormat.Depth32Float, 1));
        RenderTargetHandle gtaoOut = graph.CreateTransient(
            "GtaoOut",
            RenderTargetDescriptor.ColorOnly(options.Width, options.Height));
        RenderTargetHandle dofOut = graph.CreateTransient(
            "DofOut",
            RenderTargetDescriptor.ColorOnly(options.Width, options.Height));
        // The composite is the window's size even when the scene is smaller: one upscale here, and the UI pass
        // afterwards draws at the resolution the player is actually looking at.
        int outputWidth = options.OutputWidth ?? options.Width;
        int outputHeight = options.OutputHeight ?? options.Height;
        RenderTargetHandle composite = graph.ImportTarget(
            "Composite",
            RenderTargetDescriptor.ColorOnly(outputWidth, outputHeight, TargetColorFormat.Rgba8));
        RenderTargetHandle screen = graph.ImportTarget(
            "Screen",
            RenderTargetDescriptor.ColorOnly(outputWidth, outputHeight, TargetColorFormat.Rgba8));

        if (options.HasScene)
        {
            graph.AddPass("ShadowDepth", new ShadowDepthPassData(),
                pass => pass.Writes(shadowDepth, localShadowDepth));
            // §4.4: one prepass (depth + world normal, same render list) serving GTAO and DOF. With neither
            // enabled the node does not exist — the extra geometry pass is spent only when a reader exists.
            // (Tile depth ranges still come from the render-list geometry spheres; GPU depth readback for them
            // would stall the frame, so the prepass depth feeds the screen-space effects only, for now.)
            if (options.EnableGtao || options.EnableDof)
            {
                graph.AddPass("Prepass", new PrepassPassData(),
                    pass => pass.Writes(prepassDepthNormal));
            }

            graph.AddPass("Scene", new ScenePassData(),
                pass => pass.Reads(shadowDepth, localShadowDepth).Writes(sceneHdrMsaa));
            graph.AddPass("Resolve", new ResolvePassData(),
                pass => pass.Reads(sceneHdrMsaa).Writes(sceneHdr));

            // GTAO multiplies the resolved HDR before bloom extraction; DOF gathers after it. Each stage
            // rewires the next reader to its own output, so every combination composes without gaps.
            RenderTargetHandle bloomSource = sceneHdr;
            if (options.EnableGtao)
            {
                graph.AddPass("Gtao", new GtaoPassData(),
                    pass => pass.Reads(sceneHdr, prepassDepthNormal).Writes(gtaoOut));
                bloomSource = gtaoOut;
            }

            graph.AddPass("Bloom", new BloomPassData(),
                pass => pass.Reads(bloomSource).Writes(bloom));

            RenderTargetHandle compositeSource = bloomSource;
            if (options.EnableDof)
            {
                graph.AddPass("Dof", new DofPassData(),
                    pass => pass.Reads(bloomSource, prepassDepthNormal).Writes(dofOut));
                compositeSource = dofOut;
            }

            graph.AddPass("Composite", new CompositePassData(),
                pass => pass.Reads(compositeSource, bloom).Writes(composite));
        }

        graph.AddPass("UI", new UiPassData(),
            pass => pass.Reads(composite).Writes(composite).SideEffecting());
        if (options.RuntimeMode)
        {
            graph.AddPass("Present", new PresentPassData(),
                pass => pass.Reads(composite).Writes(screen).SideEffecting());
        }

        return new FrameGraphResult(
            graph, shadowDepth, localShadowDepth, sceneHdrMsaa, sceneHdr, bloom, composite, screen,
            options.EnableGtao || options.EnableDof ? prepassDepthNormal : null,
            options.EnableGtao ? gtaoOut : null,
            options.EnableDof ? dofOut : null);
    }
}
