# AI: BehaviorTree, Blackboard & Perception

> **Status: runtime implemented.** `AIController` and `AIPerception` components, the
> `BehaviorTree`/`Blackboard` runtime, `.behavior` YAML assets, and the Lootopia bot behavior
> built on them. There is no editor graph yet — trees are authored as YAML or in C# (§7).

Overcore had the legs of game AI and not the brain: `NavMeshSurface` bakes a navmesh and
`NavMeshAgent` steers along it, but nothing decided *where to go, when to aim, or what it could
see*. This layer is that missing half — Unreal's `AIController` + `BehaviorTree` + `Blackboard` +
`AIPerception` (Unity has the agent but no built-in tree or perception), reimplemented clean-room
as deterministic data: a tree is YAML plus a tick, so it tests headless like the physics and
navigation layers do.

## 1. The mapping

| Unreal | Overcore |
| :--- | :--- |
| `AAIController` | `AIController` script — owns the tree instance, resolves agent/perception, ticks in `Update` |
| `UBehaviorTree` asset | `BehaviorTree` (code or `.behavior` YAML via `BehaviorTreeAsset`) |
| `UBTNode` / composite | `BTNode` / `BTComposite` (`BTSequence`, `BTSelector`) |
| `UBTTaskNode` | `BTTask` (`WaitTask`, `MoveToTask`, `SetBoolTask`, `SetFloatTask`, `SetIntTask`, `CustomTask`) |
| `UBTDecorator` | `BTDecorator` (`BlackboardBoolDecorator`, `BlackboardCompareDecorator`, `InRangeDecorator`, `CooldownDecorator`; `Invert`/`AbortRunning` on the base) |
| `UBTService` | `BTService` (`MoveTargetService`, `CustomService`) |
| `UBlackboardComponent` + asset keys | `Blackboard` + `BlackboardEntryDefinition` schema on the tree |
| `UAIPerceptionComponent` (sight sense) | `AIPerception` sight sense + `ReportStimulus` for other senses |
| `ABT` pawn driven by controller possession | plain `GameObject`: `AIController` + `NavMeshAgent` (+ optional `CharacterController`) |

Two deliberate differences, in the direction of the engine's existing habits:

- **Trees are YAML.** A `.behavior` file round-trips exactly (node types, parameters, decorators,
  services, blackboard schema, `.meta` guid) the way `.controller` files do — diffable text
  instead of a binary asset. Delegate nodes (`CustomTask`/`CustomService`) are code-built only;
  saving a tree containing one throws rather than dropping the node.
- **Clones, not shared runs.** One tree asset serves a whole squad: `CreateInstance()` clones the
  node graph per actor (fresh cursors, timers, decorator state) and seeds a fresh blackboard from
  the schema. The asset itself is never ticked. Delegates are shared by clones, so they must be
  stateless — per-actor state lives on the blackboard (the Lootopia bot's seeded dice do).

## 2. Tick semantics

```
AIController.Update(dt)
  → instance clock advances, context stamped (Elapsed, DeltaTime)
  → root.Tick:
      decorators gate entry on every tick (fail → Failure, or Abort if AbortRunning)
      composite services tick first (every tick while the composite is ticked)
      children tick in order; Sequence/Selector resume at their cursor while Running
  → a finished node resets its cursor/timers and notifies its decorators (cooldowns start here)
```

Services are where continuous work lives — tracking a moving destination, aiming, firing on a
cooldown — while tasks own discrete steps. That split is what lets one `MoveTo` chase a target a
service repositions every frame, and what the Lootopia bot uses to aim and shoot *while* it moves
(a plain sequence would make aiming wait for arrival).

`MoveToTask` drives the owner's `NavMeshAgent`: it resolves its goal from a blackboard Vector3
key or an Object key's world position, re-destinations only when the goal moved, succeeds inside
`AcceptRadius`, and fails with no agent, no goal, or a `PathInvalid` from the navmesh. The scene
steps the agent between ticks; the task only steers the plan.

## 3. The blackboard

Typed keys — Float, Int, Bool, Vector3, String, Object (a `GameObject` reference) — declared by
the tree's schema with defaults, so a fresh instance reads sane values before any script writes.
Undeclared keys can still be created by writing. Reads through the wrong typed accessor throw:
a tree and its driver script disagreeing about a key's type should fail on the first tick, not
misbehave forever. Writes raise `ValueChanged(key)` only when the value actually changes.
Key hashes are FNV-1a over UTF-8, the same family as Animator parameters — ours, not Unreal's.

Conventions drivers rely on: perception publishes `Target` (Object) and `TargetKnown` (Bool);
`AIController.SetTarget` writes the same `Target` key manually.

## 4. Perception

`AIPerception` registers target objects and scans them on `PerceptionInterval`: sensed while in
range (acquire `SightRange`, lose at `LoseSightRange` — hysteresis), inside the facing cone
(`SightHalfAngle` around the flattened forward), and visible — a `Physics.RaycastAll` from the
eye (`EyeHeight`) to the target's chest (`TargetHeight`) that only the owner and the target
themselves may block. The nearest sensed target is `CurrentTarget` (memory included: a stimulus
stays sensed for `LoseSightTime` after the last successful sense), transitions raise
`TargetPerceived`, and `CurrentTarget` is published to the owner's `AIController` blackboard.

Other senses enter through `ReportStimulus(target, sensed)` — the door a hearing sense or a
scripted reveal uses — and `LineOfSightOverride` replaces the raycast for tests or custom worlds.

## 5. Lootopia bots on this layer

`LootopiaBotController` (with `LootopiaBotController.CreateBehavior`) is `updateBots` as a tree:

- **Selector**: chase branch (decorated `TargetKnown`, abort-running) → stand-down branch.
- **Service `BotDriver`** (stateless; state on the blackboard): aiming inside 31 m with Lootopia's
  clamped aim pitch; destination = 10 m along (0.76·to-player + sine-strafe⊥) inside the 7–43 m
  band, own position outside it; fire on the seeded cooldown (1.4–3.3 s) when the cover raycast
  is clear, accuracy `clamp((32−d)/36, .12, .56)`, damage 8–15 via `LootopiaMatch.DamageLocalPlayer`.
- **`MoveTo`** chases the service's destination on the bot's `NavMeshAgent` (speed set to
  Lootopia's 3.1 m/s). With a `CharacterController` on the bot, the agent's `UpdatePosition` is
  switched off and the controller script feeds `agent.Velocity` through `SimpleMove` — pathing
  from the agent, collision/step-up from the controller.

Per frame the controller publishes `MoveSpeed`/`MoveSector`/`Aiming` to the blackboard and, if an
`Animator` is present, the `MoveX`/`MoveY`/`Aiming` parameters the locomotion rig consumes.
All of the bot's dice are one seeded LCG on the blackboard (`BotSeed`), so encounters reproduce.

Known deltas from the original, deliberately: bots path *around* buildings (navmesh) instead of
grinding into them until a sidestep fires; separation between actors is the agent's crowd
avoidance, not `separateActors`' positional push. Aim values are published, not posed — the rig
recipe in [`rigging.md`](rigging.md) §5 consumes `AimYaw`/`AimPitch` as it now consumes a
parked aim target.

## 6. `.behavior` files

```yaml
Name: PatrolBot
Blackboard:
- Key: Target
  Type: Object
- Key: TargetKnown
  Type: Bool
- Key: MoveDestination
  Type: Vector3
Root:
  Type: Selector
  Children:
  - Type: Sequence
    Decorators:
    - Type: BlackboardBool
      AbortRunning: true
      Params:
        Key: TargetKnown
        Expected: 'true'
    Services:
    - Type: MoveTarget
      Params:
        ObjectKey: Target
        VectorKey: MoveDestination
    Children:
    - Type: MoveTo
      Params:
        VectorKey: MoveDestination
        AcceptRadius: '0.5'
  - Type: Wait
    Params:
      Duration: '0.5'
```

Parameters ride as invariant-culture text so the format stays open to new fields without a
version bump per knob; unknown node/decorator/service types fail loudly on load.

## 7. Honest gaps

- **No editor graph.** Trees are YAML or C#; a visual editor would sit on the same asset type,
  the way the AnimatorController's runtime preceded its authoring.
- **No built-in hearing sense, no EQS-style query scoring.** `ReportStimulus` is the entry both
  would use; sight is the sense that ships.
- **Decorators poll.** Conditions are re-evaluated every tick their node is ticked (abort mode
  included); there is no blackboard-observer wake-up. At bot scale the poll is the cheap option,
  and `ValueChanged` exists for scripts that want push.
- **Custom nodes are code-only and must be stateless** (shared across clones — keep state on the
  blackboard). Subclassing `BTTask` etc. in game assemblies works at runtime; saving such a tree
  to `.behavior` throws until the type registers a document mapping.
- **`MoveTo` is agent-only.** No direct-steering fallback task yet; a bot without a navmesh bake
  fails its MoveTo cleanly and the selector falls through.
