using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using System.Globalization;
using System.Text;

namespace Overcore.Networking;

/// <summary>
/// The template's readout and benchmark — the Lootopia stand-in for <c>/?benchmark</c> and <c>&amp;view=</c>, which
/// a browser build gets from the URL and a native one gets from a key.
/// </summary>
/// <remarks>
/// <para>
/// <b>F2</b> runs a benchmark: half a second of warm-up that is thrown away (shader compile, first-use allocations,
/// the frame after the load all land there), then five seconds of frames measured from
/// <see cref="Time.UnscaledDeltaTime"/> — unscaled, because a benchmark that a hit-stop distorts is a benchmark of
/// the hit-stop — with the draw counts the renderer published for each of those frames. The summary is one log line
/// and stays on screen for ten seconds.
/// </para>
/// <para>
/// <b>F3</b> cycles the debug view (<see cref="DebugView"/>): albedo, world normals, roughness, metallic, occlusion,
/// the directional shadow factor, emission, the probe field, and wireframe. The first eight are drawn by the
/// fragment stages, the last by the rasteriser; all of them are the engine's, so this script is a key binding and a
/// readout rather than a renderer.
/// </para>
/// <para>
/// <b>F4</b> cycles the fixed benchmark cameras (<see cref="LootopiaBenchmarkViews"/>): the meadow, the peaks, the
/// shore, the storm wall and a pickup, each with a fixed pose, field of view and draw set, then back to the player's
/// camera. A benchmark run while one is active names it in the summary, because a frame time without its viewpoint is
/// a number nobody can reproduce.
/// </para>
/// <para>
/// The readout is refreshed four times a second: a Text re-lays out when its content changes, and typing at frame
/// rate would cost more than the thing being measured. The numbers themselves come from
/// <see cref="RenderDiagnostics"/>, which the colour pass publishes when it finishes.
/// </para>
/// </remarks>
public class LootopiaDiagnostics : Script
{
    /// <summary>The key that runs a benchmark.</summary>
    public Key BenchmarkKey { get; set; } = Key.F2;

    /// <summary>The key that cycles the debug view.</summary>
    public Key CycleViewKey { get; set; } = Key.F3;

    /// <summary>The key that cycles the fixed benchmark cameras, and then hands the camera back to the player.</summary>
    public Key CycleCameraKey { get; set; } = Key.F4;

    /// <summary>How long a benchmark measures for, after its warm-up. Seconds.</summary>
    public float BenchmarkSeconds { get; set; } = 5f;

    /// <summary>How long the summary stays on screen after a benchmark. Seconds.</summary>
    public float SummarySeconds { get; set; } = 10f;

    /// <summary>
    /// The adaptive loop, if the scene has one. A benchmark freezes it: a number measured while the resolution is
    /// moving is a number about the adaptation rather than about the frame.
    /// </summary>
    public AdaptiveQuality? Adaptive { get; set; }

    private const float WarmupSeconds = 0.5f;
    private const float ReadoutInterval = 0.25f;

    private readonly List<float> _frameMs = [];
    private Text? _text;
    private Camera? _camera;
    private LootopiaPlayerController? _controller;
    private float? _freeFieldOfView;

    private float _readoutTimer;
    private float _benchmarkElapsed;
    private bool _warmedUp;
    private bool _benchmarking;
    private string _summary = string.Empty;
    private float _summaryTimer;

    public override void Start()
    {
        _text = FindChild<Text>("DiagnosticsText");
        ShowReadout();
    }

    public override void Update(float deltaTime)
    {
        if (Input.WasKeyPressed(BenchmarkKey))
        {
            BeginBenchmark();
        }

        if (Input.WasKeyPressed(CycleCameraKey))
        {
            SetView(LootopiaBenchmarkViews.Next(ActiveView));
        }

        if (ActiveView is not null)
        {
            // Re-applied every frame rather than once: a camera-owned-by-nobody is a camera that stays put, and a
            // skipped frame here would be a benchmark frame from somewhere else.
            ApplyView();
        }

        if (Input.WasKeyPressed(CycleViewKey))
        {
            DebugView view = RenderDiagnostics.Cycle();
            Log($"Debug view: {RenderDiagnostics.Describe(view)}");
            _summary = string.Empty;
            _summaryTimer = 0f;
            ShowReadout();
        }

        if (_benchmarking)
        {
            StepBenchmark();
        }

        if (_summaryTimer > 0f)
        {
            _summaryTimer -= deltaTime;
            if (_summaryTimer <= 0f)
            {
                _summary = string.Empty;
            }
        }

        _readoutTimer -= deltaTime;
        if (_readoutTimer <= 0f)
        {
            _readoutTimer = ReadoutInterval;
            ShowReadout();
        }
    }

    /// <summary>
    /// The fixed camera in use, or null when the player owns the camera. Setting it through <see cref="SetView"/>
    /// disables the player controller, which is the point: a comparison frame has to be the same frame twice.
    /// </summary>
    public string? ActiveView { get; private set; }

    /// <summary>
    /// Switches to a fixed benchmark camera, or back to the player's when <paramref name="name"/> is null or unknown.
    /// The controller is disabled while a view is active and re-enabled when it is left, and the camera's own field of
    /// view is restored, so the view is a mode rather than a change to the project.
    /// </summary>
    public void SetView(string? name)
    {
        if (name is not null && !LootopiaBenchmarkViews.TryGet(name, out _))
        {
            name = null;
        }

        ActiveView = name;
        if (name is null)
        {
            if (_controller is not null)
            {
                _controller.Enabled = true;
            }

            if (_camera is not null && _freeFieldOfView is { } fieldOfView)
            {
                _camera.FieldOfView = fieldOfView;
            }

            _freeFieldOfView = null;
            Log("Benchmark camera: back to the player.");
            ShowReadout();
            return;
        }

        _controller ??= FindController();
        if (_controller is not null)
        {
            _controller.Enabled = false;
        }

        _camera ??= GameObject?.scene?.MainCamera;
        if (_camera is not null)
        {
            _freeFieldOfView ??= _camera.FieldOfView;
            LootopiaBenchmarkViews.TryGet(name, out LootopiaBenchmarkView view);
            _camera.FieldOfView = view.FieldOfView;
        }

        ApplyView();
        LootopiaBenchmarkViews.TryGet(name, out LootopiaBenchmarkView active);
        Log(FormattableString.Invariant(
            $"Benchmark camera: {active.Name} at ({active.Position.X:0.0}, {active.Position.Y:0.00}, {active.Position.Z:0.0}), yaw {active.Yaw:0.00}, pitch {active.Pitch:0.00}."));
        ShowReadout();
    }

    /// <summary>Puts the camera where the active view says, every frame: nothing else is allowed to move it.</summary>
    private void ApplyView()
    {
        if (ActiveView is null || !LootopiaBenchmarkViews.TryGet(ActiveView, out LootopiaBenchmarkView view))
        {
            return;
        }

        _camera ??= GameObject?.scene?.MainCamera;
        if (_camera?.GameObject is not { } cameraObject)
        {
            return;
        }

        cameraObject.Transform.WorldPosition = view.Position;
        cameraObject.Transform.WorldRotation = LootopiaPlayerController.LookRotation(view.Forward);
    }

    private LootopiaPlayerController? FindController()
    {
        if (GameObject?.scene is not { } scene)
        {
            return null;
        }

        foreach (GameObject candidate in scene.GameObjects)
        {
            if (candidate.GetComponent<LootopiaPlayerController>() is { } controller)
            {
                return controller;
            }
        }

        return null;
    }

    /// <summary>
    /// Starts a measurement. Public so a button, a console command or a test can run what F2 runs.
    /// </summary>
    public void BeginBenchmark()
    {
        if (Adaptive is not null)
        {
            Adaptive.Automatic = false;
        }

        _benchmarking = true;
        _warmedUp = false;
        _benchmarkElapsed = 0f;
        _frameMs.Clear();
        _summary = "Benchmarking…";
        _summaryTimer = 0f;
        Log($"Benchmark: {BenchmarkSeconds:0.0} s after {WarmupSeconds:0.0} s warm-up.");
        ShowReadout();
    }

    private void StepBenchmark()
    {
        // Unscaled: a benchmark measures the frame, not the game's opinion of time.
        float frameMs = Time.UnscaledDeltaTime * 1000f;
        _benchmarkElapsed += Time.UnscaledDeltaTime;

        if (!_warmedUp)
        {
            // The warm-up is discarded rather than averaged in: the first frames of a session are shader compiles
            // and one-off allocations, and reporting them as the frame cost would be a lie in the other direction
            // from hiding them.
            if (_benchmarkElapsed >= WarmupSeconds)
            {
                _warmedUp = true;
                _benchmarkElapsed = 0f;
            }

            return;
        }

        if (frameMs > 0f)
        {
            _frameMs.Add(frameMs);
        }

        if (_benchmarkElapsed < BenchmarkSeconds)
        {
            return;
        }

        _benchmarking = false;
        if (Adaptive is not null)
        {
            // Back to the loop it interrupted, at the scale the benchmark froze rather than at full resolution.
            Adaptive.Automatic = true;
        }

        _summary = Summarize();
        _summaryTimer = SummarySeconds;
        Log(_summary);
        ShowReadout();
    }

    private string Summarize()
    {
        if (_frameMs.Count == 0)
        {
            return "Benchmark: no frames measured.";
        }

        List<float> sorted = [.. _frameMs];
        sorted.Sort();

        double total = 0;
        foreach (float frameMs in sorted)
        {
            total += frameMs;
        }

        float average = (float)(total / sorted.Count);
        float p99 = sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.99))];
        FrameCounters counters = RenderDiagnostics.LastFrame;

        // The GPU's own mean, when the backend measures it: a wall-clock average that matches this one is a frame the
        // GPU drew, and one that does not is a frame the CPU could not submit in time.
        string gpu = RenderDiagnostics.GpuAverageMs is { } gpuMs
            ? FormattableString.Invariant($"{gpuMs:0.00} ms gpu")
            : "gpu n/a";

        // Which pass the GPU time went to, most expensive first: a total says the GPU was slow, this says what to turn
        // down. Empty on a backend with no timestamps, which is why the parenthetical is conditional.
        string breakdown = RenderDiagnostics.DescribeGpuPasses(4);
        if (breakdown.Length > 0)
        {
            gpu = FormattableString.Invariant($"{gpu} ({breakdown})");
        }

        // The camera the number was measured from, in the line itself: a frame time without its viewpoint is a number
        // nobody can reproduce, and the fixed views exist to make exactly those numbers comparable.
        string camera = ActiveView is null ? "free camera" : FormattableString.Invariant($"view {ActiveView}");

        return string.Format(CultureInfo.InvariantCulture,
            "Benchmark: {0} frames over {1:0.0} s — {2:0.0} fps avg, {3:0.00} ms avg / {4:0.00} min / {5:0.00} p99 / "
            + "{6:0.00} worst — {7} calls, {8} tris, {9} inst ({10}) — {11} — {12}",
            sorted.Count,
            BenchmarkSeconds,
            1000.0 / Math.Max(average, 0.001),
            average,
            sorted[0],
            p99,
            sorted[^1],
            counters.DrawCalls,
            FormatCount(counters.Triangles),
            FormatCount(counters.Instances),
            RenderDiagnostics.Describe(RenderDiagnostics.View),
            gpu,
            camera);
    }

    private void ShowReadout()
    {
        // Bound on first use as well as in Start, so a HUD that builds its children after this component exists
        // still gets a readout rather than a script with nowhere to write.
        _text ??= FindChild<Text>("DiagnosticsText");
        if (_text is null)
        {
            return;
        }

        FrameCounters counters = RenderDiagnostics.LastFrame;
        float frameMs = Time.UnscaledDeltaTime * 1000f;

        // "gpu —" rather than a zero when the backend has no timestamps: an unmeasured frame is not a free one.
        string gpu = RenderDiagnostics.GpuFrameMs is { } gpuMs
            ? FormattableString.Invariant($" · gpu {gpuMs:0.0} ms")
            : " · gpu —";

        StringBuilder builder = new();
        builder.Append(FormattableString.Invariant(
            $"{(frameMs > 0f ? 1000.0 / frameMs : 0f):0} fps · {frameMs:0.0} ms{gpu}\n"));
        string view = ActiveView is null ? string.Empty : FormattableString.Invariant($" · view {ActiveView}");
        builder.Append(FormattableString.Invariant(
            $"{counters.DrawCalls} calls · {FormatCount(counters.Triangles)} tris · {FormatCount(counters.Instances)} inst · render {RenderQuality.Scale * 100f:0}%{view}\n"));

        if (_benchmarking)
        {
            builder.Append(_warmedUp
                ? FormattableString.Invariant($"benchmarking… {BenchmarkSeconds - _benchmarkElapsed:0.0} s\n")
                : "benchmarking… warm-up\n");
        }
        else if (_summary.Length > 0)
        {
            builder.Append(_summary).Append('\n');
        }

        builder.Append(FormattableString.Invariant(
            $"F2 benchmark · F3 view: {RenderDiagnostics.Describe(RenderDiagnostics.View)}"));

        _text.Content = builder.ToString();
    }

    /// <summary>
    /// One decimal place above a thousand, thousands separators below: a triangle count is read as a magnitude, and
    /// <c>1.24 M</c> is read faster than <c>1234567</c>.
    /// </summary>
    private static string FormatCount(long value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000.0).ToString("0.00", CultureInfo.InvariantCulture) + " M",
        >= 10_000 => (value / 1_000.0).ToString("0.0", CultureInfo.InvariantCulture) + " k",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    private T? FindChild<T>(string name) where T : Component
    {
        if (GameObject is null)
        {
            return null;
        }

        foreach (Transform child in GameObject.Transform.Children)
        {
            T? found = FindIn<T>(child.GameObject, name);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindIn<T>(GameObject gameObject, string name) where T : Component
    {
        if (gameObject.Name == name)
        {
            T? found = gameObject.GetComponent<T>();
            if (found is not null)
            {
                return found;
            }
        }

        foreach (Transform child in gameObject.Transform.Children)
        {
            T? found = FindIn<T>(child.GameObject, name);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
