# Lootopia template

A playable hero-shooter island whose player is the rigged Lootopia mannequin — the former
*Lootopia island* and *Lootopia rig prototype* templates, unified into one project: the
island world/match stack (docs/lootopia-gameplay.md) worn by the BlendTree2D-locomotion +
`RigBuilder` aim-rig character (docs/rigging.md §5) instead of the builder's capsule.

Open the project and press **Play**: WASD + mouse look move the character (the rig follows
the player controller's velocity sector), hold **Right Mouse** to aim (the spine/arm aim
rig bends onto the camera ray; hip play keeps a partial floor), **Shift** hustles, **Space**
jumps, **Ctrl** crouch-toggles, **C** slides. The island — terrain, ocean, pickups, storm
wall, fog, dummies, HUD — is built by `LootopiaIslandBuilder` at start; the `Body`/`Gun`
capsule it spawns for the player is hidden once `LootopiaRiggedAvatar` imports the bundled
UAL mannequin (`Assets/ual-mannequin.glb`, CC0 — see `Assets/UAL-NOTICE.md`) and builds the
locomotion blend tree + aim rig on the same Player object. Both pieces are engine components
now (`LootopiaRiggedAvatar`, arena/rigging docs), so they compose with the AI layer
(`AIController` + `LootopiaBotController` posts the sector/aim the rig reads).

The island's surfaces are generated at start rather than shipped: `ProceduralTextures` turns a recipe and a seed
into a tileable albedo, normal and ORM set for the ground, rock, snow, bark and foliage, and `Material.TextureData`
takes the PNG bytes the same way it would take a file from disk (`docs/procedural-textures.md`). Four generated
sets, no assets in the repository, the same island on every run — the gap the flat-coloured version had against a
textured comparison target.

The template also holds its frame rate: an **Adaptive Quality** component samples a second of unscaled frames and
moves the render scale between 50 % and 100 %, leaving the interface at full resolution while the world gives up
sharpness. The readout shows the current scale, and F2 freezes the loop for the duration of a benchmark
(`docs/adaptive-quality.md`).

Press **F3** to cycle the debug view (albedo, normals, roughness, metallic, occlusion, shadow, emission, the
probe field, wireframe) and **F2** to benchmark the frame: the readout in the top-left shows frame time, draw
calls and triangles, and the benchmark reports avg/min/p99/worst over five seconds after a warm-up it discards,
naming the camera it ran from (`docs/render-diagnostics.md`).

**F4** cycles five fixed cameras — **meadow**, **peaks**, **shore**, **storm** and **loot** — each with a fixed
pose, a 64° field of view and a different part of the island under load (grass, snow-lit peaks, ocean and sky,
the storm wall's transparency, a pickup's point light). While one is active the player controller is disabled and
the camera stops moving, so a benchmark number or a screenshot is comparable with another run, or with another
build. That is this template's stand-in for the browser build's `?benchmark=meadow`: same idea, and the five
views are this island's landmarks rather than a copy of names it does not have. **F4** past the last view hands
the camera back to the player. The rebuild composes the same frame without touching the shader — that is the
point of the views being the engine's.

**F12** starts recording a snapshot a second into `Snapshots/`, as PNG, of the composite rather than the window — the
picture without the editor around it, at interface resolution. Together with F4 that is the whole capture loop the
browser build has: stand somewhere fixed, capture, compare (`docs/render-diagnostics.md` §3c).

The island is **not** lightmapped, and that is a recorded decision rather than an omission: its receivers are
lathe primitives whose parametric UVs collapse at the caps and poles, and the per-triangle fallback is coarser than
the occlusion at island scale (a 48-segment ground triangle spans ~11.5 m). The runtime bake path it would need
exists — `SceneLightmapBaker.BakeInMemory` — but a quality chart unwrap is the missing half
(`docs/lightmapping.md`).

The island bakes its own light probes at start — a 4×3×4 grid over the play space, against the geometry the
builder just made (`docs/light-probes.md`). That is what gives the moving player the light the static island
cannot: darker under a canopy, warm where the meadow bounces sun. A project with an authored level would bake
from **File > Bake Light Probes** instead and ship the `.lightprobes` asset; this template's world only exists
once it has been built, so its bake runs there.

The meadow is drawn by `Shaders/grass.glsl`, a custom shader (docs/shaders.md): edit it while the
game runs to change how the grass sways, parts around you and shades. Delete the file and the island
has no grass.

To play with others, start `dotnet run --project src/OvercoreServer` and set the `OVERCORE_SERVER` environment
variable (for example `127.0.0.1:7777`), or the builder's **Game Server Address**, before pressing **Play**. With two
or more players the server starts a match after 10 seconds. See docs/netcode.md.

If the mannequin fails to import (e.g. you deleted `Assets/`), the capsule body stays as
the visible fallback — the game remains playable.
