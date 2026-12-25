# UAL character assets

Both files are CC0 1.0 (public domain, no attribution required; credited here for provenance) and come from the
Quaternius Universal Animation Library (<https://quaternius.com/packs/universalanimationlibrary.html>), via the
`balatabi98-ops/anim-demo` trimmed copy `BalaKod_Human_UAL.glb`.

## `ual-armed.glb` — the character the template plays

The same skinned character the browser build ships at `public/assets/ual-armed.glb`, built by its
`scripts/build-character.mjs`. The mesh and the 65-joint rig are the UAL mannequin unchanged; what the build adds is
the part that matters at run time:

- **An eight-way walk ring** — `Walk`, `WalkFwdRight`, `WalkRight`, `WalkBackRight`, `WalkBack`, `WalkBackLeft`,
  `WalkLeft`, `WalkFwdLeft`, grafted in from the Universal Animation Library 2 (UAL2, CC0). Same skeleton, so the
  channels remap by bone name.
- **The remaining poses** — `Idle`, `Run`, `Sprint`, `CrouchIdle`, `CrouchWalk`, `Slide`, `Jump`, `Fall`, plus
  `IdleUnarmed` and `Dance` for a lobby the template does not have.
- **A baked rifle hold** — every locomotion clip's arms were re-posed onto a weapon by IK in the build script, so the
  runtime never poses a bone. This is why the template crossfades clips instead of driving an aim rig.
- **A `weapon_socket` bone** at the grip, which the island builder's rifle is parented to.

## `ual-mannequin.glb` — the un-armed build source

The trimmed source the browser build generates the armed character from, kept here for two reasons: it is what
`scripts/build-character.mjs` consumes, so the armed file's provenance is reproducible; and it is the fixture the
engine's aim-rig recipe is tested against — a rig whose clips *are* un-armed is the only case where a runtime aim rig
has something to correct (`LootopiaRigRecipeTests`, `docs/rigging.md` §5).

Its clips are the pre-IK set: `Idle_Loop`, `Jog_Fwd_Loop`, `Sprint_Loop`, the seven directional walk loops, crouch
idle/forward, slide start/loop/exit, `Jump_Loop` and `BK_Jump`. No socket, no baked hold.
