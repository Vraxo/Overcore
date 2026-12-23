# Netcode: a server-authoritative simulation

> **Status: steps 1 to 3 of 7 are in.** A dedicated server simulates the Lootopia scene from player commands.
> **Nothing is sent over a network yet**: the server's only players are scripted bots or a replayed log.
> The existing WebSocket client (`docs/networking.md`) is unchanged.

## Goal

The model used by competitive shooters, and by Unity's Netcode for Entities: the server owns the world, clients
send what they want to do, predict their own player so it responds at once, and accept the server's correction.
Acceptance for the whole plan: two clients and a server at a simulated 150 ms round trip and 2% loss, where
movement responds instantly, shots land where aimed, walls block them, and a speed-hacked client is corrected.

## Plan

| # | Step | State |
| :- | :--- | :--- |
| 1 | Headless dedicated server running the engine | in |
| 2 | Fixed simulation tick, input as commands, shared movement, record/replay | in |
| 3 | World collision for Lootopia; both sides move with `CharacterController` | in |
| 4 | UDP transport, join/leave, spawning, state snapshots | next |
| 5 | Client prediction and reconciliation; interpolation of other players | |
| 6 | Lag-compensated shooting against rewound hitboxes | |
| 7 | Interest management (send each client only what is near), for 100 players | |

## What is in

```
input ──> PlayerCommand ──> CommandBuffer ──> ICommandDriven.Simulate ──> scene + physics ──> state hash
          (16 bytes)        (one per tick)    (LootopiaPawn)              (SceneManager)      (CommandLog)
```

| Type | Role |
| :--- | :--- |
| `PlayerCommand` | One tick of intent: move axes, look angles, buttons. No position. Quantized, so both ends simulate the same numbers. Decoding treats the bytes as untrusted. |
| `CommandBuffer` | Per-player queue. Exactly one command is consumed per tick, so flooding commands does not speed a player up. Refuses late and duplicate ones. Holds the last input for 15 ticks when starved (without repeating presses), then idles. |
| `ServerSimulation` | A scene with no window, GL context or audio device, stepped one fixed tick at a time. Disables `IClientOnly` components and sets `RuntimeRole.IsDedicatedServer`. |
| `LootopiaMovement` | Lootopia's movement as a function of (state, command, step), called by both `LootopiaPlayerController` and `LootopiaPawn`. |
| Collision | The island builder adds colliders on both sides: a ground box, convex meshes for mountains and rocks, a capsule per tree trunk. Each player moves a `CharacterController` (0.42 m radius, 0.6 m autostep, slopes to 0.9 rad). |
| `CommandLog` | What was applied each tick, with a state hash. Replaying it must reproduce every hash. |

The client controller now samples input into commands at 60 Hz and draws the player between the last two ticks.
This adds up to one tick (16.7 ms) of visual delay to movement; the camera still turns every frame.

## Running it

```bash
dotnet run --project src/OvercoreServer -- --bots 16
dotnet run --project src/OvercoreServer -- --bots 16 --ticks 1800 --uncapped --record run.ovcl
dotnet run --project src/OvercoreServer -- --replay run.ovcl
```

## Limits

- **No transport**, so no real clients can join.
- **Movement cost.** In CI, 16 bots average about 3 ms of a 16.7 ms tick, roughly 0.2 ms per player. That is fine for
  16 players and too slow for 100, which would need a real broadphase for character queries.
- **The third-person camera does not collide**, so it can clip into mountains and rocks.
- **Collision is for movement only.** Shots still pass through the world. Tree canopies are not solid, and players
  walk through each other.
- **No match rules on the server.** Fire, reload, weapon and use buttons are recorded but not acted on: health,
  ammo, pickups and the storm are still the client's (or the Node server's).
- **Determinism is only claimed for the same build on the same machine.** Prediction will not depend on more than
  that, because the server's state wins. Replay covers command-driven pawns, not rigid-body state.
- **One simulation per process**: physics, the active scene and the clock are static in the engine.

## Decisions still open

- **UDP layer (step 4):** write a small reliability/sequence layer over `System.Net.Sockets`, or adopt a library.
- **Lootopia's Node server:** the plan replaces it with `OvercoreServer`; `LootopiaSession` would then be retired,
  ending interoperability with the browser game.
- Until step 4: the template's `NetworkManager` is created with `AutoJoin`, but nothing calls `Connect()`, so it
  stays offline unless a project script does.
