# Adaptive Quality

A frame-rate target held by moving the scene's render scale: measure a second of frames, decide once, and leave the
resolution where the budget is met.

> **Status: landed on both backends.** `RenderQuality` holds the scale, `AdaptiveQualityPolicy` decides it,
> `AdaptiveQuality` is the component that feeds the decision, and each driver applies it per frame — OpenGL and
> Veldrid draw the same scene-space passes at the render size and composite once into the window. The Lootopia
> template runs the component and shows the scale in its diagnostics readout. §5 lists what this is not.

## 1. Why the render scale, and not something else

There are three levers in a frame: what is drawn (culling, LOD), how it is drawn (shaders, passes), and at what
resolution. The first two change what the player sees; the third only changes how sharply they see it, and its cost
scales with the *square* of the factor. That makes it the right thing to give up first and the right thing to give
back last — and it is what the comparison target's `quality.ts` does.

The scale applies to the **scene**, not to the interface. The 3D passes (prepass, scene, GTAO, DOF, bloom) draw at
the scaled size and the composite stretches the result into a full-resolution target; the UI pass draws into that
target afterwards, at full size. So dropping to 75 % costs the world a little sharpness and costs the HUD nothing —
the text stays crisp at the size the window is.

## 2. The scale

`RenderQuality` (`src/Overcore/Rendering/RenderQuality.cs`) is one clamped float in `[0.5, 1]`, read by each
driver once per frame. Both do the same three things with it:

```csharp
(int renderWidth, int renderHeight) = RenderQuality.RenderSize(windowWidth, windowHeight);
_postProcessor.SetRenderSize(renderWidth, renderHeight);   // OpenGL: the blur's scratch, rebuilt at the new size
FrameGraph.Build(new FrameGraphOptions
{
    Width = renderWidth, Height = renderHeight,            // the scene's targets
    OutputWidth = windowWidth, OutputHeight = windowHeight, // the imported composite and the window
});
```

Veldrid's driver does the same per frame without a post-processor to size — it keeps its own half-size bloom scratch
when the scene is smaller than the window, and uses the manager's when it is not.

At full scale every number is the one it would have been — the graph builds at the window's size, the passes draw at
it, and the composite's "upscale" is a copy the GPU does for free. The clamp is not decorative: above one would
invent pixels, and zero would divide the window by nothing.

It is static, like `RenderDiagnostics`, because there is one screen — and because a script has no handle on the
renderer to ask. That is what lets the component below, a settings menu or a benchmark harness move it.

## 3. The decision

`AdaptiveQualityPolicy` is a pure function — `Next(scale, averageFrameMs)` — which is the whole reason it can be
tested exhaustively without a GPU:

| Measurement | Decision |
| --- | --- |
| over the budget (> 16.67 ms at 60 fps) | drop 0.1 |
| under 85 % of the budget | raise 0.05 |
| between them | hold |

Three details that matter more than the table:

- **The band is the hysteresis.** A build that uses 90 % of its budget sits still: raising would walk it into the
  overrun it just left, and dropping would throw away resolution it does not need to. Without the band, an adaptive
  build at the edge of its budget oscillates once a second for ever.
- **Drops are bigger than raises.** Losing frames is a worse experience than losing sharpness, so the policy leaves
  badness quickly and returns to quality slowly.
- **Every result is quantized to 0.05.** Ten possible resolutions rather than a continuum, so the renderer rebuilds
  its targets a handful of times instead of on every measurement.

`AdaptiveQuality` (a `Component`, so **Inspector → Add Component → Adaptive Quality**) samples unscaled frame time —
a game that runs at half speed on purpose is not a game that is too slow — for `SampleSeconds` (one second by
default), decides once, and writes `RenderQuality.Scale`. Destroying it puts the scale back at full resolution
rather than leaving a build mysteriously soft.

**A benchmark freezes it.** `LootopiaDiagnostics` disables the component for the duration of an F2 run: a number
measured while the resolution is moving is a number about the adaptation rather than about the frame.

## 4. Reading it

- The template's readout shows `render 100%` beside the counters, so a drop is visible in the same glance as the
  frame time that caused it.
- A transition logs once: `18.4 ms average against a 16.7 ms budget: render scale 90% → 80%.`
- `DebugView` channels and `FrameCounters` are unaffected by the scale — the counters count what the scene drew, and
  the views show the inputs, both at whatever resolution is current.

## 5. Honest gaps

- **No automated coverage of the upscale.** Both drivers honour the scale, but nothing runs a GPU in CI: the policy
  and the scale have tests, the resize-and-composite path has none, so a change to the composite's source or viewport
  is caught by a person looking at the screen. The graphs' descriptor accounting (scene at `Width`, composite at
  `OutputWidth`) is the part a test could hold.
- **No per-pass scaling.** Shadow resolution, GTAO's radius in texels and the bloom chain are unscaled; at 0.5 the
  shadow atlas costs as much as at 1.0, so the scale does not buy everything it could. Scaling the shadow atlas with
  the scale is the next lever and a visible one (shadow edges soften), which is why it is not simply turned on.
- **No temporal upscale.** The composite is a bilinear stretch, so 75 % looks like 75 % rather than like a resampled
  90 %. TAA/FXAA-class reconstruction is a separate increment.
- **No percentile.** The policy reads the mean of a second; a build with a good mean and a bad 99th percentile will
  sit at full resolution and stutter. That is deliberate — dropping resolution does not fix a stutter whose cost is
  in one frame — but it does mean the F2 benchmark is still how a hitch is found.
- **Veldrid has no debug views or GPU timers.** This is not about the scale — the backend draws the lit frame in every
  `DebugView` channel and reads its frame time off the wall clock. OpenGL's second increment (debug channels, §
  render-diagnostics) has no Veldrid counterpart.
- **Not persisted.** The scale is per-session state; a settings menu would have to write it to project configuration,
  which the renderer has no story for yet.
