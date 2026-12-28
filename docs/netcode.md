# Netcode: a server-authoritative simulation

> **Status: all 7 steps are in.** Up to 100 clients join a dedicated server over UDP, move without waiting for it,
> take its corrections, see the players near them move smoothly and shoot each other. It has been run with scripted
> clients on one machine, not yet by people over the internet.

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
| 7 | Interest management (send each client only what is near), for 100 players | in |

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
  Connect (cookie, room)      ──>
                              <──       Welcome (player id, tick rate, spawn)
                              <──       …or Reject (ServerFull, WrongPlaylist)
  Commands (last 8), 60 Hz    ──>
                              <──       Snapshot (tick, your last command, how many wait,
                                        players near you, what only you may know), 30 Hz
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

### Rooms

Lootopia's room is its **playlist**, which is the browser build's model too: everybody who picked solo is in a solo
match, and everybody who picked squads is in a squads one. The client sends the playlist its island was built with as
the room byte of `Connect`; the server has one room (`GameServerOptions.Room`) and answers anything else with
`Reject`/`WrongPlaylist`, before it keeps any state for that address. A client is never silently dropped into another
mode's island.

One room, not many: physics, the active scene and the clock are process-wide (see **Limits**), so a process can only
hold one world. A deployment therefore runs one server per playlist — `--playlist squads` — and the client is told
where each room is by a **directory**: `LootopiaDirectory` reads `solo=host:port, duos=host:port, squads=host:port`
from `OVERCORE_SERVERS` and joins the entry for the island's playlist. An address typed into the Island Builder, or
`OVERCORE_SERVER`, wins over the directory; no entry at all means the island stays offline rather than joining a room
that is serving somebody else's match. `overcore-server --playlist` and `LootopiaIslandBuilder.Playlist` are two
different properties, so a server warns when the scene it loaded is a different playlist from the room it serves.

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
- **Sides.** The playlist sets the team size (`LootopiaTeams`: 1 in solo, 2 in duos, 4 in squads) and player ids are
  grouped by it in order — 1–2 together, 3–4 together. A team-mate is skipped when a shot looks for a victim, so
  friendly fire does nothing; and because players do not collide, a shot passes through a team-mate.

The price of compensating lag is that someone who has just run behind cover can still be hit, for as long as the
shooter's view lags. A client can also lie about what it was drawing, within the 0.5 s.

## Matches

The server runs one match after another (`LootopiaCombat.Rounds`; `--deathmatch` turns them off).

| Phase | What happens |
| :--- | :--- |
| Waiting | Fewer than two sides on the server (one side alone, and in duos two team-mates count as one). The eliminated return after 3 seconds. |
| Countdown | Two or more sides: 10 seconds, still warming up. |
| Match | Everyone is moved to a spawn and re-equipped. The storm starts at 56 m, shrinks from 65 s to 12 m and takes 5 a second outside it. Nobody comes back, and latecomers wait. |
| Result | The last side standing has won, for 8 seconds — in duos, one team-mate left is not the end while the other stands. Then the countdown again. |

Spawns spiral from 8 to 28 m around the centre, clear of the mountains. The HUD's feed announces the countdown, start,
storm, eliminations and winner, and the storm wall and minimap follow the server's storm.

Someone eliminated from a match watches whoever eliminated them, then whoever eliminated that one, and so on; after
the storm, any survivor. The camera circles the watched player under the mouse, and snapshots are centred on them.

## Interest management

A snapshot is one datagram of at most 1200 bytes, different for each client:

| Distance from your player | Sent |
| :--- | :--- |
| up to 40 m | every snapshot (30 Hz) |
| 40 to 90 m | every other one (15 Hz) |
| farther | not at all |

The 90 m reaches past the rifle's 67 m. Players are listed nearest first, so in a crowd that does not fit it is the
farthest who are left out; about 70 fit. Each takes 16 bytes: position to the centimetre, where they look, pose,
weapon and a shot counter. Only your own player is sent in full (`WriteOwnerState`), which is what prediction resumes
from. A client drops an avatar it has not heard of for half a second.

**A snapshot has no velocity in it**, so a client cannot be told how fast somebody is moving and has to measure it:
`LootopiaRemoteActor` keeps the position its avatar was last drawn at and turns each step into a speed and a direction,
refusing anything above 30 m/s — a respawn moves a player several metres between two frames, and read as speed it would
flash the sprint cycle on every respawn. The pose flags are the server's, straight out of the state; the movement is the
viewer's own measurement of what they are looking at. That is enough for a remote avatar to play the same clip set as
the local one (`LootopiaAvatarClips`), because the clip is chosen from flags and a speed.

## Running it

```bash
dotnet run --project src/OvercoreServer -- --port 7777
dotnet run --project src/OvercoreServer -- --port 7777 --playlist squads        # the squads room, and only it
OVERCORE_SERVERS="solo=127.0.0.1:7777, squads=127.0.0.1:7778" dotnet run --project src/OvercoreRuntime
dotnet run --project src/OvercoreServer -- --port 7777 --lag 150 --loss 2       # as a distant player would see it
dotnet run --project src/OvercoreServer -- --connect 127.0.0.1:7777 --bots 8    # scripted clients over the wire
dotnet run --project src/OvercoreServer -- --bots 16 --ticks 1800 --uncapped --record run.ovcl
dotnet run --project src/OvercoreServer -- --replay run.ovcl
```

`--bots` puts bots in the world rather than at the wire: each is a `LootopiaServerBot`, which looks at the players
the simulation holds, picks the nearest one who is not on its side, aims at their middle, closes to Lootopia's 31 m,
strafes inside it and submits the command a client would have sent. The server's own rules judge those shots —
cover, lag compensation and damage are the same ones a person gets. On a playlist with sides they leave their
team-mates alone, and with `--bots 10` a client joining finds a match already under way instead of an empty island.
`--connect --bots` is different: those are `ScriptedBot`s, which only exist to load a remote server over real sockets.

To join from the game, set the `OVERCORE_SERVER` environment variable (for example `127.0.0.1:7777`), or the Island
Builder's **Game Server Address**, and enter Play mode on the Lootopia template. The server must be serving the room
the island is built for: the builder's **Playlist** is what the client asks for, so a solo island needs a server
started without `--playlist` (or with `--playlist solo`). With several rooms, set `OVERCORE_SERVERS` instead and let
the island pick its own — `"solo=127.0.0.1:7777, duos=127.0.0.1:7778, squads=127.0.0.1:7779"` — and it joins the
entry for its playlist or stays offline if there is none.

## Limits

- **A server bot is not the offline bot.** It aims and closes and fires, but it does not take cover, jump, use the
  storm, pick up loot or drink potions, and it cannot navigate around a mountain: the offline bots are leases on a
  client's perception tree and navigation mesh, and a dedicated server has neither ([gameplay](lootopia-gameplay.md)).
- **Teams are visible, and counted, but not a team game.** The server plays them — no friendly fire, won by a side —
  and the client draws them: the minimap marks a team-mate cyan, `LootopiaTeamMark` tints their body and floats a dot
  over it (cloning the material first, since every avatar clones one template), the feed and the round result name your
  side, and the score line counts sides as well as heads (`LootopiaScore`, counted on the client from the snapshot it
  already has, because a side is arithmetic on the id). What is not there is a team *scoreboard* — nobody's kills or
  damage are shown — and the count of sides is words in the feed, not a HUD widget.
- **You watch whoever is left, not whoever you choose.** After elimination the server picks: a team-mate still standing
  if your side has one, otherwise the chain of who eliminated whom, otherwise the lowest surviving id. There is no
  cycling through the survivors, and the minimap still marks where you fell as yourself.
- **The feed shows one line at a time** and only the latest elimination, so in a crowd most are never read. Players
  have numbers, not names, and there is no count of who is left between eliminations. Online there are no messages
  for reloads or pickups.
- **The storm has one shape.** Its eye is always the island's centre, and at 12 m two players can sit in it forever.
- **Other players are animated but not interpolated between poses**: an avatar's clip comes from the flags in the
  snapshot and its motion from where it has been drawn, so it is seen about 100 ms plus half a round trip in the past.
- **Players do not collide with each other**, which also keeps prediction from depending on where others are.
- **At most 100 players**, over IPv4.
- **Cost at 100 players.** Measured with `LootopiaServerBot` — the bots that fight back, each with a nearest-target
  search over the players and an aim calculation per tick — by the `--bots 100 --ticks 1800 --uncapped --deathmatch`
  step of CI. Two consecutive runs of the same step on the same runner class:

  | Players | Average | 99 % under | Worst | Allocated |
  | --- | --- | --- | --- | --- |
  | 100 | 2.99 / 4.61 ms | 15.93 / 24.19 ms | 106.7 / 156.1 ms | 380 KB a tick |
  | 16 | 0.91 / 1.10 ms | 5.41 / 6.03 ms | 67.7 / 105.7 ms | 88 KB a tick |

  The worst of a run is always among the first frames — start-up, before anyone is connected — and the next slowest
  are the ticks around joins. Treat the pair as a range rather than a benchmark: it is a shared CI runner, not a
  quiet machine, and the spread between the two runs is the runner's, not the simulation's. What it does say is that
  100 fighting bots fit in a 16.7 ms tick with room to spare on average, and that a slow tick is start-up or a join
  rather than the per-tick cost.
- **The networked run.** 100 clients against one server over loopback at 150 ms ping and 2 % loss: the server's own
  ticks averaged 5.2–8.3 ms with 99 % under 12.4–21.2 ms, its worst were start-up and join frames (45–68 ms), and it
  dropped 0 ticks in one run and 7 in the other out of 1500. Snapshots averaged 1.2 KB. Both runs joined all 100
  clients and each client heard of at least 98 of the others.
- **Bandwidth.** With 100 players crowded together a snapshot fills its datagram, about 35 KB/s down for each client
  and 3.5 MB/s up for the server.
- **A very dense crowd is cut off** at about the 70 nearest: the rest are not drawn, though they can still hit you and be hit.
- **Stationary colliders** (`Collider.IsStationary`) keep their bounds, which is what made movement affordable. One
  that is moved anyway is missed by character controllers where it now is.
- **The third-person camera does not collide**, so it can clip into mountains and rocks.
- **Tree canopies are not solid**, to movement or to shots.
- **Determinism is only claimed for the same build on the same machine.** Prediction will not depend on more than
  that, because the server's state wins. Replay covers command-driven pawns, not rigid-body state.
- **One simulation per process**: physics, the active scene and the clock are static in the engine. That is also why
  a server serves one room — one playlist — and turns away clients that ask for another.

## Decisions

- **Own UDP protocol**, not a library: what is needed is small, and a general reliability layer is not part of it.
- **`OvercoreServer` replaces Lootopia's Node server.** The WebSocket client that spoke to it is gone, so this
  version no longer plays with the browser game.
