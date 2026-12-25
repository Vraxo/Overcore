using Overcore.Core;
using Overcore.Rendering;

namespace Overcore.Components;

/// <summary>
/// Holds a frame-rate target by moving the scene's render scale — the loop that makes a benchmark number actionable:
/// measure a second of frames, decide once, and leave the resolution where the budget is met.
/// </summary>
/// <remarks>
/// <para>
/// Unscaled time, like the benchmark it complements: a game that runs at half speed on purpose is not a game that is
/// too slow, and a hit-stop must not be read as load. One measurement per <see cref="SampleSeconds"/> — a decision
/// per frame would chase the frame it is measuring.
/// </para>
/// <para>
/// The component only ever writes <see cref="RenderQuality.Scale"/>, which the renderer reads once per frame; it does
/// not touch cameras or targets itself, so removing it is the same as pinning the scale, and destroying it puts the
/// scale back where it found it (full resolution) rather than leaving a build mysteriously soft.
/// </para>
/// <para>
/// It is deliberately not clever: there is no prediction, no percentile, no per-pass attribution. Dropping the
/// resolution is the one lever that costs nothing but sharpness, and a build that has to drop it has a different
/// problem — one the debug views and the frame counters in <see cref="RenderDiagnostics"/> are there to name.
/// </para>
/// </remarks>
public class AdaptiveQuality : Script
{
    /// <summary>The frame rate the policy defends. 60 is the template's default and a Fortnite-shaped budget.</summary>
    public float TargetFps { get; set; } = 60f;

    /// <summary>The lowest scale the policy will pick. Half resolution is a quarter of the pixels.</summary>
    public float MinimumScale { get; set; } = RenderQuality.MinimumScale;

    /// <summary>How long one measurement runs for. Seconds.</summary>
    public float SampleSeconds { get; set; } = 1f;

    /// <summary>The scale the last decision left in place, for a HUD or a log line.</summary>
    public float CurrentScale => RenderQuality.Scale;

    /// <summary>The average frame time of the last measurement, in milliseconds.</summary>
    public float LastAverageFrameMs { get; private set; }

    private float _elapsed;
    private float _total;
    private int _frames;

    /// <summary>
    /// Whether the loop is allowed to move the scale. A benchmark run turns it off so the number it reports is the
    /// frame's rather than the adaptation's. Not named <c>Enabled</c>: that is the component switch, and it stops
    /// <see cref="Update"/> running at all — which would leave a benchmark unable to switch the loop back on.
    /// </summary>
    public bool Automatic { get; set; } = true;

    public override void Update(float deltaTime)
    {
        if (!Automatic)
        {
            return;
        }

        // Unscaled, and never the clamped maximum delta: a frame that took 2 s is a frame that took 2 s.
        float frameMs = Time.UnscaledDeltaTime * 1000f;
        if (!float.IsFinite(frameMs) || frameMs <= 0f)
        {
            return;
        }

        _elapsed += Time.UnscaledDeltaTime;
        _total += frameMs;
        _frames++;

        if (_elapsed < MathF.Max(SampleSeconds, 0.1f) || _frames == 0)
        {
            return;
        }

        LastAverageFrameMs = _total / _frames;
        _elapsed = 0f;
        _total = 0f;
        _frames = 0;

        float before = RenderQuality.Scale;
        AdaptiveQualityPolicy policy = new(
            TargetFrameMs: 1000f / MathF.Max(TargetFps, 1f),
            MinimumScale: MinimumScale);
        float next = policy.Next(before, LastAverageFrameMs);
        if (MathF.Abs(next - before) < 1e-4f)
        {
            return;
        }

        RenderQuality.Scale = next;
        Log($"{LastAverageFrameMs:0.0} ms average against a {1000f / MathF.Max(TargetFps, 1f):0.0} ms budget: " +
            $"render scale {before * 100f:0}% → {RenderQuality.Scale * 100f:0}%.");
    }

    /// <summary>Leaves the renderer at full resolution, so the loop cannot outlive the object that owned it.</summary>
    public override void OnDestroy()
    {
        RenderQuality.Scale = RenderQuality.MaximumScale;
        base.OnDestroy();
    }
}
