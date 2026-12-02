# Avatar & Humanoid Retargeting

> **Status: increments 1–4 have landed.** The humanoid description (`HumanDescription`, `HumanBone`,
> `HumanLimit`, `SkeletonBone`), the trait tables (`HumanBodyBones`, `HumanTrait` — 55 bones, 55 muscles),
> `Avatar.BuildHumanAvatar` with its validation, muscle space (`HumanPose`, `MuscleAxes`, `MuscleSpace` — the
> extract/apply round trip), retargeting (`Retargeter`, `AvatarMask`, `HumanoidAutoMapper`, `AvatarAsset`),
> root motion (`ApplyRootMotion`, `OnAnimatorMove`/`OnAnimatorIK`, the delta channel), and the IK pass
> (`TwoBoneIK`, `TwistDistribution`, foot planting, motion warping) all exist and are pinned by tests. §9 says
> what remains honest, in one list.

[`animation.md`](animation.md) §9 names this layer the largest omission in the engine: **a humanoid clip authored for
one skeleton does not fit another.** The four animation increments rebuilt Unity's clip model, pose blending, state
machine and GPU skinning, but all of it works only on the rig the clip was authored on. Mixamo, ActorCore, VRoid —
the whole ecosystem of humanoid content assumes the opposite: any clip on any character.

This document is Unity's `Avatar` and Mecanim muscle space, reimplemented. A **description** maps humanoid bone
names onto a rig's skeleton, an **Avatar** is that mapping validated against the rig's T-pose, **muscle space** is
the rig-independent pose both sides translate through, and **retargeting** is the round trip. The end state is one
sentence: *any humanoid clip plays on any humanoid character.*

## 1. Why muscle space

Retargeting is not copying rotations. A rotation that means "upper arm forward" on a rig with 30 cm arms means
something visibly wrong on a rig with 45 cm arms and a differently oriented shoulder — bone axes are authored per
rig, proportions differ, and a raw quaternion transfer overshoots, undershoots and breaks at every joint whose axis
the two rigs disagree about.

Mecanim's answer is a pivot both sides agree on. Each human bone has at most three degrees of freedom (a spine
flexes, twists; a knee only stretches and twists), and each DoF is a **muscle**: a value in `[-1, 1]` (one-way joints
run `[0, 1]`) measured against **that rig's own T-pose and its own limits**. Muscle `21` is
`Left Upper Leg Front-Back` on every rig in the world; what a `+0.4` on it *looks like* is rig-specific and lives in
the Avatar. Retargeting is then two conversions:

```
source rig pose ──(source Avatar)──▶ 55 muscle values ──(target Avatar)──▶ target rig pose
```

The conversions are arithmetic over quaternions and the description's tables — the same property that makes the rest
of [`animation.md`](animation.md) testable without a window or a GPU. But the pivot only works if both sides agree on
the table *exactly*: muscle index 21 must mean the same DoF on every machine that reads a muscle-space file. That is
why §3 is worth reverse-engineering to the string, and why the tests pin it.

## 2. The humanoid description

`HumanDescription` mirrors Unity's — the argument `AvatarBuilder.BuildHumanAvatar` takes — field for field, with one
deliberate difference in addressing. Unity names bones by transform name and takes the hierarchy from the
`GameObject` it is handed. **Overcore names bones by hierarchy path**, the same address clip curves use
(`animation.md` §2, `"Hips/Spine/Chest"`), so a description is pure data: no scene, no object graph, and every
validation rule below is a string comparison a test can make.

| Field | Type | Default | Meaning |
| :--- | :--- | :--- | :--- |
| `Human` | `HumanBone[]` | — | The mapping. Each entry names one human bone and the skeleton bone it is. |
| `Skeleton` | `SkeletonBone[]` | — | The rig's **T-pose**: local TRS per skeleton bone, in path addresses. |
| `UpperArmTwist` | `float` | `0.5` | Twist distribution, §8. Reserved until then. |
| `LowerArmTwist` | `float` | `0.5` | Twist distribution, §8. Reserved until then. |
| `UpperLegTwist` | `float` | `0.5` | Twist distribution, §8. Reserved until then. |
| `LowerLegTwist` | `float` | `0.5` | Twist distribution, §8. Reserved until then. |
| `ArmStretch` | `float` | `0.05` | Bend compensation, §8. Reserved until then. |
| `LegStretch` | `float` | `0.05` | Bend compensation, §8. Reserved until then. |
| `FeetSpacing` | `float` | `0` | Foot separation correction, §8. Reserved until then. |
| `HasTranslationDoF` | `bool` | `false` | Whether the hips translation is muscle space's own DoF (§7) or root motion's. |
| `RootMotionBoneName` | `string` | `""` | The skeleton bone root motion is extracted from — normally the hips. |

`HumanBone` is one mapping row; `SkeletonBone` is one T-pose row; `HumanLimit` is a bone's DoF range in muscle units:

| `HumanBone` | `SkeletonBone` | `HumanLimit` |
| :--- | :--- | :--- |
| `HumanName`: `HumanBodyBones` | `Name`: path | `UseDefaultValues`: `bool` (default `true`) |
| `BoneName`: skeleton path | `Position`, `Rotation`, `Scale`: local TRS | `Min`, `Max`: `Vector3`, one axis per DoF |
| `Limit`: `HumanLimit` | | `Length`, `Vector3 Axis`: reserved for §8 |

The limit's `X`/`Y`/`Z` axes are the bone's DoF 0/1/2 — `X` is the bone's first muscle (`LeftUpperLeg` `X` is
`Left Upper Leg Front-Back`). `UseDefaultValues` defers to the trait defaults in §3; otherwise the authored `Min`/
`Max` are the range.

A description serializes like every other asset in the tree: YAML inside, a `.meta` sidecar with a guid
(`prefabs.md`). `AvatarAsset.Save`/`Load` read and write the shape below — the same standing path `animation.md`
§6 walks for `.anim` and `.controller`, whose files remain contracts:

```yaml
# Hero.avatar
Human:
- HumanName: LeftUpperLeg           # HumanBodyBones name
  BoneName: "Hips/LeftUpLeg"        # skeleton path — the address clip curves use
  Limit:
    UseDefaultValues: true
    Min: [-1, -1, -1]
    Max: [1, 1, 1]
    Length: 0
    Axis: [0, 0, 0]
Skeleton:                           # the T-pose, same addressing
- Name: "Hips"
  Position: [0, 1, 0]
  Rotation: [0, 0, 0, 1]
  Scale: [1, 1, 1]
UpperArmTwist: 0.5
LowerArmTwist: 0.5
UpperLegTwist: 0.5
LowerLegTwist: 0.5
ArmStretch: 0.05
LegStretch: 0.05
FeetSpacing: 0
HasTranslationDoF: false
RootMotionBoneName: "Hips"
```

## 3. The trait tables

Two types carry the reverse-engineered data. Both are static tables over arrays — no state, no scene, no clock.

**`HumanBodyBones`** is Mecanim's enum, values in Mecanim's order: `Hips = 0` … `Jaw = 23`, the fingers
`LeftThumbProximal = 24` … `RightLittleDistal = 53`, `UpperChest = 54`, `LastBone = 55`. The order is load-bearing —
muscle-space files and retargeting caches index by it — so a test pins the mapping from enum value to table index.

**`HumanTrait`** holds the tables themselves, mirroring the shape of `UnityEngine.HumanTrait`:

| Member | What it is |
| :--- | :--- |
| `BoneCount`, `MuscleCount` | `55` and `55`. |
| `GetBoneName(HumanBodyBones)` | The Unity spelling — and the Unity spellings of the finger bones **have spaces**: `"Left Thumb Proximal"`, `"Left Index Intermediate"`. That quirk is Mecanim's, and it is kept verbatim so an importer given Unity names matches without guesswork. |
| `TryGetBone(string, out HumanBodyBones)` | Resolves either spelling: the enum name (`"LeftThumbProximal"`) or the Unity name (`"Left Thumb Proximal"`). |
| `GetMuscleName(int)` | The 55 `HumanTrait.MuscleName` strings, in Mecanim's order (table below). |
| `ParentOf(HumanBodyBones)` | The human parent (`LeftFoot` → `LeftLowerLeg` → … → `Hips`); `null` for `Hips`. |
| `MuscleCountFor(HumanBodyBones)` | DoFs of a bone: spine/neck/head blocks are 3, knees/elbows 2, toes 1, **hips and fingers 0**. |
| `MuscleFromBone(bone, dof)` | The muscle index of a bone's DoF, or `-1` — the `HumanTrait` function of the same name. |
| `BoneFromMuscle(int)` | The bone that owns a muscle. |
| `GetMuscleDefaultMin/Max(int)` | The default range of one muscle (see below). |

Muscle layout — one block per bone, in muscle order. This is the table the round trip lives or dies by:

| Muscles | Bone | Names |
| :--- | :--- | :--- |
| 0–2 | `Spine` | `Spine Front-Back`, `Spine Left-Right`, `Spine Twist Left-Right` |
| 3–5 | `Chest` | `Chest Front-Back`, `Chest Left-Right`, `Chest Twist Left-Right` |
| 6–8 | `UpperChest` | `UpperChest Front-Back`, `UpperChest Left-Right`, `UpperChest Twist Left-Right` |
| 9–11 | `Neck` | `Neck Nod Down-Up`, `Neck Tilt Left-Right`, `Neck Turn Left-Right` |
| 12–14 | `Head` | `Head Nod Down-Up`, `Head Tilt Left-Right`, `Head Turn Left-Right` |
| 15–18 | `LeftEye`, `RightEye` | `Left/Right Eye Down-Up`, `Left/Right Eye In-Out` |
| 19–20 | `Jaw` | `Jaw Close`, `Jaw Left-Right` |
| 21–28 | left leg | `Left Upper Leg Front-Back` … `Left Toes Up-Down` (upper leg 3, lower leg 2, foot 2, toes 1) |
| 29–36 | right leg | `Right Upper Leg Front-Back` … `Right Toes Up-Down` |
| 37–45 | left arm | `Left Shoulder Down-Up` … `Left Hand In-Out` (shoulder 2, arm 3, forearm 2, hand 2) |
| 46–54 | right arm | `Right Shoulder Down-Up` … `Right Hand In-Out` |

Three facts about this table are worth stating plainly, because each one is a bug waiting for a reader who assumes
otherwise:

- **The hips have no muscles.** The hips carry root motion — translation and body-facing rotation (§7). Muscle 0 is
  the first spine DoF. `MuscleFromBone(Hips, _)` is `-1`, as it is for every finger bone: fingers pose by direct
  rotation on the hierarchy, not through muscle space.
- **Twist is a muscle, not an afterthought.** `Spine Twist Left-Right`, `Left Upper Arm Twist In-Out`, the
  `… Forearm Twist In-Out` and `… Lower Leg Twist In-Out` entries are ordinary muscles in the block, and the
  description's twist fields (§8) only say how a bone's twist muscle is *distributed*, not whether it exists.
- **One-way joints run `[0, 1]`, everything else `[-1, 1]`.** Five muscles cannot travel through zero:
  `Jaw Close` (19), `Left Lower Leg Stretch` (24), `Right Lower Leg Stretch` (32), `Left Forearm Stretch` (42),
  `Right Forearm Stretch` (51) — a jaw cannot open past closed, a knee and an elbow cannot hyper-extend. This is
  muscle space's own contract rather than a byte-for-byte copy of a Unity install: the names, counts and ordering
  above are `UnityEngine.HumanTrait`'s public tables, while the default ranges are pinned by *our* tests and a
  per-avatar `HumanLimit` overrides them either way. §9 keeps that distinction honest.

## 4. Building an avatar

`Avatar.BuildHumanAvatar(description, name)` returns a `AvatarBuildResult` — an `Avatar?` and the list of errors.
Unity logs problems and hands back an invalid avatar that fails every query; **an Overcore avatar that exists is
valid**, and `result.Avatar == null` with the reasons in `result.Errors` is the failure shape. A malformed
description is a data error, not an exception.

Validation, in order. Each rule names its error text's subject, so a test can point at the failing row:

1. **The skeleton is not empty** — `"the description has no skeleton bones."`
2. **`HumanName` is a real bone** — not `LastBone`, not an undefined enum value. (Names arriving as strings are
   resolved by `HumanTrait.TryGetBone` *before* a `HumanBone` is built, so the type stays the check.)
3. **A human bone maps at most once** — `'LeftLowerLeg' is mapped twice.`
4. **`BoneName` names a skeleton bone** — empty is `'LeftLowerLeg' names no skeleton bone.`; a path the skeleton
   list does not hold is `'LeftLowerLeg' maps to 'Hips/Leg', which the skeleton does not have.`
5. **Two human bones do not share a skeleton bone** — `'LeftFoot' and 'LeftToes' both map to 'Hips/LeftFoot'.`
6. **Every mapped bone descends from the hips** — path-prefix check, `'Root/LeftUpLeg' does not descend from the
   hips 'Hips'.` The hips' own path is exempt.
7. **The required set is mapped** — Mecanim's minimum, 15 bones: `Hips`, `Spine`, `Head`, and both complete limb
   chains (`Left/RightUpperLeg`, `Left/RightLowerLeg`, `Left/RightFoot`, `Left/RightUpperArm`, `Left/RightLowerArm`,
   `Left/RightHand`). Missing is `required bone 'LeftHand' is not mapped.` Neck, chest, shoulders, toes, eyes, jaw
   and fingers are optional, exactly as in Unity.
8. **Human chains follow the skeleton's nesting** — walking `ParentOf` up from a mapped bone to the nearest mapped
   human ancestor, that ancestor's path must prefix the bone's path:
   `'LeftLowerLeg' is not under its human parent 'LeftUpperLeg' ('Hips/LeftUpLeg').` Unmapped links in the chain are
   skipped — with no `Neck` mapped, `Head` is checked against `Spine`.
9. **`RootMotionBoneName`, when set, is in the skeleton.**

A valid `Avatar` exposes the mapping as queries, and nothing else — there is no live rig inside it, which is what
keeps it buildable and testable without a scene:

| Query | Returns |
| :--- | :--- |
| `ContainsBone(bone)` / `MappedBones` | What is mapped, in enum order. |
| `TryGetSkeletonPath(bone, out path)` / `GetSkeletonPath(bone)` | The path of a mapped bone. |
| `GetSkeletonIndex(bone)` | The bone's index in the description's `Skeleton` list (`-1` if unmapped) — the join key to a live `Skeleton`. |
| `GetMuscleRange(muscle, out min, out max)` | The effective range of one muscle: the mapped bone's `HumanLimit` when `UseDefaultValues` is false, the trait defaults otherwise, and the trait defaults for a muscle whose bone is unmapped. |

## 5. Muscle space — increment 2 (landed)

The conversion is pure functions over a pose and an avatar — no renderer, no scene, no clock — and it is the piece
the whole layer is measured by. The tests measure it exactly.

- **`HumanPose`** — the 55 muscle values, plus `DeltaPosition`/`DeltaRotation` (the root motion §7 extracts with
  them; extract fills them from the root-motion bone). A muscle value is **quarter-turns**: `0` is the T-pose and `1` is a
  right-handed 90° rotation about the DoF's axis, clamped to `Avatar.GetMuscleRange`. Mecanim's muscle→angle
  mapping is an internal normalization with no public table; ours is exact, documented and invertible.
- **`MuscleAxes`** — per mapped bone, a right-handed orthonormal frame in the bone's T-pose local space, derived
  from the description and cached on `Avatar.Axes` (Unity bakes these into the avatar at import). The geometry: the
  **limb axis** runs down the bone toward its human chain child, and a `HumanLimit.Axis` on the bone overrides it —
  the rig saying which way its bone points. The swing axes are built so each muscle's positive extreme is exactly
  what its name says. The T-pose stands in body space: `+X` right, `+Y` up, `+Z` front — Unity's humanoid
  convention; the rig faces `+Z`.

  A DoF's axis is `cross(limb, reference)` — the rotation whose positive angle swings the bone toward the
  reference — except twist/turn muscles, which turn right-handed about the limb axis itself:

| Muscle | Positive extreme | Reference | Where |
| :--- | :--- | :--- | :--- |
| `… Front-Back` | front | `+Z` | spine blocks, upper legs, shoulders, upper arms |
| `… Left-Right` | left | `-X` | spine blocks, jaw |
| `… Nod Down-Up` | nod down (the top of the bone swings front) | `+Z` | neck, head |
| `… Tilt Left-Right` | tilt left | `-X` | neck, head |
| `… In-Out` | in, toward the body midline | `±X` by side | eyes, upper legs, hands |
| `… Down-Up` | down | `-Y` | eyes, shoulders, upper arms, hands |
| `… Up-Down` | up | `+Y` | feet, toes |
| `… Stretch` | flexion: the knee folds back (`-Z`), the elbow folds forward (`+Z`) | `-Z` / `+Z` | lower legs, lower arms |
| `… Twist …` / `… Turn …` | right-handed about the limb | the limb axis | every twist muscle |

  `Jaw Close` gets its own sentence: `0` is the closed T-pose and positive opens the mouth — a name is an axis
  label, the range is the direction, and the one-way `[0, 1]` is why the muscle cannot pass through closed. Swing
  DoFs take the frame's first and second axes **in order** and twist takes the third — never permuted — so a
  pathological limb direction can cost axis accuracy but can never break invertibility. Eyes and jaws derive their
  axes from bone geometry and are approximate: they move plausibly, the anatomy is not exact.

- **`MuscleSpace.Extract(source, avatar, target)`** and **`MuscleSpace.Apply(source, avatar, target)`** — hierarchy
  pose (`AnimationPose`, rotations only) ↔ `HumanPose`, clamped to `Avatar.GetMuscleRange`. A bone's DoFs compose
  in order over the bone's T-pose rotation — the first muscle's rotation outermost, the twist's innermost — so a
  zero pose is exactly the T-pose by construction. A mapped bone the pose does not hold is read as sitting at its
  T-pose; positions and scales are not muscle space's business and survive untouched.

  The contract, pinned by tests: **`Apply(Extract(pose))` reproduces the pose on every mapped bone within float
  epsilon**, and muscle `0` everywhere is exactly the T-pose. Two honesty notes: it is exact for poses inside the
  muscle ranges (a rotation past a range end clamps — the one lossy direction), and at the gimbal (the middle DoF
  exactly ±90°) the outer two values are not unique — extract splits the free rotation across them and the *pose*
  still round-trips.

## 6. Retargeting — increment 3 (landed)

- **Retargeting** is the round trip of §1: `Retargeter.Retarget` samples the source clip into poses, `Extract`s
  through the source avatar, `Apply`s through the target avatar, and re-keys a clip on the target's paths. Muscle
  values travel; local rotations and proportions do not — the same motion plays on a short thick rig and a tall
  thin one, each with its own arm length and bone frames. Events, length, frame rate and wrap mode ride along.
- **Avatar masks** close the gap `animation.md` §4.3 deliberately left open: `AvatarMask` names human bones
  (`LeftArm`, `Spine`, …) instead of rig paths, and `AnimatorLayer.Mask` resolves it against `Animator.Avatar` at
  play time, gating a layer's writes bone by bone — through plain states and through cross-fades. A mask with no
  avatar to resolve against drives no bones and warns once, rather than falling open.
- **`.avatar` assets and auto-mapping** — `AvatarAsset.Save`/`Load` round-trip the YAML of §2 with its `.meta`
  guid, and `HumanoidAutoMapper.Propose` guesses a mapping from bone names (Mixamo's `mixamorig:LeftUpLeg`
  family, `Bip001_Pelvis`, Unreal's `spine_01` ordinals, `L_UpperLeg` and friends). The guess is conservative
  where a name is ambiguous and leaves fingers to the user; `Avatar.Build` is the check on it.
- **Honest specifics.** The hips carry zero muscles, so their motion transfers T-pose-relative — the bob keeps its
  source amplitude until §7's root motion scales it. Zero-muscle bones the retargeter cannot transfer (fingers)
  stay at the target's T-pose. Re-sampling flattens interpolation: retargeted keys are linear. The inspector's
  mapping editor landed with increment 6 — the importer proposes on glTF import, the inspector corrects.

## 7. Root motion — increment 4 (landed)

`applyRootMotion` stopped being ignored: `Animator.ApplyRootMotion` (Unity's `applyRootMotion`) turns the channel on,
and everything below is what it does.

- **The delta channel.** The hips' translation and body-facing rotation are extracted per frame into
  `HumanPose.DeltaPosition`/`DeltaRotation` — the root-motion bone's offset from its T-pose, in the T-pose's frame —
  instead of sliding the root. `MuscleSpace.Extract` fills the fields, the retargeter re-keys them T-pose-relative
  onto the target's root-motion bone, and the animator turns consecutive frames into per-frame movement
  (`Animator.DeltaPosition`/`DeltaRotation`, Unity's `deltaPosition`/`deltaRotation`). With the channel on, the
  root-motion bone keeps the pose the frame started from: a walk cycle travels instead of sliding the skeleton.
- **`OnAnimatorMove`** on scripts (`Script.OnAnimatorMove`) decides what happens to the delta: consume it on a
  `CharacterController`, on a `Transform`, or not at all. `Animator.DeltaPosition`/`DeltaRotation` are readable
  either way. With no script implementing the hook, the delta moves the animator's own object — Unity's default.
- **`OnAnimatorIK`** is the hook §8's solvers run behind: `Script.OnAnimatorIK(int layerIndex)` fires per controller
  layer every frame, and the `AvatarIKGoal`/`AvatarIKHint` API (`SetIKPosition`, `SetIKRotation`, the weights, the
  hints) lands with it. The goals are recorded and readable; §8's pass makes them chase.
- **`HasTranslationDoF`** is no longer reserved: it says whether the hips translation is muscle space's own DoF —
  extracted and applied T-pose-relative, staying on the skeleton — or root motion's, riding the delta channel to
  move the object. The body-facing rotation is root motion either way.

## 8. IK and where we beat Unity — increment 5

Unity's retargeting ships no IK; the entire FinalIK ecosystem exists because of that, and it is why "even better" is
not a boast here but a checklist:

- **Two-bone IK** on arms and legs, with pole vectors — the fix for retargeted elbows and knees that point
  somewhere plausible-but-wrong.
- **Foot planting**: raycast the ground (`Physics` already has `Raycast`), lock the planted foot in world space,
  and let the pelvis drop with the terrain. Unity leaves this to plugins.
- **Motion warping**: scale and steer root motion toward a target — climb this ledge, grab this rail — while the
  clip keeps its authored timing. Unity has nothing comparable in the animation layer at all.
- **Twist distribution** finally reads `UpperArmTwist`/`LowerArmTwist`/`UpperLegTwist`/`LowerLegTwist`: the
  forearm's twist muscle splits between forearm and hand, so a wrist does not turn inside-out when the elbow
  rotates. `ArmStretch`/`LegStretch` compensate bent limbs; `FeetSpacing` separates feet.

**Landed (increment 5).** The pass runs inside `Animator.Advance`, after `OnAnimatorIK` has fired and the frame's
pose is on the bones, before the events fire: planted feet first (`Animator.PlantFoot`/`UnplantFoot` — the ground
is raycast at plant time and the pelvis drops with the terrain), then each weighted goal through its two-bone
chain (`TwoBoneIK.Solve` — the pole hint steers the bend plane, `ArmStretch`/`LegStretch` the reach), the end
bones' goal rotations, the twist split (`TwistDistribution.Split` — T-pose-relative roll about the limb line,
hands the fraction to the next bone without moving anything on the line), and `FeetSpacing` last. Motion warping
is the delta channel's own overlay (`Animator.WarpRootMotion`/`ClearMotionWarp`): each frame's delivered
translation becomes the straight line to the target, prorated over the window, landing exactly as it closes.

## 9. Honest gaps

- **Increments 1–12 have landed: the description, the tables, muscle space, retargeting, masks, `.avatar` assets,
  auto-mapping, root motion, the IK pass, the importer/editor wiring, the `.controller`/`.anim`/`.skeletons.yaml`
  files, the scene-side asset links, morph targets/blend shapes, Veldrid GPU skinning (scene, shadow and
  outline stages over the shared palette texture), and the OpenGL blend-shape buffer update — both backends draw
  morphs now, and a morph-only mesh draws and casts shadows through the static passes.** §8 is a status now, not
  just a contract.
- **Muscle values are Overcore's quarter-turn unit**, not Mecanim's internal muscle normalization — deliberate:
  the mapping is documented and invertible where Mecanim's is opaque. A clip muscle-mapped on one machine means
  the same angles on another.
- **`.avatar` files round-trip through `AvatarAsset`, and two things touch them now.** `ModelImporter` proposes a
  mapping on glTF import and the inspector's mapping editor corrects, validates and re-saves it (increment 6).
  What remains honest: DCC formats beyond glTF are out of scope, the mapping table carries no undo, and an
  imported proposal is a name-guess the rules check — not a T-pose analysis.
- **The trait tables are pinned by our tests, not by a Unity install.** Bone names, muscle names, counts and
  ordering follow `UnityEngine.HumanTrait`'s public API; the default muscle ranges (§3) are Overcore's table —
  correct in shape (one-way joints `[0, 1]`), not claimed byte-identical to Unity's internal limits. A per-avatar
  `HumanLimit` overrides them.
- **No T-pose verification.** A description's `Skeleton` is trusted to be the T-pose; nothing checks the pose is
  plausible until §5's axes derive from it, and that is where the check belongs.
- **`HumanName` is an enum, not Unity's strings.** YAML writes the enum name (`LeftThumbProximal`); the spaced
  Unity spelling (`"Left Thumb Proximal"`) lives in `HumanTrait.GetBoneName`/`TryGetBone` for importer interop. A
  file written by hand with Unity's spelling for a finger bone does not parse until the asset reader maps it.
- **The twist/stretch/spacing fields are live** (`HasTranslationDoF` landed with §7; the twist fields and
  `FeetSpacing` with §8) — and so are §8's honest edges: IK runs on two-bone chains only (hips, spine and fingers
  have no goal); `ArmStretch`/`LegStretch` grow the chain's bones rather than lengthening a lattice; a planted
  foot holds its ground point but the ankle does not pitch to the slope's normal; and motion warping steers the
  translation channel only — a clip's body-facing turn passes through.
- **The retargeter's limits, said plainly**: zero-muscle bones (fingers) stay at the target's T-pose; re-sampled
  keys are linear even when the source was cubic; and the root-motion channel keeps the source's bob amplitude
  (the base height is the target's, so the feet do not sink — but a giant retargeting a child's hop hops like a
  giant). Quaternion sign continuity is enforced between output keys so evaluation never slerps the long way.
- **Root motion's honest edges**: a loop wrap where the root curve resets shows a one-frame backward delta (the
  raw difference is reported; wrap compensation is not); the deltas are measured in the root-motion bone's parent
  space, and the no-script default moves the animator's object on that same assumption (the standard rig — the
  root bone directly under the animator — and deeper nesting applies the turn in the wrong frame).

## 10. What the tests pin

Everything here is deterministic table-and-string arithmetic, so the assertions are exact.

| Test | Pins |
| :--- | :--- |
| ✔ `BoneCount`/`MuscleCount` are 55 and the enum runs `Hips = 0` … `LastBone = 55` | the ordering retargeting indexes by (§3) |
| ✔ Enum value → bone name round-trips; the finger names keep Mecanim's spaces | `GetBoneName`/`TryGetBone` (§3) |
| ✔ `TryGetBone` accepts both spellings and rejects unknowns | importer interop (§3) |
| ✔ Bone names and muscle names are each unique | no accidental aliasing in the tables (§3) |
| ✔ The muscle blocks tile 0–54 with no gaps and no overlaps | the layout table (§3) |
| ✔ `MuscleFromBone`/`BoneFromMuscle` round-trip; out-of-range DoF is `-1` | the `HumanTrait` functions (§3) |
| ✔ Hips and every finger bone have zero muscles | root motion carries the hips (§3) |
| ✔ Exactly the five one-way muscles default to `[0, 1]`; the rest `[-1, 1]` | the default ranges (§3) |
| ✔ `ParentOf` walks every chain up to `Hips`, and `Hips` has no parent | the human hierarchy (§3) |
| ✔ A minimal 15-bone humanoid builds a valid avatar | the happy path (§4) |
| ✔ Each validation rule fires its own error and refuses the avatar | §4, rule by rule |
| ✔ `GetSkeletonIndex` joins to the description's skeleton list; unmapped is `-1` | the join key (§4) |
| ✔ `GetMuscleRange` honors `UseDefaultValues`, authored limits, and unmapped bones | the effective range (§4) |
| ✔ `Compose` applies the first rotation first | the composition convention the layer rests on (§5) |
| ✔ A zero pose is exactly the T-pose, and the T-pose extracts as zero muscles | muscle 0 = T-pose (§5) |
| ✔ Frame triples are right-handed orthonormal for every mapped bone | the Euler extraction's precondition (§5) |
| ✔ The straight rig's axes read as the muscle names say (thigh front/in/twist, spine bend, arm lower, knee fold) | the reference table (§5) |
| ✔ `HumanLimit.Axis` overrides the geometric limb direction | the rig's own hint (§5) |
| ✔ Values and pose round-trip inside the ranges; a rotation past a range end clamps | the §5 contract |
| ✔ The gimbal keeps the pose even when the outer values are not unique | the §5 contract |
| ✔ The round trip survives a T-pose that is not world-aligned | the frame derivation under rotation (§5) |
| ✔ A pose that lacks a mapped bone reads it at its T-pose; apply writes rotations only | the §5 boundaries |
| ✔ A retargeted clip is keyed to the target's paths and keeps the source's timing and events | the §6 contract |
| ✔ Muscle values survive the cross-rig trip; the source's local rotations do not | retargeting transfers motion, not quaternions (§6) |
| ✔ The hips travel T-pose-relative — target base height, source bob — the §7 stopgap | the honest hips transfer (§6) |
| ✔ Finger curves are dropped: zero muscles carry them nowhere | the retargeter's boundary (§6) |
| ✔ Retargeted quaternion keys never sit in opposite hemispheres | evaluation cannot slerp the long way (§6) |
| ✔ A mask includes subtrees and resolves to avatar paths; unmapped bones resolve to nothing | `AvatarMask` (§6) |
| ✔ A masked layer drives its bones and only its bones, in states and through cross-fades | the play-time gate (§6) |
| ✔ A mask with no avatar drives nothing rather than everything | an armed mask never falls open (§6) |
| ✔ Auto-mapping reads Mixamo/Biped prefixes, Unreal ordinals and side markers; a bare "Arm" maps to neither arm | `HumanoidAutoMapper` (§6) |
| ✔ An auto-mapped Mixamo rig builds a valid avatar | the guess passes the check (§6) |
| ✔ `.avatar` YAML round-trips a description — custom limits included — and writes its `.meta` | `AvatarAsset` (§6) |
| ✔ Extract fills the root deltas T-pose-relative; a pose with no root keeps their identity | the §7 carrier |
| ✔ `HasTranslationDoF` routes the hips translation to the skeleton; the default routes it to the root | the §7 channel split |
| ✔ A root-motion walk moves the object and leaves the hips bone still — and off, still slides | the §7 fix, and the opt-out |
| ✔ A script's `OnAnimatorMove` owns the delta; without one the animator moves its object | Unity's dispatch rule (§7) |
| ✔ The body-facing turn lands on the object's facing | the §7 rotation channel |
| ✔ `OnAnimatorIK` fires per layer and the goal/hint API round-trips and clamps | the §8 hook shape (§7) |
| ✔ A weighted goal pulls its limb to its world target; half weight lands halfway between clip and goal | the §8 two-bone pass |
| ✔ The solver keeps the bones' lengths on the way and stretches only within the budget | `TwoBoneIK` (§8) |
| ✔ The twist split reads a quarter turn as a signed roll, composes back to its input, and keeps the aim out | `TwistDistribution` (§8) |
| ✔ The twist fields hand the limb roll down the bones exactly | twist distribution on the rig (§8) |
| ✔ A planted foot holds its ground point while the pelvis drops to the terrain; unplanted, the clip drives it | foot planting (§8) |
| ✔ `FeetSpacing` separates the feet along the pelvis | the §8 field, live |
| ✔ Motion warping lands the root exactly on its target as the window closes | the §8 overlay |
| ✔ An imported Mixamo-style rig comes back with its mapping proposed — rows named by node path — and building | import auto-mapping (§6) |
| ✔ Gibberish joint names propose nothing to map, and the proposal says so by failing the rules | the honest partial (§6) |
| ✔ The mapping editor assigns, clears, auto-maps, validates, saves and reads back | `AvatarMappingEditor` (§6) |

## 11. Where the code lives

`✔` means it exists; `…` means it is the next increments' work.

| Piece | File |
| :--- | :--- |
| ✔ `HumanBodyBones` — Mecanim's enum, pinned order | `src/Overcore/Animation/HumanBodyBones.cs` |
| ✔ `HumanTrait` — bone/muscle names, DoF layout, limits, parents | `src/Overcore/Animation/HumanTrait.cs` |
| ✔ `HumanDescription`, `HumanBone`, `HumanLimit`, `SkeletonBone` | `src/Overcore/Animation/HumanDescription.cs` |
| ✔ `Avatar.BuildHumanAvatar` and its validation | `src/Overcore/Animation/Avatar.cs` |
| ✔ `HumanPose` — the 55-value frame | `src/Overcore/Animation/HumanPose.cs` |
| ✔ `MuscleAxes` — the T-pose frame derivation | `src/Overcore/Animation/MuscleAxes.cs` |
| ✔ `MuscleSpace` — extract/apply and the round trip | `src/Overcore/Animation/MuscleSpace.cs` |
| ✔ `Retargeter` — clip → clip through muscle space | `src/Overcore/Animation/Retargeter.cs` |
| ✔ `AvatarMask` — human-bone layer gates | `src/Overcore/Animation/AvatarMask.cs`, `AnimatorController.cs`, `Animator.cs` |
| ✔ `AvatarAsset` — `.avatar` YAML and `.meta` | `src/Overcore/Animation/AvatarAsset.cs`, `src/Overcore/Scenes/QuaternionYamlTypeConverter.cs` |
| ✔ `HumanoidAutoMapper` — the name heuristics | `src/Overcore/Animation/HumanoidAutoMapper.cs` |
| ✔ Root motion — the delta channel, `OnAnimatorMove`, the IK goal API | `src/Overcore/Animation/Animator.cs`, `AvatarIK.cs`, `src/Overcore/Scripting/Script.cs` |
| ✔ Import auto-mapping wired into the importer, and the inspector's mapping editor | `src/Overcore/Rendering/ModelImporter.cs`, `src/OvercoreEditor/Inspector/AvatarMappingEditor.cs`, `AvatarMappingInspector.cs` |
| ✔ IK solvers, foot planting, motion warping, twist distribution | `src/Overcore/Animation/TwoBoneIK.cs`, `TwistDistribution.cs`, `Animator.cs` |
| ✔ The `.controller`, `.anim` and `.skeletons.yaml` files | `src/Overcore/Animation/AnimationClipAsset.cs`, `AnimatorControllerAsset.cs`, `SkeletonAsset.cs`, `SkeletonData.cs`, `src/Overcore/Rendering/ModelImporter.cs` (`WriteAssets`) |
| ✔ Scene-side asset links — clips/controllers/avatars by guid, skeleton bones by object id | `src/Overcore/Scenes/ObjectReferenceResolver.cs`, `SceneLoader.cs`, `ComponentDeserializer.cs` |
| ✔ Morph targets and blend shapes — data, weights, animation, the CPU seam | `src/Overcore/Rendering/MorphTarget.cs`, `BlendShapes.cs`, `src/Overcore/Components/SkinnedMesh.cs`, `src/Overcore/Animation/AnimationPose.cs` |
| ✔ Veldrid GPU skinning — the palette texture and the skinned scene/shadow/outline stages | `src/Overcore/Rendering/VeldridSkinShaders.cs`, `VeldridMeshRendererData.cs`, `SceneRenderer.cs`, `VeldridShadowRenderer.cs` |
| ✔ The OpenGL blend-shape buffer update and the morph-only pass split | `src/Overcore/Rendering/OpenTK/OpenGLMeshRendererData.cs`, `OpenGLSceneRenderer.cs`, `OpenGLShadowRenderer.cs` |
| ✔ Tables, validation, limits, parents | `tests/Overcore.Tests/Animation/HumanTraitTests.cs`, `AvatarTests.cs` |
| ✔ Axes, the round trip, clamping, the gimbal | `tests/Overcore.Tests/Animation/MuscleAxesTests.cs`, `MuscleSpaceTests.cs`, `HumanoidFixtures.cs` |
| ✔ Retargeting, masks, auto-mapping, `.avatar` round-trip | `tests/Overcore.Tests/Animation/RetargeterTests.cs`, `AvatarMaskTests.cs`, `AnimatorMaskTests.cs`, `HumanoidAutoMapperTests.cs`, `AvatarAssetTests.cs` |
| ✔ Root motion and the delta channel | `tests/Overcore.Tests/Animation/RootMotionTests.cs`, `MuscleSpaceTests.cs` |
| ✔ The IK pass: goals, planting, twist, spacing, warping | `tests/Overcore.Tests/Animation/IKTests.cs`, `TwoBoneIKTests.cs`, `TwistDistributionTests.cs` |
| ✔ Import auto-mapping and the mapping editor | `tests/Overcore.Tests/Rendering/ModelImporterHumanoidTests.cs`, `tests/OvercoreEditor.Tests/Editor/AvatarMappingEditorTests.cs` |
| ✔ The Veldrid skinning shader/packing contract | `tests/Overcore.Tests/Rendering/VeldridSkinningShaderTests.cs` |
| ✔ The OpenGL blend-shape buffer contract | `tests/Overcore.Tests/Rendering/OpenGLMorphSourceTests.cs` |
| ✔ The `.anim`/`.controller` files: round-trips and the documented shape | `tests/Overcore.Tests/Animation/AnimationAssetTests.cs` |
| ✔ The skeletons export, path binding, and re-import keeping guids | `tests/Overcore.Tests/Animation/SkeletonAssetTests.cs`, `tests/Overcore.Tests/Rendering/ModelImporterAssetTests.cs` |
| ✔ The scene-side links: round-trips by guid and object id, guids kept on re-save, missing files | `tests/Overcore.Tests/Scenes/AnimationAssetReferenceTests.cs` |
| ✔ Blend shapes: the deformation math, the pose channel, the import | `tests/Overcore.Tests/Rendering/BlendShapeTests.cs`, `tests/Overcore.Tests/Animation/BlendShapeAnimationTests.cs`, `tests/Overcore.Tests/Rendering/ModelImporterMorphTests.cs` |
