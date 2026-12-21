# UAL mannequin source asset

`ual-mannequin.glb` is the build source for the game's character model
(`public/assets/ual-armed.glb`, produced by `scripts/build-character.mjs`).

It is a trimmed copy of `BalaKod_Human_UAL.glb` from the
[balatabi98-ops/anim-demo](https://github.com/balatabi98-ops/anim-demo)
repository: the Quaternius Universal Animation Library (UAL) mannequin and
its mocap clips, reduced to the clips the generator uses (idle/walk/jog/
sprint, crouch idle/forward, slide start/loop/exit, BK_Jump, jump loop).
The mesh and rig are unchanged.

- **Source:** Quaternius, Universal Animation Library —
  https://quaternius.com/packs/universalanimationlibrary.html
- **License:** CC0 1.0 public domain (no attribution required; credited
  here for provenance).

The directional walk clips (`Walk_L_Loop`, `Walk_R_Loop`, `Walk_Bwd_Loop`,
`Walk_Bwd_L_Loop`, `Walk_Bwd_R_Loop`, `Walk_Fwd_L_Loop`, `Walk_Fwd_R_Loop`)
were grafted in from the Quaternius Universal Animation Library 2 (UAL2,
CC0) `UAL2.glb` — same skeleton, so channels remap by bone name. They power
the game's 8-way directional walk gait at walk speed.
