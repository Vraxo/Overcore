namespace Overcore.Rendering;

/// <summary>
/// A channel of the frame's inputs, drawn instead of the lit colour — the view a lighting or material bug is
/// found in, and the reason a side-by-side comparison can say *what* is wrong rather than that it looks off.
/// </summary>
/// <remarks>
/// <para>
/// The numbers are the contract with <c>scene.frag</c> and <c>skin.frag</c>: <c>uDebugView</c> is compared against
/// them by value, so inserting a member anywhere but the end silently changes what a channel means. New views go
/// on the end, and <see cref="Wireframe"/> stays last because it is the one view the shader does not draw — the
/// renderer switches the polygon mode instead, which is also why it cannot be composited with another.
/// </para>
/// <para>
/// The channel set is the engine's, not a template's: albedo, world normal, roughness, metallic and occlusion are
/// the surface inputs, shadow is the directional shadow factor, emission is what the surface adds, and
/// <see cref="Indirect"/> is the probe field — a view no engine with a black-box probe system can offer, and the
/// fastest way to see that a bake landed or that a room is not covered.
/// </para>
/// </remarks>
public enum DebugView
{
    /// <summary>The lit frame, fogged and tonemapped. The default.</summary>
    Off = 0,

    /// <summary>The surface albedo, unfogged and unshaded.</summary>
    Albedo = 1,

    /// <summary>The world-space normal, encoded as <c>n * 0.5 + 0.5</c>.</summary>
    Normals = 2,

    /// <summary>The perceptual roughness, as grey.</summary>
    Roughness = 3,

    /// <summary>The metallic flag, as grey.</summary>
    Metallic = 4,

    /// <summary>The surface occlusion (vertex or texture), as grey.</summary>
    Occlusion = 5,

    /// <summary>The directional shadow factor, as grey: white lit, black shadowed.</summary>
    Shadow = 6,

    /// <summary>What the surface emits on its own.</summary>
    Emission = 7,

    /// <summary>The probe field as irradiance, black where no probe covers the point.</summary>
    Indirect = 8,

    /// <summary>The same frame with faces outlined. Drawn by the renderer, not the shader.</summary>
    Wireframe = 9,
}

/// <summary>
/// What one frame drew, counted where the draws happen. Cheap enough to leave on: four increments per draw.
/// </summary>
/// <param name="DrawCalls">Draw calls issued by the scene's colour pass.</param>
/// <param name="Triangles">Triangles submitted by those calls, instances included.</param>
/// <param name="Instances">Instances submitted, so a run of forty reads as one call and forty instances.</param>
public readonly record struct FrameCounters(int DrawCalls, long Triangles, long Instances)
{
    /// <summary>Nothing drawn — a headless frame, or a frame that culled everything.</summary>
    public static FrameCounters Empty => default;

    /// <summary>
    /// Adds one call's counts. Instances default to one, which is a plain draw; neither a negative triangle count nor
    /// a negative instance count can be drawn, so both clamp at zero rather than making the totals lie.
    /// </summary>
    public FrameCounters Plus(long triangles, int instances = 1) =>
        new(DrawCalls + 1, Triangles + Math.Max(triangles, 0L), Instances + Math.Max(instances, 0));

    /// <summary>Adds another frame's counts.</summary>
    public FrameCounters Plus(in FrameCounters other) =>
        new(DrawCalls + other.DrawCalls, Triangles + other.Triangles, Instances + other.Instances);

    /// <summary>One line, for a benchmark readout or a log entry.</summary>
    public override string ToString() => $"{DrawCalls} calls, {Triangles} tris, {Instances} instances";
}

/// <summary>
/// The renderer's diagnostics, as process-wide state: the debug view a frame is drawn in and the counters the last
/// frame recorded.
/// </summary>
/// <remarks>
/// <para>
/// A static because the thing it describes is singular — one screen, one view, one last frame — and because a
/// script has no handle on the renderer to ask. Both halves are read by both backends each frame
/// (<c>OpenGLSceneRendererRenderPass</c>, <c>SceneRendererRenderPass</c>), which publish <see cref="LastFrame"/> when
/// the colour pass finishes.
/// </para>
/// <para>
/// Setting <see cref="View"/> is safe from any thread's point of view in the only sense that matters here: it is
/// an enum, and a frame that reads half of an old value reads the old value. Nothing in the frame depends on two
/// reads agreeing.
/// </para>
/// <para>
/// **One gap is still numbered here rather than claimed.** Veldrid has no timestamp queries in its API, so the GPU
/// timings stay null on that backend and the readout says so instead of reporting zero. <see cref="DebugView.Wireframe"/>
/// is drawn by both: OpenGL with a polygon mode, Veldrid with a wireframe twin of every colour-pass pipeline, because a
/// Veldrid pipeline bakes its fill mode (see <c>SceneRendererPipelines.EnsureWireframe</c>).
/// </para>
/// </remarks>
public static class RenderDiagnostics
{
    /// <summary>
    /// The channel every draw is rendered in. Read once per frame by the OpenGL pass; a change takes effect on the
    /// next frame, so a script may set it from <c>Update</c> without tearing the frame in flight.
    /// </summary>
    public static DebugView View { get; set; } = DebugView.Off;

    /// <summary>What the last completed colour pass drew.</summary>
    public static FrameCounters LastFrame { get; internal set; }

    /// <summary>
    /// The last GPU frame time a backend reported, in milliseconds, or null when the backend has no timestamp
    /// support. This is the number that separates a frame the GPU drew slowly from one the CPU was late submitting.
    /// With per-pass timings it is the sum of the passes' newest samples: one query per pass cannot be nested inside
    /// another, so the total is what the frame's passes accounted for.
    /// </summary>
    public static double? GpuFrameMs { get; internal set; }

    /// <summary>
    /// The mean GPU frame time over the backend's rolling window (a little under a second at 60 fps), or null when
    /// unknown. One frame is a sample; this is the number to quote — and the one a benchmark compares.
    /// </summary>
    public static double? GpuAverageMs { get; internal set; }

    /// <summary>Whether the frame's GPU time is measured at all, as opposed to read off the wall clock.</summary>
    public static bool HasGpuTiming => GpuFrameMs is not null;

    /// <summary>
    /// The last per-pass GPU times, in the order the frame ran them, or empty when the backend has no timestamps. A
    /// frame total says the GPU was slow; this says which pass was, without bisecting by turning effects off.
    /// </summary>
    public static IReadOnlyList<GpuPassSample> GpuPasses { get; internal set; } = [];

    /// <summary>Whether any pass has a GPU time, as opposed to only the frame total.</summary>
    public static bool HasPassTimings => GpuPasses.Count > 0;

    /// <summary>
    /// The current breakdown as one line — <c>scene 3.40 · shadow 1.10</c> — most expensive first and capped at
    /// <paramref name="maxPasses"/>, or empty when nothing was measured. The ordering rule lives here so the benchmark
    /// and any future HUD cannot disagree about what the expensive pass was.
    /// </summary>
    public static string DescribeGpuPasses(int maxPasses = 5) => DescribeGpuPasses(GpuPasses, maxPasses);

    /// <summary>The same breakdown for a list a caller holds; see <see cref="DescribeGpuPasses(int)"/>.</summary>
    public static string DescribeGpuPasses(IReadOnlyList<GpuPassSample> passes, int maxPasses = 5)
    {
        ArgumentNullException.ThrowIfNull(passes);
        if (passes.Count == 0 || maxPasses <= 0)
        {
            return string.Empty;
        }

        List<GpuPassSample> ordered = [.. passes];
        ordered.Sort((first, second) => second.AverageMs.CompareTo(first.AverageMs));

        int count = Math.Min(maxPasses, ordered.Count);
        string[] parts = new string[count];
        for (int i = 0; i < count; i++)
        {
            parts[i] = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{ordered[i].Pass} {ordered[i].AverageMs:0.00}");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Whether a view other than <see cref="DebugView.Off"/> is active — the flag a HUD reads.</summary>
    public static bool IsViewActive => View != DebugView.Off;

    /// <summary>
    /// Advances to the next view and returns it, wrapping from the last back to <see cref="DebugView.Off"/>. This
    /// is what a key bound to "cycle the debug view" calls.
    /// </summary>
    public static DebugView Cycle()
    {
        int count = Enum.GetValues<DebugView>().Length;
        View = (DebugView)(((int)View + 1) % count);
        return View;
    }

    /// <summary>The view's name, for a HUD readout. "Off" for <see cref="DebugView.Off"/>.</summary>
    public static string Describe(DebugView view) => view.ToString();
}
