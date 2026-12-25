namespace Overcore.Rendering;

/// <summary>
/// The fraction of the window the 3D scene is rendered at, before the composite stretches it back to full size.
/// </summary>
/// <remarks>
/// <para>
/// One number, one place, read by the OpenGL driver once per frame: shading cost scales with its square, and the UI
/// does not — the interface is drawn into the full-resolution composite target, so a dropped scale costs the scene
/// its sharpness and costs the HUD nothing. That is the whole reason the scale exists as a renderer setting rather
/// than as a camera setting.
/// </para>
/// <para>
/// It is static for the same reason <see cref="RenderDiagnostics"/> is: there is one screen. A process-wide value
/// also means a script with no handle on the renderer can tune it — <see cref="Overcore.Components.AdaptiveQuality"/>
/// does exactly that, and a benchmark harness or a settings menu can set it directly. Setting it is safe from any
/// thread: it is a float, and a frame that reads half an old value reads a usable value.
/// </para>
/// </remarks>
public static class RenderQuality
{
    /// <summary>The lowest scale the renderer honours: half the window in each axis, a quarter of the pixels.</summary>
    public const float MinimumScale = 0.5f;

    /// <summary>The highest scale: one scene pixel per window pixel, which is the default.</summary>
    public const float MaximumScale = 1f;

    private static float _scale = MaximumScale;

    /// <summary>
    /// The scene's render scale in <c>[0.5, 1]</c>. Outside that range the value is clamped rather than trusted: a
    /// scale of zero would divide by nothing and a scale above one would invent pixels.
    /// </summary>
    public static float Scale
    {
        get => _scale;
        set => _scale = float.IsFinite(value) ? Math.Clamp(value, MinimumScale, MaximumScale) : MaximumScale;
    }

    /// <summary>Whether the scene is being drawn at full window resolution.</summary>
    public static bool IsFullResolution => _scale >= MaximumScale - 1e-4f;

    /// <summary>
    /// The scene's render size for a window size: at least one pixel per axis, so a tiny viewport under a low scale
    /// still has a target to draw into.
    /// </summary>
    public static (int Width, int Height) RenderSize(int windowWidth, int windowHeight)
    {
        float scale = _scale;
        int width = Math.Max(1, (int)MathF.Round(Math.Max(windowWidth, 1) * scale));
        int height = Math.Max(1, (int)MathF.Round(Math.Max(windowHeight, 1) * scale));
        return (width, height);
    }
}

/// <summary>
/// The policy that moves <see cref="RenderQuality.Scale"/> while a frame is being measured: drop a step when an
/// average frame overruns its budget, raise one when it has room to spare, and hold still in between.
/// </summary>
/// <param name="TargetFrameMs">The frame budget in milliseconds — 16.67 for 60 fps.</param>
/// <param name="MinimumScale">The floor the policy will not go below.</param>
/// <param name="MaximumScale">The ceiling it will not go above.</param>
/// <param name="DropStep">How much one decision removes when a frame is over budget.</param>
/// <param name="RaiseStep">How much it adds when a frame is comfortably inside it.</param>
/// <param name="RaiseMargin">
/// The fraction of the budget a frame must sit under before the policy raises the scale. This is the hysteresis:
/// at 0.85, a frame using between 85 % and 100 % of its budget leaves the scale alone, so a build at the edge of
/// its budget does not oscillate between two resolutions once a second.
/// </param>
/// <param name="Quantum">The granularity of the scale: 0.05 means the number of distinct resolutions is ten, not a
/// continuum, which keeps a rebuild of the render targets from happening on every tiny measurement change.</param>
public readonly record struct AdaptiveQualityPolicy(
    float TargetFrameMs,
    float MinimumScale = RenderQuality.MinimumScale,
    float MaximumScale = RenderQuality.MaximumScale,
    float DropStep = 0.1f,
    float RaiseStep = 0.05f,
    float RaiseMargin = 0.85f,
    float Quantum = 0.05f)
{
    /// <summary>A policy for a frame-rate target: 60 fps is a 16.67 ms budget.</summary>
    public static AdaptiveQualityPolicy ForFrameRate(float framesPerSecond) =>
        new(1000f / Math.Max(framesPerSecond, 1f));

    /// <summary>
    /// The next scale for an average frame of <paramref name="averageFrameMs"/>. A measurement that is not a
    /// positive finite number leaves the scale alone: a paused or first frame is not evidence about the frame cost.
    /// </summary>
    public float Next(float scale, float averageFrameMs)
    {
        float minimum = Math.Clamp(MinimumScale, 0.05f, RenderQuality.MaximumScale);
        float maximum = Math.Clamp(MaximumScale, minimum, RenderQuality.MaximumScale);
        float current = Math.Clamp(scale, minimum, maximum);

        if (!float.IsFinite(averageFrameMs) || averageFrameMs <= 0f || !float.IsFinite(TargetFrameMs) ||
            TargetFrameMs <= 0f)
        {
            return current;
        }

        float next;
        if (averageFrameMs > TargetFrameMs)
        {
            next = current - MathF.Max(DropStep, 0f);
        }
        else if (averageFrameMs < TargetFrameMs * Math.Clamp(RaiseMargin, 0f, 1f))
        {
            next = current + MathF.Max(RaiseStep, 0f);
        }
        else
        {
            return current;
        }

        // The floor and the ceiling win over the grid: a policy whose limits are not multiples of its quantum
        // returns the limit rather than a scale just past it.
        return Math.Clamp(Quantize(next), minimum, maximum);
    }

    /// <summary>
    /// Snaps a scale to the policy's granularity, inside the renderer's own range. Quantizing *down* on a drop and
    /// *up* on a raise would be a nicer promise, but rounding to nearest is what makes a raise from 0.95 reach 1.0
    /// instead of stopping a quantum short for ever.
    /// </summary>
    public float Quantize(float scale)
    {
        float quantum = MathF.Max(Quantum, 0.001f);
        return Math.Clamp(MathF.Round(scale / quantum) * quantum, RenderQuality.MinimumScale, RenderQuality.MaximumScale);
    }
}
