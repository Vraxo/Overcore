# Lootopia template

A playable hero-shooter island whose player is the armed UAL character the browser build ships — the former
*Lootopia island* and *Lootopia rig prototype* templates, unified into one project: the island world/match stack
(docs/lootopia-gameplay.md) worn by a clip-driven skinned character instead of the builder's capsule.

Open the project and press **Play**: WASD + mouse look move the character (the clips follow the player controller's
velocity sector and speed), hold **Right Mouse** to aim, **Shift** sprints, **Space** jumps, **Ctrl** crouch-toggles,
**C** slides, **E** loots, **1/2/3** switch weapons, **R** reloads, **M** toggles the minimap, and **Esc** opens the
menu — which really pauses the match — with resume, settings (look sensitivity and sound volume) and a report row
that says it is not connected. Arrows select and turn a setting, Enter activates, Esc resumes.

The island is populated: a **solo** match drops ten bots on it (duos twelve, squads fifteen — `LootopiaPlaylist`),
each one running the ported `updateBots` behaviour tree behind a navigation mesh the island bakes at start. They hunt
you, take cover, shoot with Lootopia's accuracy curve, and are killable — you win when the last of them is down. The
mode line at the top of the HUD reads `SOLO · ZERO BUILD`, as the browser build's does. Online the playlist is also
the sides (`LootopiaTeams`): team-mates cannot damage each other, a match is won by the last side standing rather than
the last player, and the minimap marks a team-mate cyan against everybody else's red. `Bots` is a scene property
(`10` here); an island built in a test leaves it at `0`. The island — terrain, ocean,
pickups, storm wall, fog, dummies, HUD — is built by `LootopiaIslandBuilder` at start; the `Body` capsule it spawns
for the player is hidden once `LootopiaRiggedAvatar` imports the bundled character (`Assets/ual-armed.glb`, CC0 — see
`Assets/UAL-NOTICE.md`), and the `Gun` it spawns is re-parented to the model's `weapon_socket`, where it follows the
hand through every clip without being positioned per frame.

The character's clips **bake the rifle hold**: the build script re-posed the arms onto a weapon by IK, and at run time
the rig only crossfades between clips — Idle, the eight-way walk ring, Run, Sprint, CrouchIdle, CrouchWalk, Slide,
Jump and Fall — chosen by one function that is Lootopia's `clips.ts` verbatim (`LootopiaAvatarClips.Select`: airborne
beats sliding, sliding beats crouching, the sprint cycle is withheld while firing, and slow or sideways movement stays
on the walk ring instead of moonwalking on the forward cycle). Crossfade lengths are that file's too: a slide cuts in
in 0.07 s, a crouch eases in over 0.17 s, everything else takes 0.14 s. The engine's aim rig (`RigBuilder` + MultiAim
bones, docs/rigging.md §5) is still there, behind `LootopiaRiggedAvatar.AimRig` and off by default, because the only
rig it has anything to correct is an un-armed one — `Assets/ual-mannequin.glb`, the model the armed character is built
from.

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
variable (for example `127.0.0.1:7777`), or the builder's **Game Server Address**, before pressing **Play**. A server
serves one playlist — `--playlist squads` — and turns away clients that ask for another, so with more than one room
set `OVERCORE_SERVERS="solo=127.0.0.1:7777, squads=127.0.0.1:7778"` instead and the island joins the room its own
**Playlist** belongs to (it stays offline if there is none). With two
or more players the server starts a match after 10 seconds. Other players wear the same character you do: the avatar
template carries a rig, and each one animates from the snapshot's pose flags plus the movement measured off the
positions it is drawn at — the wire carries no velocity, on purpose (docs/netcode.md). See docs/netcode.md for the rest.

If the character model fails to import (e.g. you deleted `Assets/`), the capsule body stays as the visible fallback —
the game remains playable.
