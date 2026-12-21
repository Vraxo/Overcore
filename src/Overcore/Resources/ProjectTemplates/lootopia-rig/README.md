# Lootopia rig — a character port prototype

This sample is the animation half of a Lootopia port, end to end: the same rigged
character Lootopia ships, driven by Overcore's animation systems. Open the project,
press Play, and walk the mannequin around while aiming.

- `Assets/ual-mannequin.glb` — the Quaternius Universal Animation Library mannequin with
  UAL2's directional walk clips grafted in (CC0; see `Assets/UAL-NOTICE.md`). It imports
  at runtime through `ModelImporter`; nothing is pre-baked.
- `Scripts/LootopiaRigPrototype.cs` — the whole rig in one script, mirroring Lootopia's
  `aim.ts` and movement code:
  - an `AnimatorController` built in code whose single *Locomotion* state is a
    **freeform-directional `BlendTree2D`** (`MoveX`/`MoveY`) over the eight directional
    walk clips, with `Idle_Loop` parked at the origin;
  - a **`RigBuilder`** (3 iterations, like `aim.ts`'s three correction passes) carrying a
    `MultiAimConstraint` per aim bone at Lootopia's fractions — spine_02/spine_03 0.5,
    neck_01 0.04, Head 0.05, upperarm_r 0.18, lowerarm_r 0.10, hand_r 0.15 — all aimed at
    the scene's `AimTarget` marker;
  - a `TwoBoneIKConstraint` pinning the support hand to the weapon's forend (0.2 m ahead
    of the right hand along the aim, dropped 0.045 m), elbow poled down-and-back.

## Controls

- **WASD** — walk relative to facing; the blend tree mixes the eight walk clips by heading.
- **Q / E** — turn the character.
- **Hold right mouse** — full aim (hip play keeps a partial aim floor, as in `aim.ts`).
- **R / F** — pitch the aim point.
- **Shift** — hustle (the blend tree clamps past its ring, so this mostly changes speed).

## Try this

- Strafe and backpedal to watch the directional clips blend instead of cutting.
- Hold aim and turn: the torso, head and weapon arm track the `AimTarget` marker while
  the legs keep walking — then release and watch the rig relax to the hip-play floor.
- Open `Scripts/LootopiaRigPrototype.cs` and change a fraction in `AimBones` (or the
  builder's `Iterations`) to feel how `aim.ts`'s recipe maps onto Overcore's rigging
  layer (`docs/rigging.md`).

## Not ported (yet)

Lootopia's steady-ADS sway damping, hip-fire yaw clamping and sprint holster are
gameplay-layer behaviours in the original; they belong in the driving script, not the
rig. The walk ring also has no sprint cycle — Shift speeds the root without a faster
clip. See `docs/rigging.md` for the full recipe and `docs/animation.md` §4.3 for the
blend-tree modes.
