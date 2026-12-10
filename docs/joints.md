# Joints: constraining two bodies together

Overcore's joint layer is Unity's `Joint` family, reimplemented on the BepuPhysics v2 constraint solver that the
engine already references. A joint is a **component** on a `GameObject` that also carries a `RigidBody`; it ties
that body to another body (or to a fixed point in the world) and lets the solver enforce the relationship every
fixed step. This document is the contract — the semantics the code and tests follow, the Unity property each field
answers to, and the gaps that are honestly left open.

The four components shipped here are Unity's `FixedJoint`, `HingeJoint`, `SpringJoint` and `CharacterJoint`.
`ConfigurableJoint` (per-axis motion/lock/limit/drive) is contracted in §8 as the next increment; the base it builds
on is already in place.

## 1. The `Joint` base

Every joint inherits `Joint : Script`. It ticks in `FixedUpdate` (before the step is simulated) and reads the
solver's accumulated impulses after the step. The shared fields are Unity's `Joint` base, value for value where the
solver allows it:

| Overcore property | Unity | Meaning |
| :--- | :--- | :--- |
| `ConnectedBody` | `connectedBody` | The `RigidBody` to constrain to. `null` anchors to the world. A **static** body is treated as a world anchor that follows the body's transform; a dynamic or kinematic body is a true two-body constraint. |
| `Anchor` | `anchor` | The attachment point in the joint object's local space (scaled by its transform). |
| `AutoConfigureConnectedAnchor` | `autoConfigureConnectedAnchor` | When true, the connected anchor is computed from the current relative pose on first attach, then the flag is cleared — Unity's behaviour. |
| `ConnectedAnchor` | `connectedAnchor` | The attachment point in the connected body's local space, or in world space when `ConnectedBody` is `null`. |
| `EnableCollision` | `enableCollision` | When false (the default, as in Unity), contacts between the two connected colliders are suppressed. |
| `BreakForce` | `breakForce` | Linear force, in newtons, above which the joint breaks. `+∞` (the default) never breaks. |
| `BreakTorque` | `breakTorque` | Angular force, in newton-metres, above which the joint breaks. `+∞` never breaks. |
| `MassScale` / `ConnectedMassScale` | `massScale` / `connectedMassScale` | Accepted and serialized; **not yet applied** to the solver (§7). |
| `CurrentForce` / `CurrentTorque` | `currentForce` / `currentTorque` | The linear/angular force the solver applied last step, read from the constraint's accumulated impulse divided by the step. Script-readable. |
| `IsBroken` | — | True once the joint has broken. A broken joint stays inert until its component is destroyed and recreated. |

`OnJointBreak(float breakForce)` is a new `Script` message, dispatched to every active script on the joint's own
`GameObject` the step the joint breaks — the same dispatch shape as `OnCollisionEnter`. It fires once.

### 1.1 Anchors and the body frame

A `RigidBody`'s solver body sits at the collider's centre of mass, which can differ from the object's transform
origin (`RigidBody._bodyOffset`). The joint therefore computes its attachment in **body-local** space from the
world anchor, not from the transform origin:

```
worldAnchorA = joint.Transform.TransformPoint(Anchor)
localOffsetA = Transform(worldAnchorA - bodyPoseA.Position, Conjugate(bodyPoseA.Orientation))
```

and likewise for the connected side. This is what makes a joint on an off-centre collider attach where the author
put the anchor rather than at the centre of mass.

### 1.2 World and static anchors: the proxy body

Bepu's two-body constraints need two `BodyHandle`s. A `null` or static connected body has no dynamic handle, so the
joint creates one invisible **kinematic proxy body** (zero inverse mass, no collider shape) at the connected anchor
and constrains against it. A proxy for a static body is re-posed from that body's transform every fixed step, so
dragging a static anchor drags the joint — a small improvement on Unity, where a moved static body does not pull its
joints. A proxy for a `null` anchor stays fixed in the world. The proxy is removed when the joint detaches.

### 1.3 Attach, rebuild, and the geometry/dynamics split

A joint attaches lazily on its first `FixedUpdate`, by which time every `RigidBody.Start` has run and bodies exist.
It distinguishes two kinds of change:

- **Geometry** — `Anchor`, `ConnectedAnchor`, `ConnectedBody`, the joint's axis, and the body handles. A change here
  (or a `RigidBody.Rebuild` that swaps a handle) recomputes the attachment from the current poses and rebuilds every
  constraint.
- **Dynamics** — motor targets, spring targets, limit values, and the `UseMotor`/`UseSpring`/`UseLimits` toggles. A
  change here rebuilds the constraints **reusing the stored geometry**, so a hinge's zero-angle reference and a
  spring's rest length survive a motor edit instead of re-centring on the current pose.

Rebuilding reuses geometry but resets the solver's warm-starting for that constraint; Unity applies descriptions in
place. The behaviour is equivalent for correctness and slightly less efficient for a value that changes every step
(§7). A joint whose own `RigidBody` is missing or static logs once and stays inert — Unity's "joint requires a
Rigidbody" rule.

## 2. The Unity → Bepu mapping

BepuPhysics 2.4.0 ships every constraint this layer needs. The mapping is exact, not approximate:

| Unity component | Bepu constraints | Notes |
| :--- | :--- | :--- |
| `FixedJoint` | `Weld` | Locks the full relative pose at attach. `Weld.LocalOffset = Transform(posB - posA, Conjugate(rotA))`, `Weld.LocalOrientation = Conjugate(rotA) * rotB`. |
| `HingeJoint` | `Hinge` + optional `TwistLimit` + `TwistServo`/`TwistMotor` | `Hinge` is a ball socket plus a one-DOF angular constraint. Limits, spring and motor are separate twist constraints around the same axis. |
| `SpringJoint` | `DistanceServo` + optional `DistanceLimit` | The servo holds the rest length; the limit clamps `MinDistance`/`MaxDistance`. |
| `CharacterJoint` | `BallSocket` + `SwingLimit` + `TwistLimit` | Bepu's own ragdoll recipe. The swing cone is symmetric (§7). |
| `ConfigurableJoint` | per-axis `LinearAxisLimit`/`LinearAxisServo`/`LinearAxisMotor` + `TwistLimit` + `SwingLimit` + `AngularServo` | Each linear axis is locked/limited/free with its own drive; angular X is twist, Y/Z collapse to one cone, and the slerp drive is an orientation servo (§8). |
| `connectedBody == null` / static | kinematic proxy + the same two-body constraints | §1.2. |
| `enableCollision == false` | a blocked collider pair in `PhysicsContactPolicy.ContactsAllowed` (`PhysicsSystem` forwards) | §5. |
| `breakForce` / `breakTorque` | per-DOF accumulated impulse, split linear/angular, divided by the step | §4. |

### 2.1 Quaternion conventions

Bepu's `QuaternionWide.Concatenate(a, b)` applies `a` then `b`, which is System.Numerics `b * a`. The layer is pinned
to that: a world basis is `bodyRotation * localBasis`, a local basis is `Conjugate(bodyRotation) * worldBasis`, and
the weld's relative orientation is `Conjugate(rotA) * rotB`. Twist bases use **Z as the twist axis** (Bepu's
convention: X = 0°, Y = 90°). Both sides are built from one shared world basis at attach, so the measured twist angle
is zero at rest and grows with the right-hand rule around the axis — which is the sign Unity's `HingeJoint.angle`
reports.

## 3. The components

### 3.1 `FixedJoint`

A `Weld`. No extra fields. The relative position and orientation at attach are held rigidly (a 30 Hz critically
damped spring, §6). Break forces apply to the weld's linear (offset) and angular (orientation) impulses separately.

### 3.2 `HingeJoint`

A `Hinge` around `Axis` (local space, default `(0, 1, 0)` — a door's vertical hinge). Unity's nested `motor`,
`limits` and `spring` structs are flattened into serialized primitives (the generic serializer and both inspectors
read primitives, enums and `Vector3`, not nested objects), and the Unity-shaped aggregates are available to scripts
as `[HideInInspector]` conveniences over the same fields:

| Flat property | Unity path | Unit |
| :--- | :--- | :--- |
| `UseMotor`, `MotorTargetVelocity`, `MotorForce`, `MotorFreeSpin` | `motor.*` | deg/s, N·m |
| `UseLimits`, `LimitsMin`, `LimitsMax`, `LimitsBounciness`, `LimitsContactDistance` | `limits.*` | degrees |
| `UseSpring`, `SpringTargetPosition`, `SpringStrength`, `SpringDamper` | `spring.*` | degrees, N·m/rad, N·m·s/rad |
| `Angle` (read-only) | `angle` | degrees, from the current twist |
| `Velocity` (read-only) | `velocity` | deg/s, the angular velocity projected on the axis |

`UseSpring` takes precedence over `UseMotor` when both are on (Unity's rule). Limits apply whenever `UseLimits` is
set, alongside either. `MotorFreeSpin` is accepted and approximated by motor softness (§7).

### 3.3 `SpringJoint`

A `DistanceServo` holding the rest length (the anchor distance at attach) with `Spring` (N/m) and `Damper`
(N·s/m), plus a `DistanceLimit` when `MinDistance`/`MaxDistance` are set. Unity's raw coefficients are converted to
Bepu's physically meaningful `SpringSettings` through the pair's reduced mass `m = 1/(invMassA + invMassB)`:

```
frequency    = sqrt(Spring / m) / (2π)
dampingRatio = Damper / (2 * sqrt(Spring * m))
```

A world/static anchor has zero inverse mass, so `m` is the moving body's mass. `Tolerance` is accepted and used as
the servo's base speed deadband (§7).

### 3.4 `CharacterJoint`

A `BallSocket` at the anchor, a `SwingLimit` cone around `Axis` (the bone/twist axis, local, default `(1, 0, 0)`),
and a `TwistLimit` around the same axis. Unity's `lowTwistLimit`/`highTwistLimit` map to the twist range;
`swing1Limit`/`swing2Limit` collapse to one symmetric cone of `max(swing1, swing2)` (§7). `EnableProjection` is
accepted; Bepu's solver does not need Unity's projection hack, so it is a no-op (§7).

### 3.5 `ConfigurableJoint`

Per-axis motion in the object's own local frame (X is the primary/twist axis, Y and Z the swing axes). Each of
`XMotion`/`YMotion`/`ZMotion` is `Free`, `Limited` or `Locked`:

- **Locked** → a `LinearAxisLimit` with `MinimumOffset = MaximumOffset = 0`.
- **Limited** → a `LinearAxisLimit` clamped to `±LinearLimitDistance`.
- **Free** → no limit constraint.

A linear axis with a drive adds a `LinearAxisServo` (position spring > 0) toward `TargetPosition` on that axis, or a
`LinearAxisMotor` (no spring, nonzero `TargetVelocity`) toward the target speed. The spring/damper convert through the
pair's reduced mass exactly as `SpringJoint` (§3.3); a drive's `MaximumForce` of 0 means unlimited.

Angular X is the twist: `Locked` → a zero-range `TwistLimit`, `Limited` → a `TwistLimit` over
`[LowAngularXLimit, HighAngularXLimit]`. Angular Y/Z collapse to one symmetric `SwingLimit` cone of
`max(AngularYLimit, AngularZLimit)` (a `Locked` axis contributes 0°, `Free` contributes 180°). The slerp drive
(`SlerpDriveSpring` > 0) is an `AngularServo` toward `TargetRotation`, its spring converted through an isotropic
effective angular inertia (§7).

Unity's nested `xDrive`/`yDrive`/`zDrive`/`slerpDrive` structs are flattened into serialized primitives
(`XDriveSpring`/`XDriveDamper`/`XDriveMaximumForce`, …), with the Unity-shaped `JointDrive` aggregates and a
`TargetRotationQuaternion` convenience available to scripts as `[HideInInspector]` properties over the same fields.
`TargetRotation` serializes as Euler degrees (YXZ) so the generic serializer and both inspectors read it.

## 4. Break forces

After each step the joint enumerates every constraint's accumulated impulse (`Solver.EnumerateAccumulatedImpulses`)
and splits it by degree of freedom, knowing each constraint's layout:

| Constraint | Linear DOFs | Angular DOFs |
| :--- | :--- | :--- |
| `Weld` | offset (3) | orientation (3) |
| `Hinge` | ball socket (3) | hinge (2) |
| `BallSocket` | 3 | — |
| `DistanceServo` / `DistanceLimit` | 1 | — |
| `LinearAxisLimit` / `LinearAxisServo` / `LinearAxisMotor` | 1 | — |
| `TwistLimit` / `TwistServo` / `TwistMotor` / `SwingLimit` | — | 1 |
| `AngularServo` | — | orientation (3) |

`CurrentForce = |linear impulse| / dt`, `CurrentTorque = |angular impulse| / dt`. If either exceeds its threshold the
joint removes its constraints, marks `IsBroken`, and fires `OnJointBreak` once with the larger magnitude. Because the
split is per-DOF, a hinge can break in shear (`BreakForce`) without breaking in twist (`BreakTorque`), exactly as
Unity distinguishes them.

## 5. Collision filtering

`EnableCollision == false` registers the pair of connected colliders in a `PhysicsSystem` blocked-pair set, checked
in `ContactsAllowed` alongside the trigger and layer rules. The pair is keyed the same way collision events are
(`PairKey(Collider, Collider)`), so it suppresses both the solver contact and the reported event. It is unregistered
when the joint detaches, breaks, or is disabled. A joint with no connected collider (a world anchor) has nothing to
suppress.

## 6. Spring stiffness

Rigid constraint parts (weld, hinge ball socket, ball socket, limits) use a 30 Hz critically damped spring
(`SpringSettings(30, 1)`) — the same frequency the engine's contacts use, stable at the scene's 60 Hz / 1-substep
solver. Raising solver substeps is the lever for stiffer joints at high mass ratios (§7); the layer does not change
the scene's solver settings, so existing physics behaviour and its pinned tests are untouched.

## 7. Honest gaps — what this is not yet

- **`ConfigurableJoint`'s angular Y/Z share one cone.** Unity's `angularYLimit`/`angularZLimit` are two independent
  swing planes; Bepu's `SwingLimit` is a single cone, so the layer uses `max` of the two (and a `Locked` axis closes
  the cone to 0°). Independent per-plane swing limits would need two `AngularAxisServo`/limit pairs and are not here.
- **The slerp drive uses an isotropic inertia.** `AngularServo`'s spring is converted through the mean of the pair's
  inverse-inertia diagonals, not the full tensor, so a strongly anisotropic body's orientation drive is approximate.
  The drive still servos to `TargetRotation`; only its stiffness feel differs from Unity's per-axis tuning.
- **`ConfigurableJoint` drives are position/velocity, not Unity's full `JointDrive` mode.** Unity's
  `JointDriveMode` (position-only vs position-and-velocity) and `ConfigurableJoint.slerpDrive`'s separate
  `targetAngularVelocity` are not reproduced; a drive is a position servo when its spring is set, else a velocity
  motor on the linear axes.
- **`MassScale`/`ConnectedMassScale` are accepted, not applied.** Bepu's constraint descriptions take no per-constraint
  mass scale; emulating it means scaling effective inertia inside the solver, which is not exposed. The fields
  round-trip so a scene written for Unity keeps them, but they do not change the solve yet.
- **The swing cone is symmetric.** Unity's `swing1Limit`/`swing2Limit` are two asymmetric plane limits; Bepu's
  `SwingLimit` is one cone. The layer uses `max(swing1, swing2)`. `CharacterJoint.swingAxis` is subsumed by the cone
  around `Axis` and is not a separate field.
- **`MotorFreeSpin` is approximate.** Unity's free spin only accelerates, never brakes; Bepu's `TwistMotor` is
  two-sided. Free spin is mapped to a softer motor rather than a true one-sided drive.
- **`LimitsBounciness`/`LimitsContactDistance` are approximate.** Unity's limit bounciness is a restitution
  coefficient; Bepu's `TwistLimit` is a one-sided spring, so bounciness maps to the spring's damping ratio
  (0 → a heavily overdamped dead stop that settles at the bound, 1 → undamped). A one-sided limit goes slack once the
  swing is back inside the range, so the dead stop is overdamped to keep the push-back from coasting on a frictionless
  hinge. `contactDistance` is accepted but not reproduced.
- **`EnableProjection` is a no-op.** Bepu's substepped solver does not need Unity's positional projection to stay
  stable; the field is kept for API fidelity.
- **Dynamics edits rebuild, not apply-in-place.** A motor/spring target change rebuilds the constraint reusing
  geometry, resetting warm-starting. Correct, but a value driven every frame pays a rebuild each step; applying
  descriptions in place is a later optimisation.
- **No solver substepping change.** Joints run at the scene's existing 8-iteration / 1-substep solver. Substepping is
  the stability lever for long chains and high mass ratios and belongs with a `PhysicsSystem` solver-settings
  increment, not here.
- **`SpringJoint.Tolerance` is a deadband, not Unity's exact rest-length error.** It is mapped to the servo's base
  speed; the precise Unity semantics around min/max rest length are not reproduced.
- **The shaders of this layer are the solver itself.** The constraint math is Bepu's, pinned by its own tests; what
  Overcore's tests pin is the mapping, the anchor/body-frame math, the break split, serialization, and the lifecycle
  (§9). A green run proves the wiring and the deterministic solve, not a picture — joints have no picture.

## 8. `ConfigurableJoint`

`ConfigurableJoint` composes the base's per-axis constraints into Unity's configurable joint (§3.5). It reuses the
same anchor/proxy/break/collision machinery as every other joint, so a world anchor, a static connected body, break
forces and `EnableCollision` all behave identically. The geometry it caches at attach is the joint frame (the object's
local X/Y/Z axes expressed in each body's frame), the attach-time relative rotation for the slerp drive, and the
pair's reduced mass and mean inverse inertia for the drive conversions; every motion/limit/drive field is a dynamics
property, so editing one rebuilds the constraints without re-deriving the frame.

The remaining work around it is presentation, not physics: inspector gizmos that draw the joint frame and its limits,
and a demo scene (door + chain + ragdoll + suspension) that exercises the whole family on screen.

## 9. Ragdolls

`RagdollBuilder` turns a bone hierarchy into a ragdoll: a `RigidBody` and a capsule collider per bone, and a
`CharacterJoint` between each bone and its nearest ancestor bone, with the twist axis along the bone direction. It
has two entry points:

- **`Create(root, options)`** is hierarchy-driven: the root and every `Transform` descendant become a bone, with
  uniform swing/twist limits from `Options`. It works on any skeleton the glTF importer produces.
- **`CreateFromAvatar(root, avatar, options)`** is mapping-driven: it builds only the avatar's mapped *major* bones
  (trunk, head, arms, legs — fingers, toes, eyes and jaw stay on the animation hierarchy) and reads each joint's
  limits from the avatar's muscle ranges. Muscle units are quarter-turns, so a range end of `1` becomes 90°: the
  swing DoFs feed a symmetric cone (the widest swing range) and the twist DoF feeds the low/high twist bounds. A bone
  with no muscle of a kind falls back to `Options`. The connected body is the nearest mapped ancestor, so unmapped
  intermediate bones are bridged.

Both editors expose **"Create Ragdoll from Avatar"** on the hierarchy's context menu, wrapping `CreateFromAvatar` in
one undoable step that records exactly the components the builder added:

- The Photino/Blazor front end sends a `CreateRagdollCommand` through the session host (`EditorHostService.CreateRagdoll`),
  which finds the selection's `Animator.Avatar` and runs on the render thread.
- The ImGui front end runs its own `CreateRagdollCommand` through `Editor.History`, gated on the selection having an
  `Animator` with a human `Avatar`.

Bones that already carry a `RigidBody` are left alone, so running the command twice adds nothing the second time.

## 10. What the tests pin

Everything here is a deterministic function of the inputs on a given runtime, so the tests are exact rather than
approximate, in `tests/Overcore.Tests/World/JointTests.cs`:

| Test | Pins |
| :--- | :--- |
| ✔ A weld holds two bodies rigid under gravity | the relative pose does not drift |
| ✔ A hinge swings to a pinned angle under gravity | the axis, the anchor body-frame math, the angle readout |
| ✔ A hinge motor reaches its target velocity | deg/s → rad/s, the motor constraint |
| ✔ Hinge limits clamp the swing | the twist limit range and sign |
| ✔ A spring holds its rest length and damps | the reduced-mass frequency/damping conversion |
| ✔ A distance limit clamps the spring | `MinDistance`/`MaxDistance` |
| ✔ A character joint clamps swing and twist | the cone and twist range |
| ✔ A world anchor holds a body at a fixed point | the kinematic proxy |
| ✔ `EnableCollision = false` suppresses the pair | the blocked-pair filter |
| ✔ `BreakForce` fires `OnJointBreak` once and detaches | the per-DOF split and lifecycle |
| ✔ A joint survives a `RigidBody.Rebuild` | handle-change reattach |
| ✔ Joint properties round-trip through YAML | serialization, the connected-body reference |
| ✔ A ragdoll builds bodies and joints per bone | `RagdollBuilder` |
| ✔ A fully locked configurable joint holds a body like a weld | all six DOFs constrained |
| ✔ A configurable joint's free axis falls while locked axes hold | per-axis motion |
| ✔ A configurable joint's limited axis clamps the fall | `LinearLimitDistance` |
| ✔ A configurable joint's linear drive reaches its target offset | the `LinearAxisServo` + reduced-mass conversion |
| ✔ Configurable joint properties round-trip through YAML | the motions, limits, drives and enums |
| ✔ `CreateFromAvatar` builds major bones and reads limits from muscle ranges | the avatar-driven builder, muscle units → degrees |
| ✔ The demo scene builds all four exhibits | `JointDemoScene`'s door, chain, ragdoll and suspension |
| ✔ The demo suspension holds its weight above the floor | the spring's rest length plus the weight stretch |

**Verification status.** The full suite compiles and passes in CI (`Build & test`, .NET 11): all 21 joint facts are
green alongside the rest of the engine's tests. The first CI run surfaced five real defects that source-only checks
could not catch, now fixed and pinned by the tests:

- A joint whose body was rebuilt kept pointing at the constraints Bepu had dropped with the old body (a rebuilt body
  can reuse the same handle value, so the geometry hash alone did not notice). The joint now re-attaches when any of
  its constraints disappears.
- The configurable linear drive had its target sign inverted: Bepu's `LinearAxisServo`/`LinearAxisMotor` drive the
  connected anchor (B) relative to this body (A), while Unity's `targetPosition`/`targetVelocity` are this body
  relative to the connected anchor, so the targets are negated.
- The hinge `Angle` readout used Bepu's B-relative-to-A twist sign, the opposite of the right-hand sense its
  `Velocity` readout already used; it is now negated to match Unity.
- A hinge limit left a small rebound velocity that coasted forever on the frictionless hinge (the swing drifted back
  off the bound). The dead stop (`bounciness` 0) is now heavily overdamped so the push-back is gentle and the swing
  settles at the bound.
- The ragdoll test set a bone's world position before its parent; the `Transform.Parent` setter preserves local
  position, so the bones started 2.3 apart. The test now parents first.

What was verified by reading the package's own source at the `v2.4.0` tag remains true: every Bepu API used, the
quaternion conventions (the weld's relative orientation, the hinge's shared world basis, the zero rest angle, the
signed twist), and the muscle-unit → degree conversion (a quarter-turn per unit, against the animation layer's
`MuscleSpace.QuarterTurn`). The gizmos and the demo scene parse clean and reuse the existing debug-renderer and scene
APIs; the demo's spring equilibrium is pinned by a test, but the gizmo picture and the demo's on-screen layout still
need a graphics run to confirm.

## 11. Where the code lives

| Piece | File |
| :--- | :--- |
| The base: anchors, configuration, lifecycle, break dispatch | `src/Overcore/Physics/Joint.cs` |
| The solver handles, constraint list and world-anchor proxy | `src/Overcore/Physics/JointSolverBinding.cs` |
| Force/torque from the solver's accumulated impulses | `src/Overcore/Physics/JointBreakMonitor.cs` |
| The collision pair suppressed by `EnableCollision` | `src/Overcore/Physics/JointCollisionFilter.cs` |
| Axis, basis and twist math shared by the joint types | `src/Overcore/Physics/JointGeometry.cs` |
| `FixedJoint` | `src/Overcore/Physics/FixedJoint.cs` |
| `HingeJoint` | `src/Overcore/Physics/HingeJoint.cs` |
| `SpringJoint` | `src/Overcore/Physics/SpringJoint.cs` |
| `CharacterJoint` | `src/Overcore/Physics/CharacterJoint.cs` |
| `ConfigurableJoint` | `src/Overcore/Physics/ConfigurableJoint.cs` |
| Unity-shaped aggregates (`JointDrive`, motions) | `src/Overcore/Physics/JointTypes.cs` |
| The ragdoll builder (`Create`, `CreateFromAvatar`) | `src/Overcore/Physics/RagdollBuilder.cs` |
| The post-step hook, and the tick the joints run in | `src/Overcore/Physics/PhysicsSystem.cs` |
| Blocked collision pairs and contact filtering | `src/Overcore/Physics/PhysicsContactPolicy.cs` |
| `OnJointBreak` message | `src/Overcore/Scripting/Script.cs` |
| Add Component entries | `src/Overcore/Components/ComponentCatalog.cs` |
| Load factories | `src/Overcore/Scenes/ComponentDeserializer.cs` |
| Ragdoll command (session) | `src/OvercoreEditorSession/Host/Commands/RagdollCommands.cs` |
| Ragdoll command (ImGui) | `src/OvercoreEditor/Undo/Commands/CreateRagdollCommand.cs` |
| Ragdoll menu + host wrapper (Photino) | `src/OvercoreEditorPhotino/Components/HierarchyPanel.razor(.cs)`, `Services/EditorHostService.Editing.cs` |
| Ragdoll menu (ImGui) | `src/OvercoreEditor/Scenes/HierarchyPanel.cs` |
| Joint gizmos (both editors) | `src/Overcore/Rendering/OpenTK/OpenGLGizmoRenderer.cs` |
| The demo scene builder | `src/Overcore/Physics/JointDemoScene.cs` |
| Demo loading (ImGui) | `src/OvercoreEditor/Scenes/SceneOperations.cs`, `Core/MenuBar.cs` |
| Demo loading (Photino) | `src/OvercoreEditorSession/Engine/EditorSceneRequest.cs`, `Engine/EditorSession.cs`, `src/OvercoreEditorPhotino/Services/EditorHostService.ProjectFiles.cs`, `Pages/Launcher.razor(.cs)` |

## 12. Editor gizmos

Both editors draw through the same `OpenGLGizmoRenderer`, so a joint's gizmo appears in either when its object is
selected — the way Unity shows joint gizmos on selection. The drawing reads the authored `Anchor`/`Axis` fields, so it
is correct in edit mode before the solver has attached anything, and a broken joint draws red:

| Joint | Gizmo |
| :--- | :--- |
| every joint | a marker at the anchor, and a link to the connected anchor (a coil for a spring) |
| `HingeJoint` | the axis arrow, a circle in the swing plane, and a limit arc when `UseLimits` |
| `CharacterJoint` | the axis arrow and a cone of `max(swing1, swing2)` |
| `ConfigurableJoint` | the primary (local X) axis arrow and the Y/Z swing cone |
| `SpringJoint` | a zigzag coil between the anchors |
| `FixedJoint` | the anchor markers and link only |

The gizmo is lines, circles and cones through the existing debug renderer — no new shader or render pass. It is
presentation only: nothing here feeds back into the solve.

## 13. The demo scene

`JointDemoScene.Create` builds a showcase over a static floor, with a camera and a sun:

- **Door** — a `HingeJoint` on a vertical axis at the door's edge, motor-driven open against ±90° limits.
- **Chain** — five links hung from a world anchor, each tied to the one above by a `CharacterJoint`.
- **Ragdoll** — a `RagdollBuilder.Create` skeleton (trunk, head, two arms, two two-segment legs) dropped above the floor.
- **Suspension** — a weight bobbing on a `SpringJoint` from a world anchor, settling at rest length plus `mg/k`.

It is pure scene data — colliders, bodies and joints, no simulation started — so it is buildable and testable without a
graphics context. Passing an `IResourceManager` gives the box exhibits a white material and a cube mesh; with none the
scene is physics-only. Box exhibits use the engine's usual pairing (`Transform.Scale` carries the size, a unit
`BoxCollider`, a unit-cube visual) so collider, inertia and drawn shape agree; the ragdoll is capsule physics without a
mesh, since the engine has no built-in capsule mesh.

Both editors can open it:

- **ImGui** — *File → Load Joints Demo* (`SceneOperations.LoadJointDemo`), which opens it as a fresh untitled scene the
  same way a scene file opens.
- **Photino** — the launcher's *"Skip: joints demo"* link (`EditorSceneRequest.JointsDemo`), which starts a session on it.

In either, the scene sits still while editing and simulates when Play is pressed.
