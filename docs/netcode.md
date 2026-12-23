# Netcode: a server-authoritative simulation

> **Status: steps 1 to 6 of 7 are in.** Clients join a dedicated server over UDP, move without waiting for it, take
> its corrections, see each other move smoothly and shoot each other. There is no interest management yet.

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
| 4 | UDP transport, join/leave, spawning, state snapshots | in |
| 5 | Client prediction and reconciliation; interpolation of other players | in |
| 6 | Lag-compensated shooting against rewound hitboxes | in |
| 7 | Interest management (send each client only what is near), for 100 players | next |

## What is in

```
input ──> PlayerCommand ──> CommandBuffer ──> ICommandDriven.Simulate ──> scene + physics ──> state hash
          (21 bytes)        (one per tick)    (LootopiaPawn)              (SceneManager)      (CommandLog)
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

## The wire

```
client                                  server
  Hello (salt)                ──>
                              <──       Challenge (cookie = HMAC of address and salt; nothing stored yet)
  Connect (cookie)            ──>
                              <──       Welcome (player id, tick rate, spawn)
  Commands (last 8), 60 Hz    ──>
                              <──       Snapshot (tick, your last command, how many wait,
                                        every player, what only you may know), 30 Hz
  Disconnect                  <─>
```

There is no retransmission layer: the handshake repeats until answered, each command is sent eight times, and a
newer snapshot replaces a lost one. Unverified messages are padded so replies are never larger than requests, and
everything after the handshake must carry the cookie. **Nothing is encrypted**, so someone able to read the traffic
can forge it.

| Type | Role |
| :--- | :--- |
| `GameServer` | Admits, times out and removes clients, submits their commands, sends snapshots. |
| `GameClient` | The handshake, sending commands, receiving snapshots. Knows nothing about Lootopia. |
| `UdpTransport`, `SimulatedNetwork` | A real socket, and an in-process network with chosen delay and loss. |
| `LootopiaOnline` | Joins from the game and shows the other players. |

## Hiding the lag

- **Prediction.** The client simulates each command as it makes it, with the same `LootopiaMovement` and the same
  colliders as the server (`LootopiaPrediction`).
- **Reconciliation.** A snapshot names the last command the server simulated. If the client's state after that
  command differs, it takes the server's and replays the newer ones. Corrections under 3 m are blended in.
- **Interpolation.** Other players are drawn 100 ms behind the newest snapshot, between two known states.
- **Clock sync.** The client runs its tick clock up to 5% fast or slow to keep about two commands waiting on the
  server (`CommandClockSync`).

Tests run a client at a 150 ms round trip with 2% loss: over 15 seconds of running, jumping and colliding it is
corrected fewer than 10 times and ends within 3 cm of the server. A client moving 50% too fast is pulled back.

## Combat

`LootopiaCombat` runs on the server after all players have moved.

- **Weapons** are part of the predicted state (`LootopiaWeapons.Step`, shared like movement), so firing and reloading
  respond at once and ammunition is corrected like position.
- **Health, shield, potions, eliminations and pickups** are the server's alone, sent only to their owner.
- **Lag compensation.** Each command says which server tick the sender was drawing other players at. The server
  keeps a short history of everyone and tests the shot against the past positions, so you hit what you saw. It
  rewinds at most 0.5 s, whatever the client claims.
- **Hitboxes** are the players' standing, crouching or sliding capsules; the shotgun's is wider by 0.45 m, standing in
  for pellets. This is stricter than the offline match, which accepts shots more than a metre wide.
- **Cover.** A shot must have a clear line from both the camera and the player's eyes: you cannot shoot through
  mountains, rocks or tree trunks, nor over them with only the camera seeing past.
- **Elimination** takes a player out for 3 seconds, then they return to their spawn, fully equipped.

The price of compensating lag is that someone who has just run behind cover can still be hit, for as long as the
shooter's view lags. A client can also lie about what it was drawing, within the 0.5 s.

## Running it

```bash
dotnet run --project src/OvercoreServer -- --port 7777
dotnet run --project src/OvercoreServer -- --port 7777 --lag 150 --loss 2       # as a distant player would see it
dotnet run --project src/OvercoreServer -- --connect 127.0.0.1:7777 --bots 8    # scripted clients
dotnet run --project src/OvercoreServer -- --bots 16 --ticks 1800 --uncapped --record run.ovcl
dotnet run --project src/OvercoreServer -- --replay run.ovcl
```

To join from the game, set the `OVERCORE_SERVER` environment variable (for example `127.0.0.1:7777`), or the Island
Builder's **Game Server Address**, and enter Play mode on the Lootopia template.

## Limits

- **No match, only a deathmatch.** The server has no storm, win condition or restart, and it sends no kill feed.
  Online there are no feed messages for reloads or pickups either.
- **Other players are not animated**, and are seen about 100 ms plus half a round trip in the past.
- **Players do not collide with each other**, which also keeps prediction from depending on where others are.
- **At most 22 players**, all sent to everyone in one datagram. IPv4 only.
- **Movement cost.** In CI, 16 bots average 3 to 4.5 ms of a 16.7 ms tick, roughly 0.2 ms per player. That is fine for
  16 players and too slow for 100, which would need a real broadphase for character queries.
- **The third-person camera does not collide**, so it can clip into mountains and rocks.
- **Tree canopies are not solid**, to movement or to shots.
- **Determinism is only claimed for the same build on the same machine.** Prediction will not depend on more than
  that, because the server's state wins. Replay covers command-driven pawns, not rigid-body state.
- **One simulation per process**: physics, the active scene and the clock are static in the engine.

## Decisions

- **Own UDP protocol**, not a library: what is needed is small, and a general reliability layer is not part of it.
- **`OvercoreServer` replaces Lootopia's Node server.** The WebSocket client that spoke to it is gone, so this
  version no longer plays with the browser game.
