# Rendering pipeline: one graph, no fixed light ceiling

> **Status: design contract; increments 1–2 (§7) are implemented on both backends, increment 3's pure core and
> both receivers have landed, increment 4 is in (graph core + both drivers migrated), and increment 3's prepass plus increment 5's GTAO/DOF have landed** — increment 3 so far is `ForwardPlus` (`Rendering/Pipeline/ForwardPlus.cs`): CPU tile assignment
> (range-sphere vs tile frustum slice, geometry-sphere depth ranges standing in for the §4.4 prepass until the
> graph exists), mask + budget selection by coverage-then-intensity with counted drops, and the light-table
> packing. The OpenGL receiver uploads table + tile lists as one packed texture on Texture16 (`OpenGLTiledLightTexture`) —
> declared only where a seventeenth texture unit exists, since the lit stages already use sixteen elsewhere
> (`OVERCORE_TILED_LIGHTS` gates the sampler and loops) — and both OpenGL fragment stages evaluate locals through
> the tile loop; the `MaxPointLights`/`MaxSpotLights` 4+4 constants are deleted there. The Veldrid receiver
> mirrors it with a structured buffer in set 0 (the lighting UBO shrinks from 30 vec4s to 7, fog still last;
> the skinned pipelines share the fragment stage, so one tile loop covers both). Increment 3's remaining piece,
> the §4.4 depth/normal prepass, has since landed as a graph node on both backends (see §4.4's implementation
> note for what it feeds today and what it does not). Increment 4 so far is the pure `RenderGraph`
> (`Rendering/Pipeline/RenderGraph.cs`): declared pass reads/writes, compile-time culling (side-effecting
> passes explicit), lifetime-based transient pooling, and `FrameGraph.Build` writing §1's sequence once —
> executed by `OpenGLRenderGraphExecutor` / `VeldridRenderGraphExecutor` beside their backends. Both drivers
> (`OpenTKRenderer.RenderFrame`, `VeldridRenderer.RenderFrame`) now build this graph and execute it with
> handlers over today's sub-renderers, in the same order; target ownership stays with the sub-renderers this
> step (handlers adopt pooled targets pass by pass), so pooling is structural before it is load-bearing.
> Increment 1:
> `RenderList.BuildOpaqueStatic` decides the opaque static pass once, backend-neutrally, and repeated draws of
> one mesh/material submit as a single instanced call (`OpenGLInstancedMeshData` + the `OVERCORE_INSTANCED` stage
> variant; Veldrid's second vertex layout slot); increment 2 adds `LODGroup` selection in the builder (screen
> height from the culler's FOV, one claimed level per group per frame) and per-material constant batching
> (OpenGL: `MaterialConstantCache`, once per material per program per frame; Veldrid: a property-block memo per
> slot — cross-renderer slot *sharing* on Veldrid is deferred, and LOD still changes only the colour list, the
> shadow level pick belonging to §4.8). Increment 5 is in: `Volume` (`Rendering/Volume.cs`) with
> the pure `VolumeStack` blending maths §4.5 keeps testable, resolved first-enabled-wins at scene scope like
> `SceneFog`/`Shadows`; both composites are the uber pass (exposure → Reinhard|Aces|AgX|None → strip LUT +
> saturation/contrast/gain → vignette/grain/CA → encode) and both bright passes take their threshold from the
> settings, so a scene without a Volume reproduces today's frame exactly. GTAO-lite and DOF (§4.5) have since
> landed on the prepass (hemisphere-sample AO, depth-gather DOF — the lite forms §4.4/§4.5's notes describe).
> Increment 6 is in: the `RenderTexture` asset (`Rendering/RenderTexture.cs`, a `ScriptableObject` in the
> catalog) named by `Camera.TargetTexture`, rendered graph-less by extra cameras before the main pass on both
> backends, and `Graphics.DrawMeshInstanced` script instances grouped into the list's `ScriptRuns` — see §4.6's
> implementation note. Increment 7 is in (see §4.7's implementation note — the CPU occlusion core plus streaming cells with the HLOD
> impostor swap), and increment 4's pooled-target adoption is complete (scene, resolve, prepass, GTAO, bloom and DOF
> draw into the executors' pooled targets on both backends; only the composite import and the bloom
> blur's backend-internal temp remain); §4.8 has since landed (both depth passes draw the caster subset
> `RenderList.BuildShadowCasters` decides), and with it increment 6's Lootopia gate: the meadow is one shared
> tuft mesh submitted as script instances (per-frame placements + tints), a custom `vertex()` reading each
> tuft's root from the new `v.instanceOrigin`, and the merged-patch path deleted; the §8 shadow atlas has since landed too (16 casting locals in one 2048² atlas texture, §4.8's note). This code was written without a compiler
> available (§10's table pins the list, the ladder, the assignment, the graph rules and the upload decisions in `RenderListTests`, `LodGroupTests`,
> `ForwardPlusTests`, `RenderGraphTests`, `MaterialBatchingTests`, `RenderTextureTests`, `OcclusionGridTests`, `StreamingCellTests` and `ShadowCasterListTests`; the GPU draws — including the gated twelve-lamp test in
> `GpuRenderTests` — are unverified until a build runs). This is the next layer after
> [Culling](culling.md), [Shadows](shadows.md) and [Materials & PBR](materials.md): the structure that decides
> *in what order, with what state, and to which targets* a frame is drawn. Today that structure is two hand-written
> pass sequences — `OpenTKRenderer.RenderScenePass` and `VeldridRenderer.RenderFrame` — each walking the scene and
> binding state on its own. This document contracts their replacement: a backend-neutral **render list** and
> **render graph**, **Forward+ clustered lights**, and a **`Volume` post-processing stack**, lowered to both
> backends. The increments (§8) land in an order where each one is independently testable and shippable; §9 lists
> what stays honestly out of reach even when they have all landed.
>
> The motivating scale is the Lootopia template grown to a Fortnite-like proof of concept: a dense POI (thousands of
> props and foliage instances, hundreds of lamps, buildings occluding buildings) rather than the current flat
> ~150 m island with a few dozen actors. §8's acceptance scene is written against that scale. Nothing here is
> Fortnite-the-game — no building replication, no dedicated server; those are the netcode layer
> ([Netcode](netcode.md)) and depend on the instancing in §4.2, not the other way round.

Before this layer, the renderer's ceiling is fixed numbers and per-object state, and both are visible in ordinary
scenes:

- `scene.frag` sums **one** directional light (the first found, `OpenGLSceneProgram.cs:530`), `Take(4)` point lights
  and `Take(4)` spot lights (`OpenGLSceneProgram.cs:550,564`; `MaxPointLights`/`MaxSpotLights` are `4` at
  `OpenGLSceneRenderer.cs:18-19`). The Veldrid backend truncates identically (`SceneRendererRenderPass.cs:143-144`).
  A fifth lamp does not dim — it is not drawn, in scene enumeration order, so which lamps survive is an accident of
  authoring order.
- At most **four** local lights cast shadows (`ShadowFrame.maximumLocalLights`, `ShadowFrame.cs:157`), and the
  shadow list is built before either backend knows which lights the camera can even see.
- Every visible submesh costs a full state upload: five texture binds, `UploadMaterial(model)`,
  `UploadEnvironment(...)` (a reflection-probe resolve per submesh centre) and `UploadShadows(...)`
  (`OpenGLSceneRendererMaterialBinding` via `DrawBound`), then one `GL.DrawElements`. Veldrid does the per-submesh
  equivalent — two resource-set binds and `DrawIndexed(..., instanceCount: 1, ...)`
  (`SceneRendererRenderPass.cs:126-128`). There is no instancing, no batching, and no sorting by material: opaque
  geometry submits in scene order. Transparent geometry is the one sorted pass, back-to-front by bounds centre.
- The finish is hardcoded twice: bloom from a fixed `threshold = 1.1` brightpass (`post_brightpass.frag`) with a
  fixed ten-iteration blur, composited through Reinhard tonemapping and a `pow(linear, 1/2.2)` gamma
  (`post_composite.frag`; the same Reinhard in Veldrid's `FinalPassRenderer.cs:124`). Exposure is a single `float`
  plumbed `Engine.Exposure` → `IRenderer.RenderFrame`. There is no `Volume`, no tone-mapper choice, no grading, and
  no public `RenderTexture`, so a game cannot add even one screen-space effect of its own: custom shaders
  (`docs/shaders.md`) inject into the surface stage only, run on OpenGL only, and cannot read the finished frame.
- Culling is per-object over a flat list (`docs/culling.md` §8 already records this): no LOD levels, no occlusion,
  no spatial partition. Every in-frustum object submits, however small on screen or however hidden behind a wall.

That mix — a fixed light budget, per-submesh state, and a hardcoded finish — is exactly what Unity's Scriptable
Render Pipeline (URP/HDRP: render graph, Forward+, GPU instancing, Volumes) exists to remove. It is also, unlike
most of what remains, **entirely re-derivable**: the maths (tile light assignment, instanced draws, ACES, screen-
space AO) is published, the inputs Overcore already has are the right ones (a backend-neutral `ViewCuller`, a pure
`ShadowFrame`, shared PBR shader sources, an HDR MSAA target), and everything except the upload and the draw is
arithmetic over lists — testable without a window, which is the property `docs/culling.md` and `docs/shadows.md`
both lean on. What follows contracts building the leaner version rather than Unity's: one pipeline, not two, and
no Shader Graph editor in scope (§9).

## 1. The model: a list, then a graph

Two backend-neutral CPU structures, built once per frame, replace the two hand-written walks:

1. **Render list** (§4.2) — *what* will be drawn, decided once: draws grouped and sorted, repeated meshes
   instanced, LOD levels chosen, shadow casters marked. Pure arithmetic over the scene, the `ViewCuller` and the
   `ShadowFrame`; both backends consume the same list, so they drop and group identically by construction rather
   than by parity discipline.
2. **Render graph** (§4.1) — *in what order and into which targets*: a small per-frame DAG of passes with declared
   inputs/outputs and lifetimes. Each backend lowers the same graph to its own FBO/resource pool. Passes that
   exist today — shadow depth, skybox, opaque, transparent, particles, bloom, composite, UI — become nodes, which
   is what makes a depth/normal prepass (for SSAO/GTAO) or an extra camera an added node instead of a forked
   renderer.

The frame both backends run today is the graph in embryo, and writing it as one makes the shared shape explicit:

```
shadow depth (casters, per light)          OpenGL: OpenGLShadowRenderer      Veldrid: VeldridShadowRenderer
scene → HDR MSAA (skybox, opaque,          OpenGL: _sceneRenderer.Render     Veldrid: SceneRenderer.Render
  skinned, transparent, particles)                                            + outline for the selection
resolve MSAA → HDR                       OpenGL: ResolveMsaa                 Veldrid: ResolveRenderer
bloom (brightpass + blur)                OpenGL: RenderBloom                 Veldrid: BloomRenderer
composite (exposure + tonemap) → LDR     OpenGL: Composite                   Veldrid: FinalPassRenderer
UI                                       OpenGL: into the composite FBO      Veldrid: VeldridUIRenderer to swapchain
present / editor texture                 OpenGL: BlitToScreen                Veldrid: swapchain
```

Two existing contracts the graph must not break, because other layers lean on them:

- **The host contract.** `OpenTKRenderer.GetSceneTextureHandle()` / `CompositeFramebuffer` is how the native
  editor's ImGui viewport and the headless/PhotinoX host (`docs/webeditor-host.md`) display the game view. The
  graph's final scene pass must still land in a texture a host can sample, in editor, runtime and headless modes.
- **The scene may be smaller than the composite.** `FrameGraphOptions.OutputWidth`/`OutputHeight`, when set, size the
  imported composite and the window instead of the viewport, so a reduced render scale (docs/adaptive-quality.md) draws
  every scene pass smaller and upscales once, in the composite; the UI pass then draws at the window's resolution.
  Unset, it is the viewport, which is what full-resolution drawing wants.
- **UI is not graded.** UI composites *after* tonemapping in both backends today (into the composite target, or to
  the swapchain). Volumes (§4.5) grade the scene only; the HUD stays crisp and un-tonemapped, as Unity's stack
  does. A future "grade the UI too" toggle is a graph edge, not an accident.

## 2. What exists today, and stays

The pipeline replaces *submission and finishing*, not the shading work these layers already do; each is an input
the graph consumes:

| Piece | State | File |
| :--- | :--- | :--- |
| Visibility policy (mask, layer distances, frustum, per-submesh) | One `ViewCuller` per frame, both backends | `Rendering/Culling/`, `docs/culling.md` |
| Shadow structure (cascades, local-shadow descriptors, caster rules) | Pure `ShadowFrame`, budget of 4 casting locals | `Rendering/Shadows/`, `docs/shadows.md` |
| PBR lighting (GGX/Smith/Schlick, split-sum IBL, probe blending) | Shared shader sources, two compilations | `EditorResources/Shaders/scene.frag`, `skin.frag`; `docs/materials.md` |
| HDR MSAA scene target + resolve + bloom | `Rgba16f` MSAA, fixed threshold/iterations | `OpenTK/OpenGLPostProcessor.cs`, `Rendering/BloomRenderer.cs` |
| Custom surface shaders | `vertex()`/`surface()` injection, OpenGL only, ≤4 textures, 16-sampler lit ceiling | `docs/shaders.md` |
| Instanced particles | The one instanced draw in the engine: scratch arrays that double, one `DrawElementsInstanced` | `OpenTK/OpenGLParticleRenderer.cs:370` |
| Terrain chunking | Spatial subdivision with a default 64 m chunk, runtime sub-objects hidden from the hierarchy | `Terrain/TerrainChunkManager.cs` — the precedent for §4.7's cells |
| Additive scene loading | `LoadSceneAsync(..., Additive)` over Addressables bundles | `docs/addressables.md` §6 — the precedent for §4.7's streaming |
| Headless capture | Off-screen render path a webview host drives | `Rendering/Headless/`, `docs/webeditor-host.md` |

## 3. The three ceilings, stated plainly

### 3.1 Lights are a fixed slot count, truncated in enumeration order

Constants, not budgets: 1 directional + 4 point + 4 spot reach the shader on both backends, and which lights those
are is whichever enumerates first after the layer-mask filter (`OpenTKRenderer.cs:157`,
`OpenGLSceneProgram.cs:550,564`; Veldrid mirrors it). Lighting a POI interior at dusk — forty lamps, shopfronts,
streetlights — is impossible to even approximate: the fifth lamp vanishes, and adding an unrelated lamp earlier in
the hierarchy can switch a different lamp off. Forward+ (§4.3) replaces slots with per-tile lists, which is the
standard fix and the published one. Note what it does *not* fix: shadow-casting lights stay budgeted (§4.8) —
lit-by and shadowed-by are separate budgets in every engine that has both, Unity included.

### 3.2 Draws pay full material state per submesh, in scene order

`DrawBound` re-binds five textures, re-uploads the model matrix, re-resolves the reflection probe at the submesh
centre and re-uploads shadows *for every submesh of every object*, then draws once. Nothing is grouped by mesh,
material or program variant, so a scene of N identical crates costs N × (binds + uploads + draws). The engine's
own workarounds document the cost: Lootopia's grass was thousands of tufts *merged into patch meshes* because, in
`LootopiaGrass.cs`'s former words, "an instanced renderer would pass each tuft's origin per instance; here every vertex
carries it" — trading vertex memory and per-patch granularity for the absence of instancing. (The merge is gone
now — §4.6's gate made the meadow one instanced tuft mesh; the quote stays because it names the cost exactly.) §4.2's render list
sorts by (pass, program variant, material, mesh) and instances repeats, so material state uploads once per frame
(the SRP-Batcher shape) and per-draw state shrinks to an instance matrix.

### 3.3 The finish is hardcoded, and games cannot extend it

There is exactly one place to change the image end-to-end (two, counting Veldrid), and it is engine code:
`post_composite.frag`'s Reinhard + gamma, a brightpass threshold of 1.1, ten blur iterations, and the
`Engine.Exposure` float. No ACES/AgX, no LUT grading, no vignette, no film grain, no chromatic aberration, no
depth of field, no screen-space AO, no anti-aliasing choice beyond MSAA. And no seam for a game to add its own:
with no public render target and no pass a script can register, a scope-zoom picture-in-picture, a surveillance
camera, or a replay effect is not writable in `GameScripts.dll` at all. §4.5 (Volumes) fixes the finish; §4.6
(render targets) fixes the seam.

## 4. The target design

### 4.1 Render graph

Proposed, in the style of the existing pure layers — built per frame by the pipeline definition, executed by a
backend executor:

```csharp
// Proposed shapes; names are the contract this document argues for, not shipped API.
public sealed class RenderGraph
{
    public RenderTargetHandle CreateTransient(string name, RenderTargetDescriptor descriptor);
    public PassHandle AddPass<T>(string name, Action<PassBuilder<T>> build);   // reads/writes declared
    public void Execute(IRenderBackendExecutor backend, FrameContext frame);   // lifetimes resolved here
}
```

The rules that make it a graph rather than a list of lambdas:

- **Every pass degraph culling first:** a pass whose outputs nothing reads this frame (a render target nobody
  displays, an editor pass in runtime mode) is skipped whole, before any draw inside it is considered.
- **Deletion is silent only where it is safe:** skipping a pass that writes a *declared* target is the graph's
  job; skipping a pass with side effects (UI into the composite) must be an explicit node property, pinned by
  test, because the current code's ordering bugs have all been of the "this pass assumed that target was bound"
  kind (see the depth-pass/MSAA-target note at `OpenTKRenderer.cs:118-121`).

Both executors lower the same graph; that is the parity mechanism. Where the backends genuinely differ — OpenGL's
immediate FBO binds vs Veldrid's recorded command list — the difference lives in the executor, once, instead of
in every pass.

### 4.2 Render list: sort, group, instance, LOD

One backend-neutral builder per frame, sitting where `ViewCuller` is built today in both `RenderFrame`s:

```text
scene objects ─▶ ViewCuller (mask · distance · frustum · submesh)      [exists]
             ─▶ LOD selection by screen height (§4.7)                  [new]
             ─▶ group by (pass, program variant, material, mesh)       [new]
             ─▶ instance runs for repeated static draws                [new]
             ─▶ sort: opaque front-to-back within group,
                      transparent back-to-front (existing rule)        [kept]
             ─▶ RenderList ─▶ colour passes (both backends)
                           └▶ caster subset ─▶ shadow passes (§4.8)
```

- **Instancing key** is `(mesh, material slot material, program variant, cast/receive-shadow flags, alpha mode)`.
  Anything differing in the key draws separately — correctness first, grouping second. Repeated `MeshRenderer`s
  sharing a key instance automatically above the same threshold particles already use (a growing scratch buffer,
  `OpenGLParticleRenderer`'s shape); a script-facing `Graphics.DrawMeshInstanced(mesh, material, matrices)` is
  the same buffer filled by hand, and is what Lootopia's grass and a build-piece preview want (§9 keeps skinned
  instancing out: characters keep per-instance bone palettes, there are few of them, and the palette texture is
  already per-draw today).
- **Per-instance data** is one interleaved buffer — model matrix (or position/quaternion/scale where the backend
  prefers), plus a `Vector4` tint/state lane. The state lane is the Fortnite-shaped need: a build piece's damage
  tint, a foliage instance's wind phase, a prop's on/off — one slot, shader-defined meaning, no per-object
  material clones.
- **Material state uploads once per frame** into a per-material constant block (the SRP-Batcher shape), so a
  sorted run of draws binds textures and constants once and pays only the instance buffer. Variant programs —
  custom `surface()` shaders included — are visible shader *variants* of the pass, keyed like Unity's, so the
  sorter can group them; Veldrid's current "ignores custom shaders" becomes an explicit executor verdict
  (magenta + log, as OpenGL already does on compile failure) rather than a silent different picture.
- The list is **pure**: `List → RenderList` is arithmetic over bounds, transforms and material identity, pinned
  by table tests in the `CullingTests` style (§10), and a frame that wants a profiler can dump *why* a draw
  grouped, instanced or split — the same reason-naming `CullReason` already gives for disappearance.

### 4.3 Forward+: lights stop being slots

Tiled assignment first, clustered only if profiling demands it: the screen is divided into tiles (e.g. 16×16 px);
each tile receives the point/spot lights whose range sphere intersects the tile's frustum slice (tile depth range
from the depth prepass or the tile's min/max depth — a 2.5D compromise documented here rather than discovered
later). Assignment is **CPU-side over the frame's light list** in the first increment: Overcore's OpenGL backend
targets GL 4.x drivers where compute is not uniformly safe to assume (macOS), and a CPU tile pass over a few
hundred lights is microseconds of list arithmetic — the pure, testable shape this codebase prefers. The results
upload as a storage buffer of light indices per tile plus the light table; the receiver loops its tile's list.
GPU compute culling is a later optimisation behind the same interface, not a prerequisite.

Consequences worth contracting now:

- **No truncation.** One directional + N local lights, bounded by memory, not by a shader constant. The
  "which lamps exist" accident of enumeration order disappears; exceeding a sane budget becomes a logged,
  ordered-by-importance decision (§8 increment 3 names the ordering key: screen coverage, then intensity).
- **`Light.CullingMask` becomes per-light data**, finally matching Unity's per-surface semantics that
  `docs/culling.md` §3 could only approximate at frame level: the mask rides in the light table entry and the
  tile test folds it in, so iterating `docs/culling.md` §8's caveat closes in passing.
- **`Light.Range` and cone angles become culling truth.** Today range is a shader falloff only; in Forward+ the
  same numbers build the assignment spheres, so a light that *looks* 50 m wide *is* assigned 50 m wide — the
  picture and the cost agree, as with the frustum sharing the drawn projection in `docs/culling.md` §2.

### 4.4 Depth/normal prepass

Increment 3 needs tile depth ranges; GTAO (§4.5) needs normals. One prepass — colourless depth + world normal,
writing the HDR target's depth plus a normal buffer — serves both, drawn from the same render list with a
prepass variant. It is a graph node (§4.1), so a scene with Forward+ off or GTAO off skips it whole. This is the
one place the design spends bandwidth to buy back the fixed-function limit: accepted deliberately, and bounded
to one extra geometry pass over the visible list.

> **Implementation note (landed):** both backends draw the prepass from the same render list as the scene pass
> (static + instanced runs, plus the skinned walk), through a normal-only fragment variant of the scene vertex
> stages, into a dedicated full-resolution target (RGBA16F world normal + sampleable D32 depth) — the HDR
> target's own depth is untouched, since the scene pass writes depth itself. The node exists only when GTAO or
> DOF is enabled in the frame's resolved `Volume` (§4.5); Forward+ alone does not summon it, because tile depth
> ranges still come from the render-list geometry spheres (GPU depth readback for ranges would stall the frame
> — the one deliberate deviation from this section's "feeds tile depth ranges", revisited if a GPU-side
> assignment ever lands). Alpha cutout is not honoured in the prepass, so GTAO/DOF treat cutout geometry as
> solid; transparent and custom-shader objects are excluded entirely and read as background. GTAO is the lite
> hemisphere-sample form (12 samples, centre-pixel range check), not the full multi-slice horizon algorithm;
> DOF is a single-pass CoC gather with the usual silhouette bleed. Both are graph nodes between resolve and
> composite (`Prepass → Scene → Resolve → Gtao → Bloom → Dof → Composite`, each stage rewiring the next
> reader to its own output), and both are off — no node, no pass — when the scene's Volume does not ask.

### 4.5 Volumes: the finish becomes data

Unity's `Volume` is a component carrying a profile of effect overrides, blended by weight and by camera priority.
Overcore's idiom for per-scene render settings is already there — `Shadows.Resolve` and `SceneFog` are
first-enabled-component-wins, serialised by reflection, editable in both inspectors with no new controls. The
proposal follows it exactly:

- A **`Volume`** component (proposed) on a scene object, first enabled wins at scene scope in v1 — the
  `Shadows` rule — holding named effect blocks. Volume *blending* (multiple volumes, trigger boxes, camera
  priority weights) is explicitly a later increment; scene-global first is what Lootopia and the acceptance scene
  need, and it keeps the blending maths (weighted override of defaults) testable in isolation.
- **One uber composite node** in the graph applies, in order: exposure → tone-mapper → grading → vignette/grain/
  chromatic aberration → output encode. Effects fold into the existing Reinhard path as choices, not
  replacements: `Tonemapper = Reinhard | Aces | AgX | None` (Reinhard stays the default, so existing scenes and
  `docs/color-consistency.md`'s WYSIWYG behaviour are unchanged until a scene opts in), `Exposure` overrides
  `Engine.Exposure` when a Volume is present (the float remains the fallback — no scene breaks), bloom gains
  threshold/intensity over today's constants.
- **Grading** is a 3D LUT texture (asset-referenced like other textures) plus saturation/contrast/gain scalars —
  the cheapest large part of "Fortnite look", and the reason ACES alone is not the increment.
- **Screen-space AO (GTAO)** and **depth of field** read the §4.4 prepass in their own graph nodes before the
  uber pass; motion blur and TAA are named future nodes (§9), not silently half-built.

### 4.6 Render targets and cameras

- A **`RenderTexture`** asset (proposed: width/height/depth/format, `ScriptableObject`-shaped like `TerrainData`,
  so it round-trips through the existing asset system) that `Camera.TargetTexture` can name. The graph executes
  the camera's pass list into it. This is the seam §3.3 lacked: scopes, minimap renders, replay cameras become
  writable game code.
- **Multiple cameras are a graph consequence, not a rewrite** — but the caller contracts change honestly:
  `IRenderer.RenderFrame` takes *one* `mainCamera` and `Engine` passes `SceneManager.MainCamera` (first enabled
  `Camera`, `Scene.cs:337`). Increment 6 (§8) keeps that signature for the main camera and renders extra
  target-bound cameras before it; camera stacking (UI camera over scene camera) is out of scope until a template
  needs it.

> **Increment 6 is in** (both backends): `RenderTexture` (`Rendering/RenderTexture.cs`) is a
> `ScriptableObject` in the catalog — size clamped ≥1, colour `Rgba8`/`Rgba16Float` (`None` coerces to
> `Rgba8`), depth, 1–8 MSAA samples — and `Camera.TargetTexture` names it. The asset owns no GPU state: the
> driver that renders into it publishes the sampleable texture through `ITexture.GetBackendHandle()` (a GL
> texture id; an `Overcore.Texture` on Veldrid), and throws until then. Extra cameras are *graph-less* for
> now — a deliberate deviation from the bullet above: each enabled target-bound camera (the main camera's own
> `TargetTexture` is ignored) runs the scene pass directly before the main graph, reusing the same camera-state
> builder (culler, layer-filtered lights, shadow frame) at the target's aspect. OpenGL draws into per-asset
> framebuffers the driver owns (multisampled assets resolve by blit); Veldrid clones the main MSAA target's
> signature at the asset's size so the existing pipelines bind unchanged, then resolves through the shared
> resolve renderer (half-float) or a dedicated one (8-bit). Each extra camera renders its own shadow maps into
> the shared targets; the main graph re-renders its own afterwards, so order makes the overwrite safe.
> `Graphics.DrawMeshInstanced` queues per-frame script instances (optional per-instance tints; Blend materials
> refused) that the list groups into `ScriptRuns` — submesh 0, always instanced, uncullled, drawn by every
> camera and cleared by the drivers at frame end. On OpenGL a script instance's custom shader is honoured
> through an instanced variant whose `vertex()` runs per instance with `v.instanceOrigin` set from the
> instance matrix's translation column (the attribute lanes are pinned at locations 7–11 in the stage source,
> so the variant reads the same instance buffer as the standard program; the variant cache is
> `_staticInstancedVariants`, prepared per frame like the static ones, and `Variant(custom, instanced: true)`
> composes it). Veldrid ignores custom shaders as everywhere, so a scripted grass there draws unbended.
> The Lootopia gate landed with it: the meadow is one shared five-blade tuft mesh drawn as script instances —
> `LootopiaGrass.Build` returns the mesh plus per-tuft placements (scale + translation, deliberately no turn:
> `vertex()` bends in object space and the wind/player-push must stay world-aligned) and tints (the drift
> colour, linearised) — submitted every frame by `LootopiaIslandBuilder.Update`, since script instances are
> not retained. The merged-patch path (one mesh per 22 m patch, every vertex carrying its tuft's root in
> UV1) is deleted; the trade is instancing's usual one, that every tuft is the same five blades, varied by
> placement scale and tint alone.

### 4.7 LOD, occlusion, streaming

In dependency order, each reusing a precedent already in tree:

- **`LODGroup`** (proposed component): level meshes + screen-height thresholds, selected by the render list
  (§4.2) from the bounds `ViewCuller` already computes. Hybrids judged "too small to matter" collapse to the
  coarsest level — including, at the furthest step, an impostor billboard mesh, reusing the `SpriteRenderer`
  machinery rather than inventing a second one. LOD changes the *colour* list in v1; shadow casters use the
  level the shadow camera's own screen-height test picks (§4.8), so physics and shadows don't pop on different
  frames.
- **Occlusion, CPU first:** a coarse cell/BVH test over opaque bounds — the triangle-BVH pattern the lightmap
  baker already carries (`LightmapTriangleBvh`) pointed at visibility instead of bake rays. GPU hi-z occlusion
  is a later graph node behind the same list interface; CPU cells are enough to skip a POI's far side and are
  testable without a context.
- **Streaming cells:** island-scale worlds arrive as additive Addressables scenes (§2) around the player,
  HLOD-impostor-swapped when distant — the terrain's chunk manager (`TerrainChunkManager`, 64 m default chunks
  hidden from the hierarchy) is the shape, with cells as authored scene fragments instead of generated terrain.
  Texture mip streaming (force-mip bias by distance, tail-only residency) is named in §9: the bundle system
  loads whole entries today (`docs/addressables.md` §8), and pretending otherwise would be dishonest here.

> **Increment 7 (occlusion half) is in** (both backends): `OcclusionGrid`
> (`Rendering/Culling/OcclusionGrid.cs`) divides the view into a 48×27 direction-space grid; the render-list
> builder stamps it with every collected candidate's world bounds (a cell stamps only when all four corner
> rays and the centre ray hit the bounds — corner coverage implies whole-cell coverage for a convex cone)
> and submits only candidates whose every touched cell is stamped nearer than their closest point, less a
> half-metre margin. Opt-in per camera (`Camera.OcclusionCulling`, default off); shadow casters, skinned
> and transparent draws are unaffected, and script instances are never occluded. The stated approximation:
> a stamp's depth is the maximum entry distance sampled at five points in the cell, so entry distance can
> vary a little beyond the samples within a cell — the margin absorbs that, and footprints err large while
> stamps err small everywhere else.

> **Increment 7 (streaming half) is in** (backend-neutral, in the scene update): a host scene carries one
> `StreamingManager` (`Components/StreamingManager.cs` — focus object or main camera, per-frame load/unload
> budgets) and one `StreamingCell` per fragment (`Components/StreamingCell.cs` — additive-scene address, cell
> bounds size centred on its object, load/unload/impostor radii, and the impostor's `SpriteRenderer`).
> `SceneStreamingStep` runs after `LateUpdate` in started scenes: it measures the focus to each cell's bounds,
> pumps finished loads on the scene thread (rejecting arrivals the focus has already passed), starts loads
> nearest-first and unloads farthest-first within budget, and switches each impostor — shown exactly while the
> detailed scene is absent and the focus is inside the impostor radius, hidden the moment the scene opens.
> Load/unload radii differ, so the band between them is hysteresis, not a reload loop. Additive loads no longer
> replace the active scene (a fragment is a guest in the host world; `StreamingCellTests` pins it). Still owed
> on this half: the walking-the-island profiler gate itself, which needs a build and a real island scene to
> measure, and texture mip streaming, which stays §9 future work.

### 4.8 Shadows consume the list

The depth passes stop walking the scene on their own: casters are the render list's caster subset, filtered by
each light's cascade/local fit exactly as `ShadowFrame` does today (`docs/shadows.md`), so colour and depth
cannot disagree about what exists — culling.md §5's "one policy" extended from *visibility* to *submission*.
Two budgets stay separate and stated: the local-light budget is a shadow-map memory budget (unaffected by
Forward+ lighting), and it is now an atlas rather than a count — §8's follow-on landed once the graph existed
to host it (the note below).

> **§4.8 is in** (both backends): `RenderList.BuildShadowCasters(objects, culler)` decides the subset once —
> caster role (including `ShadowsOnly` and skinned meshes, which the colour list excludes), the camera's layer
> policy, and exactly one LOD level per group picked by the same screen-height test over the caster-valid
> levels. The frustum deliberately does not apply: an off-screen caster still shadows into the slice, and the
> per-light mask + per-cascade/local fit the depth passes already applied remain their local tests on top of
> the subset (`ShadowCasterListTests` pins the subset on both counts). Both shadow renderers now iterate
> `ShadowCasterInstance`s instead of walking the scene with `ShadowCasters.Collect`, and local shadows render
> into tiles of one atlas texture: the 4-casting-local cap — a layer-array budget — is gone, replaced by a
> texel budget (`LocalShadowAtlas`: admission by count first at 256² tiles, then resolutions grow toward each
> light's ask in admission order; 16 lights / 64 faces in one 2048² depth texture, receivers mapping through
> per-face rects packed beside the matrices with PCF taps clamped into the tile). `ShadowFrameTests` pins
> admission and negotiation, `LocalShadowMatrixDataTests` the packing.

## 5. Where the knobs live

| Knob | Home | Precedent |
| :--- | :--- | :--- |
| Tone-mapper, exposure override, grading LUT, bloom, vignette/grain/CA, GTAO/DOF toggles | `Volume` component, first enabled wins; defaults reproduce today's Reinhard finish | `Shadows.Resolve`, `SceneFog` |
| Light shape (range, cones, colour, mask) | `Light`, unchanged surface | `Light.cs` |
| LOD levels + thresholds | `LODGroup` component beside the renderer it swaps | `MeshRenderer` + `docs/culling.md` bounds |
| Instancing opt-out per material where it hurts (per-instance state a shader can't read) | `Material.EnableInstancing`, default on for static opaque | Unity's material toggle; grouping key still decides |
| Render target size/format | `RenderTexture` asset | `TerrainData` as `ScriptableObject` |
| Graph pass order / which passes exist | Engine pipeline definition; **not** authored per scene in v1 | Both `RenderFrame`s today |

Everything above is a public writable property on a component or asset, which is the engine's existing
serialisation rule: it writes only what differs from a fresh instance, so a scene with no `Volume` writes nothing
and renders exactly as it does today. The one deliberate exception to record: `Engine.Exposure` remains the
fallback default when no `Volume` overrides it, so the editor's current 0.5 and runtime's 1.0 starting points
(`Editor.cs:37`, `Engine.cs:16`) keep meaning what they mean.

## 6. What this does that Unity's does not

- **One list, both backends.** Unity's SRP story is two packages (URP, HDRP) plus the Built-in pipeline, with
  parity bugs as a genre. Here the render list and graph are backend-neutral pure structures — the
  `ViewCuller`/`ShadowFrame` pattern — and only the executors differ, so a grouping or cull decision is made
  once and both pictures inherit it.
- **The list explains itself.** Grouping/instancing/LOD decisions carry their reason (key, screen height, tile
  lights) the way `CullReason` names a rejection. Unity's Frame Debugger shows the submit; it cannot say why
  two draws didn't merge.
- **Forward without the slot ceiling, deferred without the G-buffer.** Tiled Forward+ keeps the existing HDR
  MSAA path and the `surface()` shader model — both of which a deferred rewrite would break — while removing
  the four-light truncation that is the actual visible defect. For the stylised materials this engine targets,
  that trade is the right one; §9 records where it stops being right.
- **Custom shaders survive.** `surface()` injection becomes a program variant in the graph instead of being
  collateral of a renderer rewrite, and its OpenGL-only limit becomes a stated executor verdict on both
  backends rather than a silent divergence.

## 7. Increments

Each lands backend-neutral pure types + tests first, then both executors, then context validation in the
`docs/shadows.md` §7.1/§8 manner (glslang link in CI, Mesa draw). No increment changes a scene file's meaning;
defaults reproduce today's picture except where the increment's own acceptance scene opts in.

1. **Render list for opaque static draws.** Builder, grouping, sorting, instancing (particles' scratch-buffer
   shape); both backends consume it; transparent/skinned/shadow passes unchanged. *Gate:* the acceptance
   scene (§8) draws its crate field in O(material groups) draws; existing rendering tests unchanged.
2. **Material-constant batching + `LODGroup`.** Per-material blocks uploaded once per frame; LOD selection in
   the list builder. *Gate:* binds/uploads per frame stop scaling with object count (counted in tests);
   a three-level test mesh steps levels at its thresholds.
3. **Forward+ tiled lights** (CPU assignment) + depth-range prepass node. *Gate:* the dusk-POI scene's
   two-hundredth lamp lights its corner; tile-assignment tests pin range/mask overlap; the 4+4 truncation
   constants are deleted, not raised.
4. **Render graph.** The pass sequences of §1 become nodes; transient targets pool by lifetime; shadow passes
   consume the list's caster subset. *Gate:* both backends execute the same graph description (asserted in
   tests); the MSAA/depth ownership note at `OpenTKRenderer.cs:118` is retired by construction.
5. **Volumes v1.** `Volume` component, uber pass with tone-mapper choice, LUT grading, vignette/grain/CA,
   bloom knobs; then GTAO and DOF as prepass-reading nodes. *Gate:* default Volume reproduces the current
   Reinhard+bloom frame pixel-for-pixel on the colour-consistency scene; an ACES+LUT Volume matches the
   reference grade within the test's tolerance.
6. **`RenderTexture`, `Camera.TargetTexture`, script instancing.** Extra cameras render before the main one;
   `Graphics.DrawMeshInstanced` fills the §4.2 buffer by hand. *Gate:* Lootopia's grass re-expressed as
   instanced tufts (its own comment's design) with the merged-patch path deleted. **Landed** (§4.6's note);
   the profiler half of the broader acceptance — walking the island with no hitch frame over budget — remains
   owed with increment 7's gate below.
7. **Occlusion cells + streaming/HLOD.** CPU cell occlusion in the list builder; additive-scene cells with
   impostor swap at distance. *Gate:* the far side of the acceptance POI submits nothing from behind the
   near buildings; walking the island streams cells without a hitch frame over budget in the profiler overlay.

Shadow-atlas **landed** (§4.8's note: 16 casting locals / 64 faces in one 2048² atlas, texel-budgeted).
GPU-compute light culling remains a follow-on behind the §4.3/§4.8 interfaces, gated on a scene that actually
wants it.

## 8. The acceptance scene (proposed)

A test/template scene — call it the POI test — authored to hurt exactly where §3 does, so "works" means numbers,
not adjectives: a walled courtyard of ~40 buildings; ~5,000 repeated props (crates, barrels, lamps) sharing a
handful of meshes/materials; ~2,000 foliage instances; 200 point/spot lights, most shadowless, a few casting;
one directional sun. Recorded gates per increment: draw-call and bind counts (via a counter the executors
expose to tests), lights visibly lit (screenshot diff on Mesa, shadows.md §8 style), frame time on the
development machine class. The scene doubles as the honest answer to "is it Fortnite-like yet": increments
1–3 make it *run* like one, 5 makes it *look* like one, 7 makes it *scale* like one. Multiplayer robustness is
not this scene's claim (§1, status note).

## 9. Honest gaps — what this is not

- **Not deferred, and Forward+ has a known wall.** Hundreds of overlapping lights in one tile (a nightclub, an
  explosion flash) re-create the overdraw Forward+ was meant to remove; deferred or clustered-3D assignment is
  the published answer and is behind the same interface, not built until a scene measures the need.
- **Not dynamic GI.** Light probes for moving characters and any Lumen/Enlighten analogue are untouched: interiors
  still lean on the CPU lightmap bake (`docs/lightmapping.md` — single diffuse bounce, no probes, no emissive GI)
  and IBL. A `LightProbeGroup` was its own layer, in the avatar.md spirit of "the honest next document"; it has since landed — see [Light Probes](light-probes.md), whose §7 contracts the renderer side of it.
- **No texture streaming.** Bundles materialise whole entries (`docs/addressables.md` §8); mip-tail residency for
  an 8 km island is real future work and §4.7's cells stream *geometry scenes*, not texture tails.
- **Transparent objects stay centre-sorted.** Intersecting transparency is unsolved in both backends today
  (`docs/materials.md`) and a graph node doesn't change the maths; order-independent transparency is its own
  increment if a template needs it.
- **Skinned instancing is excluded** (§4.2). A crowd of hundreds of animated characters — the case that wants
  per-instance bone palettes — keeps today's per-renderer palette path, which is also why "100 animated players"
  is a netcode-and-animation cost this pipeline does not magically remove.
- **Multi-camera stacking, TAA, motion blur, volumetric fog/clouds, decals** are named graph nodes or components
  (`DecalProjector`, volumetrics) with no design contracted here; `SceneFog` remains the atmosphere model.
- **The GPU draw still isn't proven by unit tests.** Pure layers pin grouping, assignment and blending exactly;
  whether the driver accepts the instanced buffer is a Mesa/context question, recorded per increment as
  `docs/shadows.md` §7.1 does. Veldrid context validation — already owed — grows with every pass this adds.
- **macOS/OpenGL is the compute floor.** CPU tile assignment (§4.3) is chosen partly for this; if a future
  backend drops OpenGL, the graph executor is the only place that changes, which is the point of §4.1.

## 10. What the tests will pin

Every proposed pure piece, in the table style of `docs/culling.md` §7:

| Test | Pins |
| :--- | :--- |
| ✔ Same (mesh, material, variant, flags) groups; any key difference splits | §4.2 grouping key |
| ✔ Opaque groups sort front-to-back for early-z within a group; transparent keeps back-to-front | §4.2 ordering, `docs/materials.md` rule kept |
| ✔ Instance runs never exceed buffer capacity; growth doubles like particles' | §4.2 buffer |
| ✔ A mesh below its LOD screen-height picks the coarser level; boundary inclusive | §4.7 LOD |
| ✔ A streaming cell loads inside its load radius, holds through the hysteresis band, unloads beyond its unload radius within budget, and shows its impostor exactly while the detailed scene is absent and in range | §4.7 streaming |
| ✔ A light is assigned to every tile its range sphere touches, and no tile its `CullingMask` excludes | §4.3 overlap + mask |
| ✔ Tile depth ranges come from the prepass bounds, conservative at the tile edge | §4.4 |
| ✔ Two volumes at weights w/1−w blend overrides; a missing property takes the lower volume's, then the default | §4.5 blending |
| ✔ No Volume ⇒ exposure/tonemap/bloom identical to today's constants | §5 compatibility |
| ✔ A transient target is freed only after its last reader pass | §4.1 lifetimes |
| ✔ A pass nothing reads is skipped whole | §4.1 graph culling |
| ✔ Shadow casters are exactly the list's caster subset after culling/LOD | §4.8 |

Not pinned, and honestly so: the draws themselves (§9) — same boundary `docs/shadows.md` and `docs/culling.md`
draw around their shaders.

## 11. Where the code will live

| Piece | Proposed home |
| :--- | :--- |
| Render list (group, sort, instance, LOD) | `src/Overcore/Rendering/Pipeline/RenderList.cs` |
| Render graph + executors | `src/Overcore/Rendering/Pipeline/RenderGraph.cs`; executors beside each backend |
| Forward+ tile assignment | `src/Overcore/Rendering/Pipeline/ForwardPlus.cs` |
| `Volume` + effect blocks + blending | `src/Overcore/Rendering/Volume.cs` (component), uber shader beside `scene.frag` |
| `RenderTexture` asset + `Camera.TargetTexture` | `src/Overcore/Rendering/RenderTexture.cs`, `Camera.cs` |
| `LODGroup` | `src/Overcore/Components/LODGroup.cs`, registered in `ComponentCatalog` |
| Occlusion cells | `src/Overcore/Rendering/Culling/` beside `ViewCuller` |
| Streaming cells + impostor swap | `src/Overcore/Components/StreamingCell.cs` + `StreamingManager.cs`; step in `src/Overcore/Scenes/SceneStreamingStep.cs` |
| Existing seams changed | `IRenderer.RenderFrame` (graph execution in), `OpenGLPostProcessor`/`FinalPassRenderer` (uber node), `SceneRendererRenderPass`/`OpenGLSceneRendererRenderPass` (list consumers), `ShadowFrame` (caster subset) |
| The tests | `tests/Overcore.Tests/Rendering/` — `RenderListTests`, `ForwardPlusTests`, `VolumeTests`, `RenderGraphTests` |

Until increment 1 lands, the code that exists is the table in §2, and the seams in the last rows above are the
places it will change.
rRenderPass` (list consumers), `ShadowFrame` (caster subset) |
| The tests | `tests/Overcore.Tests/Rendering/` — `RenderListTests`, `ForwardPlusTests`, `VolumeTests`, `RenderGraphTests` |

Until increment 1 lands, the code that exists is the table in §2, and the seams in the last rows above are the
places it will change.
