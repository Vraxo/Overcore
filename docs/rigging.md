# Animation Rigging: procedural bone constraints after the Animator

> **Status: implemented.** `RigBuilder`, `Rig`, `TwoBoneIKConstraint`, `MultiAimConstraint` and
> `ChainIKConstraint` are components the editors offer from **Add Component**, evaluated by the scene's
> animation step after every `Animator`/`AnimationPlayer` pose is written and before `LateUpdate`.
> This document is the contract: evaluation order, the frame restore, weights, each constraint's
> fields, and the recipe that ports a hand-written aim layer onto it.

Overcore already had Unity's built-in IK: `Animator.SetIKPosition` and friends, solved in the
Animator's own pass against a humanoid `Avatar` (see [`avatar.md`](avatar.md) §8). What it did not
have is the layer Unity later split into the **Animation Rigging** package — and Unreal into Control
Rig: named bone chains, driven by named target objects, blended by weights, on rigs of any shape.
An `Avatar` is a humanoid contract; a gun doesn't have one. The aim layer of a third-person shooter —
spine and arms re-posed after the clip so the weapon sits exactly on the crosshair while the
locomotion clip keeps playing underneath — is Animation Rigging's textbook case, and it is the layer
this document adds.

## 1. The mapping

| Unity Animation Rigging | Overcore |
| :--- | :--- |
| `RigBuilder` (on the character) | `RigBuilder` — collects, orders and evaluates every constraint in its subtree |
| Rig layer (`Rig` + weight) | `Rig` component — a weight multiplier over the constraints under it |
| `TwoBoneIKConstraint` | `TwoBoneIKConstraint` — same stated fields, solved by the existing `TwoBoneIK` kernel |
| `MultiAimConstraint` | `MultiAimConstraint` — one driven bone; stack components to aim a chain bone by bone |
| `ChainIKConstraint` | `ChainIKConstraint` — the hierarchy path from root bone to tip bone |
| Constraint `weight` | `RigConstraint.Weight`, clamped to `0..1` |
| Rig-layer ordering | `RigConstraint.Order`, then hierarchy order |

Two deliberate differences, both in the direction of the engine's existing habits:

- **Iterations.** Unity evaluates a rig once per frame. `RigBuilder.Iterations` re-runs the whole
  rig against its own output — the convergence loop a hand-written aim layer runs to land a weapon
  on its crosshair to a fraction of a degree, built in instead of re-derived in game code.
- **Frame restore.** The builder snapshots every bone any active constraint drives and the scene
  step restores those locals before the next frame's animation is sampled — the same capture/restore
  the legacy IK pass performs (`AnimatorIK.CaptureIKFrame`/`RestoreIKFrame`), generalized from the
  humanoid bone set to whatever the rig names. A rig never leaks into a clip's baseline, never
  accumulates bend across frames, and switching a constraint or builder off hands its bones back to
  the clip on the next frame.

## 2. Evaluation order

One frame is Unity's, with the rig inside the animation step:

```
Update (scripts set weights, park target objects)
  → rig restore        (driven bones back to the animation's last written pose)
  → AnimationPlayer / Animator advance
      (pose sampled and written; legacy Avatar IK pass; OnAnimatorIK)
  → rig evaluation     (constraints, Iterations times, in Order)
  → LateUpdate (scripts read or finish the final pose)
```

Evaluating by hand is the same two calls in the same order — `RigBuilder.RestoreFrame()` then
`RigBuilder.Evaluate()` — which is how the tests and an editor scrubber drive a rig. `Evaluate()`
restores first if a snapshot is held, so evaluating the same pose twice is idempotent. The
physics-clock step (`AnimatePhysics` animators) brackets rigs the same way.

A bone a constraint drives is owned by the rig for the duration of the animation step: a script that
poses the same bone in `LateUpdate` will see that pose restored before the next frame's sampling.
Write procedural detail to bones the rig does not name, or fold it into a constraint's target.

## 3. Weights

The weight a solver sees is one product, clamped to `0..1`:

```
effective = constraint.Weight × nearest Rig.Weight × RigBuilder.Weight
```

The nearest `Rig` is found by walking from the constraint's object upward (`GetComponentInParent`);
with no ancestor layer the multiplier is one. Zero anywhere mutes that path — the layer is the
per-limb mute, the builder's weight the whole-rig fade, the constraint's the per-solver blend a
script animates (an aim amount, a holster blend) without touching the scene graph.

## 4. The constraints

Targets are **objects read live every evaluation** — the bone's target can be an object a clip
animates or one a script parks each frame; the solver never caches it. That is the Unity model, and
it is what makes a script-driven aim point (a crosshair ray's end this frame) a rig input rather
than new engine API. All references are to `GameObject`s, the engine's scene-reference currency;
the constraint works through their `Transform`s.

### TwoBoneIKConstraint

`RootBone`, `MidBone`, `EndBone`, `Target`, `TargetOffset`, `Hint`, `HintOffset`, `Stretch`.

The end bone lands on the target's world position (plus the world-space offset). The mid bone bends
toward the hint (the pole), or keeps its current bend plane when no hint is named. `Stretch` is the
fraction past bone length the chain may grow to reach a far target; growth is applied absolutely
from the snapshot scale each pass, so builder iterations cannot compound it. Only the root and mid
rotations (and stretch scales) are written — the end bone arrives by construction and keeps the
clip's orientation.

### MultiAimConstraint

`DrivenBone`, `Target`, `TargetOffset`, `AimAxis`, `UpAxis`, `WorldUpType`, `WorldUp`.

Turns one bone so its local `AimAxis` points at the target, with `UpAxis` rolled as close to the
world up as the aim allows: the swing runs first, then a roll about the new aim direction carries
the up axis into the plane the world up defines, so the two corrections never fight. Defaults are
the engine's forward and up (`-Z`, `+Y`). `WorldUpType` is Unity's enum: `Scene` (the `WorldUp`
direction), `Target` (the target's own up), `Object` (the driven bone's parent's up axis — the aim
rolls with the carrying body), or `None` (aim only, twist is the shortest swing's).

### ChainIKConstraint

`RootBone`, `TipBone`, `Target`, `TargetOffset`, `StartWeight`, `EndWeight`.

The chain is the hierarchy path from root to tip, collected per evaluation. Each bone turns by its
share of the angle between the tip and the target as seen from that bone (cyclic-coordinate descent,
run from the tip-ward joint back to the root — CCD's convergence order), shares lerping from
`StartWeight` to `EndWeight` along the chain; the tip's position is re-read after every bone turns. The tip bone's own rotation is never written — a
tip that also needs orienting takes a `MultiAimConstraint`. A tip outside the root's subtree is not
a chain, and the constraint holds the pose.

## 5. Porting Lootopia's aim layer

Lootopia (Three.js) hand-rolls this layer in `src/game/aim.ts`: after its `AnimationMixer` poses a
clip, it re-poses spine/neck/head and both arms so the rifle in the `weapon_socket` bone points
along the crosshair — three convergence passes, spine bones taking half the remaining error each,
the support arm solved two-bone onto the gun's forend, the touched bones' locals saved and undone
before the next mixer update. On this layer the same rig is data, not code:

| Lootopia (`aim.ts`) | Rigging port |
| :--- | :--- |
| `undoAim` / `aimUndo` maps | the builder's snapshot/restore — deleted bookkeeping |
| 3-pass convergence loop | `RigBuilder.Iterations = 3` |
| Spine1/Spine2 × 0.5, Neck × 0.04, Head × 0.05, RightArm × 0.18, RightForeArm × 0.1, RightHand × 0.15 | one `MultiAimConstraint` per bone at that `Weight`, all aimed at a script-parked aim target (`socket + aimDir × 10`), each scaled per frame by the aim amount the script already computes |
| `solveArmIK` support arm onto the forend | `TwoBoneIKConstraint` on the left arm; its `Target` is the object the script parks at `forend = origin + effDir × 0.2 + gunUp × -0.045`, its `Hint` parked along the pole direction |
| Hip-fire partial tracking (floor 0.5, yaw clamp ±1.15 rad) | the script clamps the parked aim point, exactly as today; the weights carry the partial amount |
| Steady-ADS reference damping | stays script-side, as in Unity: settle the parked aim point, not the solver |

The rest of the port never touches this layer: the clips already crossfade in an `Animator`, the
socket parenting is a reparent, and the recoil/dip of `weapons.ts` is a `LateUpdate` write to the
weapon object — which the rig does not name, so it is never restored away.

**One thing the port turned out not to need.** Lootopia's shipped character bakes the hold: its build
script re-poses the arms onto the rifle with IK once, so at run time the browser game only crossfades
clips and never evaluates this layer at all. The template follows the artefact rather than the prose —
`Assets/ual-armed.glb` plays through `LootopiaAvatarClips` with `LootopiaRiggedAvatar.AimRig` off, and
the rig above is what an **un-armed** clip set needs (`Assets/ual-mannequin.glb`, which is also the
fixture `LootopiaRigRecipeTests` uses to prove the recipe still converges).

## 6. Boundaries

- `MultiAimConstraint` drives one bone. A chain of aims is several components (each bone's share is
  its own weight — which the aim layer wants anyway) or one `ChainIKConstraint` for position.
- Targets and hints are object positions with a world-space offset; there is no baked world point,
  because a rig whose target is a constant is a clip.
- The legacy Avatar IK pass and a rig can drive the same limb: the rig evaluates after it and wins,
  bone by bone, which is the layering Unity's own post-process rigs have.
- Constraints are collected from the builder's subtree. A constraint added at runtime joins on the
  next `RefreshConstraints()` (or the next evaluation if the collection was empty or lost a member
  to destruction).
