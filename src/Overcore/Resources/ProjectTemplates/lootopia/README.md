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
(`AIController` + `LootopiaBotController` posts the sector/aim the rig reads) and with
networked remotes (`LootopiaRemoteAvatar` drives the same Animator parameters).

The meadow is drawn by `Shaders/grass.glsl`, a custom shader (docs/shaders.md): edit it while the
game runs to change how the grass sways, parts around you and shades. Delete the file and the island
has no grass.

To run it as a match server, add a `NetworkManager` (URL `ws://127.0.0.1:4173/play` inside
the builder) or set `LootopiaSession` values on the Player after Play.

If the mannequin fails to import (e.g. you deleted `Assets/`), the capsule body stays as
the visible fallback — the game remains playable.
