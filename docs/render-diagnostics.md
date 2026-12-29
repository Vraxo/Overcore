# Render Diagnostics

Two things a renderer owes whoever is comparing it to another renderer: **a way to see its inputs** and **a number
for what a frame cost**. Both are engine state (`Overcore.Rendering.RenderDiagnostics`), consumed by the OpenGL
backend, and exposed in a template by two keys.

> **Status: landed on both backends.** `DebugView` channels are drawn by the OpenGL `scene.frag` / `skin.frag` plus a
> rasteriser state for wireframe, and by the Veldrid scene stage through one uniform in its lighting block plus a
> wireframe twin of each colour-pass pipeline;
> `FrameCounters` are counted where the draws happen and published when the colour pass finishes, on either backend;
> `GL_TIME_ELAPSED` queries publish the GPU's own time per pass on OpenGL, and the frame total as their sum (§3b);
> `SnapshotDiff` turns two captures into the one number a reference-image job can fail on, and `SnapshotGate` turns
> that number into a pass or a fail (§3d). The Lootopia template binds **F2** (benchmark) and **F3** (cycle the view)
> and shows a readout. §6 lists what this is not.

## 1. Why this is a feature and not a debug leftover

The Lootopia comparison is made side by side with a three.js build that ships `/?benchmark` and
`&view=albedo|normals|roughness|bakedao|shadow|ao|wireframe`. Two consequences, both of which are about *legibility*
rather than eye candy:

- **A channel says what is wrong.** "The meadow looks flat" is a taste argument; the roughness view showing every
  blade at 0.9 is a bug report. A renderer that can only show the composed frame makes every difference in a
  comparison a matter of opinion.
- **A number says whether it got better.** Frame time, draw calls and triangles are the terms in which the two
  builds are actually compared, and a change that improves the picture at 3× the draw calls should be visible as
  such on the same screen.

The channels are deliberately the *engine's* inputs rather than the template's: albedo, world normal, roughness,
metallic and occlusion are the surface, shadow is the directional shadow factor, emission is what the surface adds
on its own, and **indirect is the probe field** — a view only an engine whose probe system is its own can offer, and
the fastest way to see that a bake landed or that a room is not covered.

## 2. The channels

`DebugView` (`src/Overcore/Rendering/RenderDiagnostics.cs`) is compared by number against `uDebugView` in the OpenGL
lit stages and against `DebugSettings.x` in the Veldrid scene stage. **The numbers are a contract**: a member inserted
anywhere but the end silently redefines an existing channel, so new views go on the end and
`RenderDiagnosticsTests.DebugView_NumbersAreTheShaderContract` pins them.

| Value | View | Drawn by | Shows |
| --- | --- | --- | --- |
| 0 | `Off` | — | the lit, fogged, tonemapped frame |
| 1 | `Albedo` | fragment | the base colour, unshaded |
| 2 | `Normals` | fragment | the world normal, encoded `n · 0.5 + 0.5` |
| 3 | `Roughness` | fragment | perceptual roughness, as grey |
| 4 | `Metallic` | fragment | the metallic flag, as grey |
| 5 | `Occlusion` | fragment | surface occlusion, as grey |
| 6 | `Shadow` | fragment | the directional shadow factor: white lit, black shadowed |
| 7 | `Emission` | fragment | what the surface emits on its own |
| 8 | `Indirect` | fragment | the probe field as irradiance, black where uncovered |
| 9 | `Wireframe` | rasteriser | the lit frame with faces outlined |

Two decisions worth stating:

- **The channels replace the colour rather than tinting it**, and **fog is skipped** in them. A fogged albedo view is
  a lie about the albedo, and a view that is 80 % lit frame is not a view of anything.
- **Wireframe is a fill mode, not a shader branch.** OpenGL sets it once around the object passes and clears it before
  the pass returns, because it is a state change rather than a per-draw decision — and because a wireframe that
  skipped the fragment work would not tell you what the fragment work costs. Veldrid bakes fill into the pipeline, so
  the same channel costs ten pipelines there: the colour pass's ten states with `PolygonFillMode.Wireframe`.
  They are cooked the first time the channel is drawn against a target and dropped when that target changes, so a
  session that never opens the view never pays for them. A device whose `FillModeWireframe` feature is absent cannot
  fill lines at all; it warns once and draws the lit frame, which is the only thing left to draw.

The Veldrid stage implements the same table with one difference it states rather than hides: its channel 8 reads the
global environment probe's irradiance cube, because that backend lights probes from cubes rather than from a
spherical-harmonic pair. Both answer "is anything bouncing here"; only the OpenGL one is band-convolved.

Off costs one uniform compare per fragment, which is why it can stay in the shipped shader rather than being a
build variant.

## 3. The counters

`FrameCounters(DrawCalls, Triangles, Instances)` is accumulated by `OpenGLSceneRenderer.CountDraw` at the seven
`GL.DrawElements*` sites in the colour pass, and by `SceneRendererRenderPass.CountDraw` at Veldrid's three colour-pass
draw sites (the script run, the instanced run and the per-material draw); each publishes `RenderDiagnostics.LastFrame`
when its pass finishes. Reset at the top of the pass, so a frame that throws publishes the previous frame's counts
rather than a half-counted one.

- **One call, forty instances** — counted as one call and forty instances, which is the distinction that makes an
  instancing win legible.
- **The colour pass only.** Shadow-map draws, GTAO, DOF, bloom, the final pass and the UI are not in the count. That
  is the same convention the comparison target uses, and it is the count a scene is tuned against; a total of every
  pass would move with the screen resolution and mean less.
- **Nothing is a timing.** These are counts, and count-based work is cheap enough to leave on: four increments per
  draw.

## 3a. A frame that can be compared

A frame time is only a number about the scene if the scene is the same one. The template's **F4** cycles five fixed
cameras (`LootopiaBenchmarkViews`: `meadow`, `peaks`, `shore`, `storm`, `loot`) with fixed poses, a fixed 64° field of
view and — while one is active — a disabled player controller, so nothing moves between two runs. The benchmark names
the camera in its summary, because a frame time without its viewpoint is not reproducible.

This is the native counterpart of the browser build's `?benchmark=meadow|bend|village|frost`, and deliberately not a
copy of it: those names are places on its island. The property that matters is the one it shares — a fixed viewpoint,
a fixed FOV and a fixed draw set — which is what makes two builds comparable at all rather than comparable-looking.

## 3b. The GPU's own time, per pass

`RenderDiagnostics.GpuPasses` comes from `GL_TIME_ELAPSED` timestamp queries in `OpenGLGpuTimer`, bracketing **each
pass** rather than the frame. The graph's executor opens a region around every `ExecutePass`, and the interface is a
region too — it submits draw work, and leaving it unnamed would put its cost inside whichever pass ran last. The
readout prints `gpu 8.4 ms` beside the wall-clock number, or `gpu —` when the backend has none; the F2 benchmark adds
the breakdown, most expensive first: `gpu 8.40 ms (scene 5.10 · shadow 1.40 · ui 0.80 · composite 0.30)`.

`GpuFrameMs` / `GpuAverageMs` are then the **sums** of the passes, and that is a constraint rather than a choice:
OpenGL refuses to begin a `GL_TIME_ELAPSED` query while another is active, so a frame bracket and a pass bracket
cannot coexist. The sum is the better number anyway — a gap between it and the wall clock is GPU work submitted
outside every pass, which is itself the finding.

Four things make it trustworthy rather than merely present:

- **It does not block.** Three queries rotate *per pass*; each frame polls the finished ones with
  `GL_QUERY_RESULT_AVAILABLE` before reading. Reading a query the GPU has not finished stalls the CPU until it does —
  the measurement would change the thing it measures. A result that lands two frames late is still that pass's sample.
- **It is a window, not a frame.** `GpuPassTimings` holds the last 32 samples per pass (about half a second at 60
  fps), so a single query landing between two frames of unequal cost is not a regression. A negative, non-finite or
  nameless reading is dropped rather than averaged: a driver reporting nonsense must not move a quoted number.
- **The report follows the frame, not its history.** A frame whose graph no longer has a bloom pass stops naming one,
  and the executor's `RetainPasses` deletes the queries that went with it — on the first frame only, since a repeated
  graph is compared and left alone.
- **It says when it cannot measure.** A context without timestamp support logs once and leaves every property null;
  the readout shows `gpu —`. Reporting zero would read as a free frame.

The comparison it enables is the point: a wall-clock average that matches the GPU's is a frame the GPU drew, and one
that does not is a frame the CPU could not submit in time. That is the difference between turning a setting down and
looking for the wrong bug.

## 3c. A frame you can keep

**F12** toggles snapshots: one a second, to `Snapshots/snap_<date>_<time>.png`, on both backends through the same
`SnapshotWriter`. The captured image is the **composite** — the scene after tone mapping, bloom and grain, before the UI
is drawn over it — so a snapshot is the picture and not the editor around it, at interface resolution rather than window
resolution. That is the frame a build with no editor at all would show, which is what makes it comparable with one.

The writer owns the parts that fail quietly. It creates its directory, because `Snapshots/` need not exist on a fresh
checkout. It forces the extension to `.png` rather than trusting the caller, because a PNG called `.bmp` is a file that
opens in one viewer and not the next. And it owns the row order: OpenGL's first row is the bottom of the image and says
so, while Veldrid's staging copy is top-down and reads the channel order off the staging texture's own format instead of
assuming BGRA — a red/blue swap is a plausible-looking image that a comparison would blame on the renderer.

## 3d. Two captures, compared

`SnapshotDiff.Compare` takes the two RGBA8 buffers a snapshot produces and answers the only question a reference image
can answer: **how many pixels moved, and by how much**. `CompareFiles` does the same for two PNGs on disk, and
`Highlight` paints the answer — changed pixels red, the reference dimmed grey behind them — so a person can see *where*
rather than only *how much*.

The tolerance is part of the comparison rather than an afterthought. Two renders of one scene are never byte-identical:
encoders differ, drivers differ in the last bit, and a composite that goes through tone mapping differs by one or two
counts all over. `DefaultTolerance` is 2, so a channel may move that far and still be the same pixel; anything past it
counts as changed, and the delta is reported either way. `WorstDelta` and `MeanDelta` are both reported for the same
reason: a small area of large change averages down to nothing in the mean, and a mean that says "nothing changed" over a
picture with a missing light in one corner is the failure mode worth designing out.

A size mismatch is refused rather than rescaled. Two captures of different sizes are different cameras; comparing them
would produce a number that looks like a measurement and is not one.

A comparison is a measurement, and a build needs a verdict, so the rule is a class rather than a number inside a
workflow file: `SnapshotGate` judges a diff against two thresholds and says which one tripped. **A tenth of a percent of
the frame** may differ — a stray pixel or two does not fail a build, a culled object or a light that stopped drawing
does — and **a quarter of a count** of mean change is allowed across the whole frame. The second rule is the interesting
one, because a per-pixel tolerance is blind to the failure it catches: a capture that came out one count brighter
everywhere moved no pixel past the tolerance, so the diff calls the two pictures the same, and the mean still moved a
whole count, which is not quantisation but the same scene under a different tone curve. `JudgeFiles` does the comparison
and the judgement in one call and returns the reason as a sentence naming the threshold that was crossed.

The loop around the rule is `SnapshotBaseline`: a directory of PNGs named after the view they capture, with `Check` to
compare a capture against one, `Report` to write the highlight beside it and `Approve` to accept a new picture. It is
files rather than a database because a reference image should be openable, reviewable as a diff and replaceable in one
deliberate call — and the `.diff.png` lands next to the `.png` it disagrees with, so a red build arrives with the picture
that explains it. A missing baseline throws instead of passing, because a first run that is green because nothing was
ever recorded is worse than no check at all, and approving a capture of a different size is refused: a baseline that
quietly resized itself compares nothing, so deleting the old one is how a resolution change is agreed to.

One capture at a time is not how a template is checked, so `SnapshotSurvey` compares a whole directory of captures
against the store in one pass. It reports rather than throws: a view with no baseline is an ordinary thing, so it comes
back as `Unapproved` instead of ending the run, and a capture that could not be compared at all — a different size, a
file that is not an image — is one `Error` among the others. Captures are read in ordinal order by name, so two surveys
of one directory read the same way, and `Describe` puts the whole run into one line naming only what did not match:
`3 of 5 captures match the baseline — market (differs), sky (no baseline)`.

`GpuRenderTests` runs the comparison against a real driver, so neither half of it is theory any more (§6). What the
repository still does not have is the job: a machine whose driver is pinned hard enough to keep a baseline, drawing on
every build.

## 4. The benchmark

`LootopiaDiagnostics.BeginBenchmark()` — bound to **F2** — discards half a second of warm-up (shader compiles, first
frame allocations) and then measures five seconds of frames from `Time.UnscaledDeltaTime`, unscaled because a
benchmark that a hit-stop distorts is a benchmark of the hit-stop. It reports:

```
Benchmark: 312 frames over 5.0 s — 61.4 fps avg, 16.28 ms avg / 14.10 min / 24.90 p99 / 31.44 worst
           — 214 calls, 1.24 M tris, 980 inst (Off) — 9.87 ms gpu
```

Average, minimum, 99th percentile and worst frame, plus the counters from the last measured frame. The summary goes
to the log and stays on screen for ten seconds; a live readout of frame time, counts and the active view refreshes
four times a second, because a `Text` re-lays out when its content changes and typing at frame rate would cost more
than the thing being measured.

A benchmark freezes the adaptive loop if the scene has one ([Adaptive Quality](adaptive-quality.md)): a number
measured while the render scale is moving is a number about the adaptation rather than about the frame. The live
readout also shows the scale the frame is being drawn at, beside the counters.

**p99 matters more than the average here.** A Fortnite-sized frame budget is 16.6 ms, and a build whose average is
fine but whose p99 is 40 ms stutters — which is exactly the defect an average hides.

## 5. Using it

- **In the template:** run Lootopia, press **F3** until the view you want, press **F2** for a number. The readout is
  top-left.
- **In a script:** `RenderDiagnostics.View = DebugView.Indirect;` and read `RenderDiagnostics.LastFrame`. Both are
  process-wide because the thing they describe is singular — one screen, one view, one last frame — and because a
  script has no handle on the renderer to ask.
- **For a capture:** **F12**, then look in `Snapshots/`. One per second while it is on, `.png`, the composite at
  interface resolution — the picture, without the editor drawn over it (§3c).
- **In a custom shader:** `uDebugView` is declared in the built-in stages; a variant that wants to honour the views
  declares the same uniform and branches on the same numbers, and one that ignores it draws its own frame in every
  view, which is its own kind of answer.

## 6. Honest gaps

- **Nothing compiles the Veldrid stages the way CI compiles the OpenGL ones.** `glslangValidator` runs over the OpenGL
  stages because they are files on disk; the Veldrid stages are strings, so
  `VeldridShaderCompilationTests` compiles them through Shaderc instead — the same compiler the engine calls at run
  time, so a stage that passes there is a stage that builds. It extracts the literals from the renderer sources and
  reflects the composed skinning stages; it does not check that the resulting SPIR-V is *linked* to the pipelines that
  use it.
- **There is a rule, a store, a survey and a test, and still no job.** `SnapshotGate` says whether a comparison passes,
  `SnapshotBaseline` keeps the reference images and settles disagreements, and `GpuRenderTests` proves the comparison
  tells two renders of one scene from the same scene without its sun. What no workflow file does is run any of it: that
  needs a machine whose driver is pinned hard enough for a committed baseline to survive an update, and CI's Mesa is a
  moving target — a reference image that fails on every driver update costs more than it catches, which is why the job
  is the last piece rather than the first. The comparison *across* backends is further away still: the two renderers
  have never been diffed against each other, and all nine channels answer on both — channel 9 on Veldrid through its
  pipeline twins — without a test that checks they answer with the same picture.
- **GPU timing is OpenGL's only.** Veldrid exposes no timestamp queries at all, so its readout shows `gpu —` and no
  breakdown; the bookkeeping (`GpuPassTimings`) and the formatting are backend-neutral, so a backend that grows
  queries would only have to publish into them. The numbers themselves are also driver-reported and unvalidated: no
  test in this repository runs a GL context, so the ring and the averaging are tested and the queries are not.
- **Captures are written, never compared.** §3c gives the three.js build's `docs/graphics/` loop its capture half — a
  key, a fixed camera, a PNG, either backend — but nothing diffs two captures, so a regression is still found by
  looking at them side by side. A tolerance comparison needs a per-pixel delta and a home for the baselines, and it
  would have to run inside a job that has a GPU, which the current CI matrix does not.
- **The channels are per-material-invariant.** There is no per-object debug tint (e.g. "show me which objects are
  instanced"), which would be a fourth per-draw uniform and a different increment.
