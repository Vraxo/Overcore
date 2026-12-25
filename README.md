# 🔥 Overcore Engine

Overcore is a 3D game engine, visual scene editor, and standalone runtime written in C# on .NET 11. It pairs a GameObject-Component architecture with OpenGL 4 rendering, BepuPhysics v2 simulation, OpenAL 3D audio, YAML scene serialization, and Roslyn C# scripting.

## 🧱 Architecture

The solution (`Overcore.slnx`) contains these production projects under `src`:

| Project | Output | Purpose |
| :--- | :--- | :--- |
| [`Overcore`](src/Overcore/) | Library | Core engine: GameObject/Component model, rendering backends, physics, audio, asset loaders, `Assets.pak` virtual file system, and YAML serialization. |
| [`OvercoreEditor`](src/OvercoreEditor/) | Executable | Dockable ImGui/ImGuizmo editor with viewport, hierarchy, inspector, content browser, console, play/pause/stop state, undo/redo, and game builder. |
| [`OvercoreServer`](src/OvercoreServer/) | Executable | Dedicated server: simulates a scene at a fixed tick from the commands of UDP clients, with no window. See [Netcode](docs/netcode.md). |
| [`OvercoreRuntime`](src/OvercoreRuntime/) | Executable | Standalone host that reads `project.yaml`, loads `GameScripts.dll`, and runs scenes from `Assets/` or `Assets.pak`. |
| [`OvercoreEditorPhotino`](src/OvercoreEditorPhotino/) | Executable | Experimental PhotinoX Blazor editor: a native webview window (WebView2 / WKWebView / WebKitGTK) hosting a Blazor UI, with the engine rendering off-screen (`Overcore.Rendering.Headless`), streaming the game view into a WebGL canvas, a project launcher that opens real `project.yaml` projects, and an editor window laid out like the ImGui editor (menu bar, transport toolbar, hierarchy / viewport / inspector docks) in the exact UE5 palette, Roboto typography and engine metrics. |
| [`OvercoreEditorSession`](src/OvercoreEditorSession/) | Library | The editor session the PhotinoX window drives: render host, frame pipe, wire protocol, input bridge, scene commands and script compilation. No webview, no window — the desktop shell and [`tools/OvercoreFrameViewer`](tools/OvercoreFrameViewer/) both own one. |

## 🔧 Capabilities

- **Culling & visibility**: Unity's `Camera.cullingMask`, `Camera.layerCullDistances` and `Camera.layerCullSpherical` plus `Light.cullingMask`, reimplemented as a backend-neutral layer (`Overcore.Rendering.Culling`): six outward-facing frustum planes extracted from the exact view-projection the frame is drawn through, plane/box and plane/sphere tests, per-layer distance budgets with far-clip fallback, and per-submesh culling so a merged mesh submits only the ranges that reach the view. One `ViewCuller` per frame is applied by the colour pass, the particle pass and the depth pass in both backends, so what a camera hides it also stops shadowing. See [Culling](docs/culling.md).
- **Rendering**: OpenGL 4 pipeline (`OpenTK`) with directional, point, and spot lights, cubemap skyboxes, MSAA, bloom, exposure post-processing, cascaded directional shadows, and a metallic-roughness PBR material path (GGX/Smith/Schlick, base-color/metal-roughness/normal/AO/emissive maps, UV scale/offset/rotation, approximate skybox-driven image-based lighting, opaque/cutout/transparent and double-sided surface modes, editable material slots, per-map texture transforms, embedded PNG/JPEG glTF images, and multi-material glTF primitives) shared by static and skinned meshes. Directional cascades and local point/spot shadows now render in both backends; local shadowing currently budgets four casting lights at up to 1024 texels per side. Veldrid still needs graphics-context validation and full parity checks. Split-sum IBL bakes diffuse irradiance and GGX-prefiltered specular maps plus a generated BRDF LUT; local `ReflectionProbe` volumes blend up to two priority-selected diffuse irradiance and box-projected specular environments. Embedded GLB textures stay inline by default, with opt-in extraction through `ModelImporter.ExtractEmbeddedImages`. A partial `Veldrid` backend exists in `Overcore`, though both the editor and runtime currently target `OpenTK`. See [Materials & PBR](docs/materials.md) and [Custom Shaders](docs/shaders.md).
- **Lightmapping (first usable pass)**: Edit-mode **File > Bake Lightmaps** for opt-in static MeshRenderers, writing content-addressed PNG assets from authored UV1 charts. Deterministic CPU directional/point/spot Lambert lighting, triangle-BVH visibility, ambient occlusion and a configurable single diffuse-indirect bounce, dilation and overlap reporting; both scene shader paths sample baked diffuse light while unmarked renderers stay realtime. `SceneLightmapBaker.BakeInMemory` runs the same bake for a world built in code — the map is attached to the renderer as PNG bytes rather than named as an asset — which is what lets a runtime-built scene light its statics without a project root. Charts are generated automatically when UV1 is missing: a 55° hard-angle split, an exact unroll for charts whose normals lie in one plane (a lathe's ground), overlap-free chart growth for the rest, and shelf packing with a gutter; a one-triangle-per-chart grid remains only for meshes that cannot be packed. Cutting closed charts into disks (the prerequisite for conformal flattening), mip-aware chart padding, texture-sampled albedo and Veldrid context validation remain future work. See [Lightmapping](docs/lightmapping.md).
- **Procedural textures**: tileable PBR surfaces generated at runtime rather than shipped — value noise on a wrapping lattice, summed over octaves into a height field, into an sRGB albedo, a normal derived from central differences and a packed ORM map (occlusion R, roughness G, metallic B — the glTF packing the built-in stages read). `Material.TextureData` takes the PNG bytes, so a generated surface enters through the same door as a file and costs nothing until it is sampled; `PngWriter` encodes them (the lightmap baker's encoder, now shared) and a determinism test pins the seed. The Lootopia template generates grass, rock, snow, bark and foliage at start — the gap a flat-coloured island had against a textured comparison target. See [Procedural Textures](docs/procedural-textures.md).
- **Adaptive quality**: hold a frame-rate target by moving the scene's render scale — `RenderQuality.Scale` in `[0.5, 1]`, read once per frame by both drivers, with the graph, the prepass and the scene pass at the scaled size and the composite stretching back to full resolution, so the UI stays crisp while the world gives up sharpness. `AdaptiveQualityPolicy.Next(scale, averageFrameMs)` is a pure function — drop 0.1 when a frame overruns, raise 0.05 when it has room, hold in the 85–100 % band so an edge-of-budget build does not oscillate, quantize to 0.05 so targets rebuild rarely. `AdaptiveQuality` is a component (**Add Component → Adaptive Quality**) that samples unscaled frame time and decides once a second; the template's F2 benchmark freezes it so a reported number is the frame's. See [Adaptive Quality](docs/adaptive-quality.md).
- **Render diagnostics**: the debug channels and the number a frame cost — `RenderDiagnostics.View` (`DebugView`: albedo, world normals, roughness, metallic, occlusion, shadow, emission, the probe field, wireframe) drawn by both lit OpenGL stages plus a rasteriser state for wireframe, and by the Veldrid scene stage through one uniform in its lighting block, and `RenderDiagnostics.LastFrame` (draw calls, triangles, instances) counted at the seven draw sites of the colour pass. Off costs one uniform compare per fragment; the channels replace the colour rather than tinting it and skip fog, because a fogged albedo view is a lie about the albedo. The Lootopia template binds **F2** (benchmark: 0.5 s warm-up discarded, then 5 s of unscaled frames reporting avg/min/p99/worst) and **F3** (cycle the view) with a live readout — the native equivalent of the three.js build's `/?benchmark` and `&view=`. Frame time is joined by the GPU's own, measured **per pass** — `GL_TIME_ELAPSED` queries bracketed around each graph pass and the interface, read non-blocking through a three-query ring per pass and averaged over a 32-sample window per pass, with the frame total as their sum (OpenGL will not nest one elapsed query in another), so "slow on the GPU" and "late from the CPU" stop looking alike and the F2 benchmark names the expensive pass: `gpu 8.40 ms (scene 5.10 · shadow 1.40 …)`; a context that cannot measure says `gpu —` rather than zero. Veldrid reports the same counters and draws the same wireframe channel — there through a wireframe twin of each colour-pass pipeline, since a Veldrid pipeline bakes its fill mode — and its GPU timers are what remain: see [Render Diagnostics](docs/render-diagnostics.md).
- **Light probes**: Unity's `LightProbeGroup` and `SphericalHarmonicsL2`, rebuilt on the lightmapper's own kernel and consumed by both lit OpenGL stages. `LightProbeGroup` authors local-space probes (or `GenerateGrid`), **File > Bake Light Probes** writes one `Assets/LightProbes/<id>.lightprobes` YAML asset per group, and the bake integrates each probe's incoming radiance over a deterministic Fibonacci spiral against the same triangle BVH the static bake traces — sky where nothing blocks it, surface albedo × received light where something does — so a probe and the wall beside it agree by construction rather than by two bakers being tuned to match. Fields are order-2 SH in Unity's coefficient order and normalisation (a constant field evaluates to that constant for every normal, so probe lighting replaces the flat ambient term instead of adding to it); `ProbeTetrahedralizer` Delaunay-tetrahedralises the cloud (Bowyer–Watson, degenerate-safe, linear-exact) and `LightProbeVolume` interpolates four probes with clamped-barycentric fallbacks outside the hull. Probes bake **indirect** light only — direct light stays with the realtime lights, so nothing double-counts. `SceneProbeSampler` snapshots coverage once per frame and answers per object, and `ProbeIrradiance` in `scene.frag`/`skin.frag` evaluates the field in place of the flat ambient term — the shader mirror of `SphericalHarmonicsL2.Evaluate`, so a skinned character darkens under a tree and picks up the meadow's bounce. With no coverage the flag stays zero and the frame is the one drawn before this layer existed. The Lootopia template bakes a grid over its island at start, since its world only exists once built. Veldrid parity and a GPU bake are the remaining gaps — see [Light Probes](docs/light-probes.md).
- **Physics**: 60 Hz fixed-timestep rigid-body dynamics via `BepuPhysics` v2. `BoxCollider`, `SphereCollider` and `CapsuleCollider` are components of their own (a collider with no `RigidBody` is a fixed shape); `OnCollision*`/`OnTrigger*` callbacks, a kinematic capsule `CharacterController` with `Move`/`SimpleMove`, slope-aware sliding, grounded step attempts, controller-to-controller blocking, `Physics.Raycast`/`SphereCast`/`CapsuleCast`/`Overlap*` queries, layer collision matrix, friction and bounciness. Unity's `Joint` family — `FixedJoint`, `HingeJoint` (motor/limits/spring), `SpringJoint`, `CharacterJoint` and `ConfigurableJoint` (per-axis motion/limits/drives) — is reimplemented on Bepu's constraint solver with anchors, world/static proxies, `EnableCollision` filtering, per-DOF `BreakForce`/`BreakTorque` and `OnJointBreak`, plus a hierarchy- or Avatar-driven `RagdollBuilder` and a "Create Ragdoll from Avatar" editor command. See [Physics & Runtime Lifecycle](docs/physics.md) and [Joints](docs/joints.md).
- **Audio**: Pure-C# deterministic stereo float32 DSP audio engine with a thin OpenAL streaming ring-buffer sink (and headless offline rendering), `AudioSource` (2D/3D `SpatialBlend`, `PanStereo`, stereo `Spread`, Logarithmic/Linear/Custom rolloff curves, Doppler, reverse playback, `PlayOneShot` polyphony, `PlayClipAtPoint`, sample-accurate `PlayScheduled`/`SetScheduledEndTime`, and built-in raycast physics occlusion with low-pass muffling), `AudioListener` (global volume/pause, insert DSP chain, `GetOutputData`), `AudioReverbZone` (20 presets + weighted blending), hierarchical `AudioMixer` (`.mixer` and `.asset` YAML, pre/post-fader sends, sidechain ducking, mute/solo-in-place, exposed parameters, weighted snapshot transitions, live peak/RMS metering, and extensible `IAudioDspEffect` chain with biquad filters, parametric EQ, compressor, limiter, distortion, delay, chorus, and reverb), `AudioRandomContainer` (`ShuffleNoRepeat`/`WeightedRandom`/`Sequential`, jitter, cooldown, voice caps, auto-trigger), voice virtualization/stealing, and zero-dependency WAV/RF64 (8/16/24/32 PCM, 32/64 float, A-law/µ-law, IMA ADPCM, `WAVE_FORMAT_EXTENSIBLE`, seekable streaming) and AIFF/AIFC decoders with an extensible `IAudioFormatDecoder` registry. See [Audio Engine & `AudioMixer` Stack](docs/audio.md).
- **UI**: Screen-space `Canvas` and anchored `RectTransform` layout with horizontal/vertical layout groups, rectangular or rounded descendant clipping with feathered edges via `RectMask2D`, tinted texture/UV-region or solid-color `Image` graphics with fractional nine-slicing, atlas-backed `Text`, and mouse `Button` hover/press/click, `Toggle`, draggable `Slider`, and keyboard-editable `InputField` controls with Tab focus navigation in the standalone OpenTK runtime and native editor viewport. Arabic/Persian and extended-Arabic shaping with a bundled Noto Sans Arabic glyph fallback and basic right-to-left layout are supported; full Unicode shaping/bidi and verified Veldrid parity are not complete yet. Rounded-rectangle masks, feathered edges, texture-alpha masks, and visual atlas slicing/import are implemented. See [Screen-space UI](docs/ui.md).
- **Multiplayer**: a dedicated server over UDP that owns movement and combat, with client prediction, reconciliation, interpolation and lag-compensated shooting, built around the Lootopia template. Up to 100 players, each sent only those near them. See [Netcode](docs/netcode.md).
- **Action input**: `InputAction`, `InputActionMap`, versioned `.inputactions` assets and per-player `PlayerInput`, alongside the existing raw `Input` API. Keyboard/mouse and standard gamepads share bindings/composites, ordered processors, press/hold/tap/multi-tap interactions, buffered dynamic/fixed edges, device pairing/control schemes, JSON rebinding overrides, input traces and action-driven UI. Native/headless/browser adapters and initial YAML authoring/debugger tools are wired; full .NET 11/editor/native-hardware validation remains a release gate. See [Action-based Input](docs/input.md).
- **Scripting**: Dynamic C# script compilation via Roslyn (`Microsoft.CodeAnalysis.CSharp`), inspector attributes (`[Range]`, `[ColorUsage]`, `[DragDropTarget]`, `[HideInInspector]`), `ScriptableObject` data assets as `.asset` YAML files with `[CreateAssetMenu]` creation, shared-instance loading, `Resources.Load`/`LoadAll` and cyclic asset-reference fixup, and serialized scene/asset references (`GameObject`, `Transform`, `Component`/`Script` subclasses, `PrefabAsset`, and data assets) with forward/cyclic YAML fixup and `Instantiate` hierarchy remapping. See [Serialized Object & Asset References](docs/object-references.md) and [ScriptableObjects & Data Assets](docs/scriptable-objects.md).
- **Particles**: Shuriken-style modular `ParticleSystem` emitter and deterministic CPU simulator (`Main`, `Emission` + bursts, `Shape`, `VelocityOverLifetime`, `ForceOverLifetime`/gravity, `SizeOverLifetime`, `ColorOverLifetime`, `RotationOverLifetime`) with instanced billboard & velocity-stretched rendering (`Alpha` and `Additive` blending) in the OpenGL HDR MSAA pipeline. See [Particle System](docs/particles.md).
- **Navigation**: Runtime/editor `NavMesh` baking from `MeshRenderer`s and `Collider`s (`NavMeshSurface`, `NavMeshBuilder`), spatial & pathfinding queries (`CalculatePath` with A* + Simple Stupid Funnel string-pulling, `SamplePosition`, `Raycast`, `FindClosestEdge`), dynamic `NavMeshObstacle` carving, and `NavMeshAgent` steering & crowd avoidance. See [Navigation (`NavMesh` & `NavMeshAgent`)](docs/navigation.md).
- **AI**: Unreal-style `AIController` + `BehaviorTree` + typed `Blackboard` + `AIPerception` (sight: range/cone/LOS/memory; hearing: loudness-scaled `ReportSound` stimuli) on top of the `NavMeshAgent`, with diffable `.behavior` YAML assets (per-actor cloned instances, decorator abort modes, services) and code-built custom tasks/services. `AIAimTarget` parks a rig aim marker from the blackboard's aim angles. Includes the Lootopia offline bot (`LootopiaBotController`): perception-driven aim, sine-strafe approach band, seeded accuracy/cooldown rolls and cover-gated fire through the match rules. `.behavior` assets edit in both editors (structured tree dialog in the web editor, validated YAML in the native editor; no freeform canvas yet). See [AI: BehaviorTree, Blackboard & Perception](docs/ai.md).
- **Assets & Serialization**: Human-readable `.yaml` scenes and `.prefab` hierarchies, `.gltf`/`.glb` models imported as hierarchies with 32-bit indices (`SharpGLTF`), `.png`/`.jpg`/`.bmp`/`.tga` textures (`StbImageSharp`), and optional `CHPK` asset bundling (`Assets.pak`).
- **Addressables & Content Delivery**: Unity-shaped `AssetService` with awaitable, ref-counted `AssetHandle<T>` handles and live leak diagnostics; address/path/guid resolution over loose files or split `CHPK` v2 bundles; a pure static `AssetDependencyGraph` over `.meta` guids, YAML references and glTF URIs; deterministic, content-addressed `AddressablesBuilder` with incremental split bundles, dependency metadata, Deflate compression and a diffable `content_catalog.yaml`; and `SceneManager.LoadSceneAsync` with additive scenes that tick and render alongside the active scene. See [Addressables](docs/addressables.md).
- **Animation**: `.gltf`/`.glb` hierarchy and skin import, keyframed clips, an `Animator` state machine with parameters/transitions/blending/events/masks, and OpenGL GPU skinning through `SkinnedMesh`. The humanoid layer (`Avatar`, muscle space, retargeting) is contracted in [Avatar & Humanoid Retargeting](docs/avatar.md) — the description, trait tables, muscle space, retargeting, avatar masks, `.avatar`/`.anim`/`.controller` asset files with a `<Model>.skeletons.yaml` import export and scene-side guid links (a scene quotes clips, controllers and avatars by `.meta` guid and a skeleton's bones by object id), auto-mapping (wired into the glTF importer, corrected in the inspector's mapping editor), root motion (`OnAnimatorMove`/`OnAnimatorIK` included), the IK pass (two-bone solvers, foot planting, twist distribution, motion warping) and morph targets/blend shapes are in. GPU skinning runs on both backends — Veldrid scene/shadow/outline skinned stages share one `SkinMatrix` over the palette texture, pinned to `skin.vert`'s math by tests — and blend shapes are the one CPU deformation feeding it: both backends upload the morphed bind pose, and a morph-only mesh draws and casts shadows through the static passes. See [Animation & Skinning](docs/animation.md).

## 🚀 Quick Start

### 📋 Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download) (`net11.0`)
- GPU with OpenGL 4.x support
- OpenAL runtime installed on the system (required for audio playback; the engine runs with audio disabled if unavailable)

### 🔨 Build and Run

```bash
dotnet build Overcore.slnx
dotnet run --project src/OvercoreEditor
```

Build outputs and intermediate files are centralized in the repository's `artifacts/` directory, grouped by project and configuration.

Run all unit tests with `dotnet test Overcore.slnx`. Engine tests are in `tests/Overcore.Tests`, and editor tests are in `tests/OvercoreEditor.Tests`. Both use xUnit and AwesomeAssertions.

On launch, the editor reopens the last project if available, or opens the project launcher. The launcher can create a blank project, create a copy of the built-in 3D/UI samples, open a folder containing `project.yaml`, and search or remove recent projects. Project creation never overwrites an existing folder; sample copies are independent and editable. From an open editor, use **File > New Project in New Window...** to create another project, or **File > Open Project in New Window...** to open one; your current project and unsaved work remain in the original window.

Open the launcher explicitly or pass a directory path to open a specific project directly:

```bash
dotnet run --project src/OvercoreEditor -- --launcher
dotnet run --project src/OvercoreEditor -- /path/to/MyGame
```

## 💻 Scripting

Place C# scripts in your project's `Scripts/` folder (or create them from **Add Component > New Script** in the Inspector). Scripts inherit from `Script` and are compiled in memory with Roslyn when the project loads.

```csharp
using System.Numerics;
using Overcore;
using Overcore.Attributes;
using Overcore.Components;

public class Spinner : Script
{
    [Range(0f, 360f, 1f)]
    public float DegreesPerSecond { get; set; } = 90f;

    public override void Update(float deltaTime)
    {
        if (GameObject is null)
        {
            return;
        }

        float radians = DegreesPerSecond * (MathF.PI / 180f) * deltaTime;
        GameObject.Transform.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, radians);

        if (Input.WasKeyPressed(Key.Space))
        {
            Log("Space pressed");
        }
    }
}
```

Public read/write properties on C# components and scripts are automatically exposed in the Inspector and serialized to scene `.yaml` files when modified from their defaults.

### Lifecycle and coroutines

Scripts get the full Unity-shaped lifecycle — `Awake`, `OnEnable`, `Start`, `FixedUpdate`, `Update(deltaTime)`, `LateUpdate`, `OnDisable`, `OnDestroy` — plus the collision and trigger callbacks, `GameObject.Instantiate`/`Destroy`, `Time.deltaTime`/`timeScale`/`frameCount`, and coroutines with `WaitForSeconds`, `WaitForFixedUpdate`, `WaitUntil` and `Invoke`:

```csharp
public class Alarm : Script
{
    public override void Start()
    {
        StartCoroutine(Blink());
        Invoke(nameof(Shout), 2f);
    }

    private IEnumerator Blink()
    {
        yield return new WaitForSeconds(0.5f);
        yield return new WaitUntil(() => Input.WasKeyPressed(Key.Space));
    }

    public override void OnCollisionEnter(Collision collision) => Log($"hit {collision.GameObject?.Name}");

    public void Shout() => Log("two seconds have gone by");
}
```

### Lua scripts

Overcore also supports Lua through the MoonSharp interpreter. Put a `.lua` file in your project's `Scripts/` folder, add **Language Script** from the Inspector's **Add Component** menu, and set `Language` to `lua` and `Source Path` to a project-relative path such as `Scripts/move.lua`. Save the scene and enter Play mode:

```lua
function start()
    log("Hello from Lua")
end

function update(dt)
    translate(dt, 0, 0)
end
```

Each component has its own Lua state. Optional `start()` and `update(dt)` functions run on scene start and each update. The initial engine API is `log(message)`, `get_position()` (returns x, y, z), `set_position(x, y, z)`, and `translate(x, y, z)`. Lua source is loaded when play starts, so changes are picked up on the next play session. Lua files are included in loose and packed builds; a project does not need C# scripts to build or play.

The scene format currently supports one language-script component per object; Lua-defined inspector properties, state-preserving hot reload, and a full engine API are not yet supported. The interpreter omits filesystem and module-loading libraries, but has no execution time or memory limits and must not be treated as a security boundary for untrusted code.

For additional languages, implement `IScriptLanguage` and `IScriptInstance`, and register the adapter with `ScriptLanguages.Register` in both the editor and runtime before scripts start. Adapters and their dependencies must also be included in exported builds. The existing Roslyn C# workflow remains separate.

## 🎮 Editor Controls

The editor opens with the hierarchy on the left, inspector on the right, viewport in the center, and content browser and console docked below it. Your layout is saved between sessions; use **Window > Reset Layout** to restore the default.

| Input | Action |
| :--- | :--- |
| `Right Mouse + Drag` | Look around in the viewport |
| `W` / `A` / `S` / `D` | Move camera horizontally while hovering viewport (`Shift` for 3x speed) |
| `Q` / `E` | Move camera down / up while hovering viewport |
| `Mouse Wheel` | Zoom camera forward / backward |
| `W` / `E` / `R` | Translate / Rotate / Scale gizmo (Edit mode) |
| `Ctrl + S` | Save active scene |
| `Ctrl + Z` / `Ctrl + Y` | Undo / Redo |

## 📦 Building a Game

Use **File > Build Game...** in the editor to export a standalone build:

1. Publishes `OvercoreRuntime` in `Release` mode named after the project (`project.yaml`).
2. Compiles `Scripts/*.cs` into `GameScripts.dll`.
3. Copies loose project assets into `Assets/`, or packs them into `Assets.pak` when **File > Pack Assets on Build** is enabled.

Current limitations:

- Packed builds (`Assets.pak`) support binary `.glb` models; multi-file `.gltf` assets require loose-file builds.
- The in-editor build pipeline assumes Windows (`explorer.exe` post-build open and `.exe` naming).

## 📚 Documentation

- [Physics & Runtime Lifecycle](docs/physics.md): Colliders and rigid bodies, contact and trigger callbacks, physics queries and layers, the script lifecycle, `Time`, coroutines and `Invoke`, `Instantiate`/`Destroy`, and changing scenes with `SceneManager`.
- [Netcode](docs/netcode.md): The plan for server-authoritative multiplayer and what is built so far: the dedicated server, fixed-tick player commands, the UDP protocol, shared Lootopia movement and command-log replay.
- [Joints](docs/joints.md): Unity's `Joint` family on Bepu's constraint solver — the `Joint` base (anchors, connected body, world/static proxies, collision filtering, break forces), `FixedJoint`/`HingeJoint`/`SpringJoint`/`CharacterJoint`/`ConfigurableJoint`, the Unity → Bepu mapping, the hierarchy- and Avatar-driven ragdoll builder, selection gizmos and a loadable door/chain/ragdoll/suspension demo in both editors, and the honest gaps (mass scales, the symmetric swing cone, the slerp drive's isotropic inertia).
- [Animation & Skinning](docs/animation.md): The animation layer, increment by increment: what the importer and skeleton data model do today, what sampling, the `Animator` and GPU skinning will do, and the gaps it deliberately leaves to the humanoid layer below.
- [Avatar & Humanoid Retargeting](docs/avatar.md): Unity's `Avatar` and Mecanim muscle space reimplemented — the `HumanDescription` contract, the `HumanTrait` bone/muscle tables, description validation, muscle space, clip retargeting through muscles, avatar masks, `.avatar` assets, name-based auto-mapping, root motion with its `OnAnimatorMove`/`OnAnimatorIK` hooks, and the IK pass — two-bone solvers, foot planting, twist distribution and motion warping — that Unity's retargeting ships without.
- [Animation Rigging](docs/rigging.md): The post-Animator bone layer — `RigBuilder`, `Rig` layers and the two-bone, multi-aim and chain-IK constraints on arbitrary bones, evaluation order and frame restore, weights, and the recipe that ports a hand-written aim layer (Lootopia's) onto components.
- [World Building](docs/world-building.md): Built-in primitive meshes (`Sphere`, `Cylinder`, `Capsule`, `Cone`, `Quad` alongside `Cube`/`Plane`, by factory or scene-YAML name) and scene fog (exponential-squared/exp/linear, Lootopia's match atmosphere by default) on both render backends, plus billboard sprites (`Sprite Renderer`, spherical/cylindrical, sprite-sidecar or plain texture) camera-facing line beams (`Line Beam`), and a marker-based `Minimap` HUD component. The Lootopia gameplay layer (`LootopiaMatch` inventory/storm/pickups, `LootopiaEffects` tracers, `LootopiaStormWall`, `LootopiaHud`) is in [Lootopia Gameplay](docs/lootopia-gameplay.md).
- [Culling](docs/culling.md): The camera's mask, per-layer distances and frustum as a backend-neutral layer — the three rules in the order they run, the near-plane convention .NET's matrices actually use, how the depth pass inherits the camera's policy, and where this beats Unity's per-renderer test.
- [Shadows](docs/shadows.md): The contract for cascaded directional shadow maps — where cascade splits, the light-space fit, texel snapping, the depth pass and the receiver's bias belong, the per-light and per-scene settings, and its remaining gaps (including runtime validation and shadow-map BVH culling).
- [Adaptive Quality](docs/adaptive-quality.md): a frame-rate target held by moving the scene's render scale — the policy (drop fast, raise slowly, hold in a hysteresis band, quantize to ten resolutions), why the scale applies to the scene and not the interface, the benchmark that freezes it, and the gaps (OpenGL only, no per-pass scaling, no temporal upscale, no percentile).
- [Procedural Textures](docs/procedural-textures.md): tileable PBR surfaces generated from a recipe and a seed — the wrapping noise lattice and why the highest octave must divide the tile, the contrast stretch, the derived normal, the ORM packing the shaders read, the PNG encoder (and the lightmap that now shares it), and the honest gaps (no macro variation, no parallax, no compressed formats).
- [Render Diagnostics](docs/render-diagnostics.md): the debug channels (`DebugView`: albedo, world normals, roughness, metallic, occlusion, shadow, emission, the probe field, wireframe) and their shader contract, the per-frame draw/triangle/instance counters, the F2 benchmark with its min/p99/worst frame times, and the honest gaps (Veldrid exposes no timestamps, capture diffing).
- [Light Probes](docs/light-probes.md): Unity's `LightProbeGroup` and `SphericalHarmonicsL2` — the order-2 field and its normalisation, the Delaunay tetrahedralisation and why linear exactness is the point, the indirect-only bake on the lightmapper's visibility kernel, the sampling rules at the hull's edges, the `.lightprobes` asset, the remaining renderer increment and its GLSL contract, the tests, and the honest gaps.
- [Rendering Pipeline](docs/render-pipeline.md): The design contract for the next rendering layer (not yet implemented) — a backend-neutral render list and render graph lowered to both backends, Forward+ tiled lights replacing the 1+4+4 light slots, GPU instancing/material batching, LOD/occlusion/streaming cells, and a `Volume` post-processing stack; the three ceilings it removes, its seven increments with acceptance gates, and what it deliberately is not.
- [Color Consistency & Rendering Pipeline](docs/color-consistency.md): Notes on linear vs. sRGB framebuffer behavior between the ImGui viewport and standalone runtime.
- [Troubleshooting Guide](docs/troubleshooting.md): Root-cause writeups for viewport culling and runtime input/update issues.
- [Webview Host (PhotinoX/Blazor)](docs/photinox-blazor-viewport.md): The off-screen render path (`src/Overcore/Rendering/Headless/`) and the frame, pixel, and input contracts a webview-hosted UI must implement to display the game view.
- [UE5 Theme](docs/ue5-theme.md): The Unreal Engine 5 editor palette, typography and metrics both front ends use, with the engine source each value comes from, the widget-style mapping and the bundled Roboto fonts.
- [Web Editor Host](docs/webeditor-host.md): The PhotinoX Blazor editor in `src/OvercoreEditorPhotino`, the session in `src/OvercoreEditorSession` it drives, the wire protocol, threading model and current limitations.
- [Screen-space UI](docs/ui.md): Canvas, anchored RectTransform, Image, Button, layout rules, and the current implementation boundary.
- [Materials & PBR](docs/materials.md): metallic-roughness inputs, shader lighting model, texture color spaces, importer/serialization behavior, and current gaps.
- [AI: BehaviorTree, Blackboard & Perception](docs/ai.md): Unreal's AI stack reimplemented — `AIController` ticking cloned `BehaviorTree` instances over typed blackboards, `.behavior` YAML assets, decorator abort modes and services, sight perception with cone/LOS/memory on `Physics.Raycast` plus a loudness-scaled hearing sense, an aim-target bridge (`AIAimTarget`) for the rigging layer, and the Lootopia bot (`LootopiaBotController`) built on it with its exact ranges, cadence and seeded rolls.
- [Addressables & Content Delivery](docs/addressables.md): The static dependency graph, `.addressables.yaml` authoring, content-addressed `CHPK` v2 bundles and `content_catalog.yaml`, ref-counted `AssetHandle<T>` loading, editor diagnostics, additive async scene loading, and honest gaps.
- [Project templates](docs/project-templates.md): The built-in blank, 3D starter, and UI showcase projects available from the launchers.
