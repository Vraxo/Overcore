# Networking

> A server-authoritative replacement is being built in stages: see [Netcode](netcode.md). This page describes the
> WebSocket client that exists today.

Overcore includes a lightweight, engine-thread-safe WebSocket client and snapshot transform component. The layer is deliberately transport-first: it gives game scripts a connection, a JSON message channel, object identities, and basic remote transform smoothing without prescribing a lobby, combat model, or server framework.

## Included

| Type | Role |
| --- | --- |
| `NetworkManager` | Connects to `ws://` / `wss://`, serializes sends, queues receives for the scene thread, exposes connection state and message events. |
| `NetworkObject` | Associates a scene object with a server-shared ID and marks which client owns it. |
| `NetworkTransform` | Sends an owned object's world position/rotation at a configurable rate and smooths snapshots for non-owned replicas. |
| `LootopiaSession` | Speaks Lootopia's match protocol (`state`/`shoot`/`ready` out; rosters, damage, shots in) over `NetworkManager`, with smoothed peer proxies. |
| `LootopiaRemoteAvatar` | Drives a peer avatar's Animator from its replicated sector/speed/flags (the BlendTree2D ring). |
| `LootopiaProtocol` | The wire types and JSON shapes for that protocol, plus the angle/sector math both sides share. |

Add **Network Manager** once to an active scene, then add **Network Object** and **Network Transform** to each replicated actor. The types are available from Add Component. Configure `NetworkId` to the same server-assigned value on each replica and set `IsOwner` only on the controlling peer.

## Connect and send messages

```csharp
using System.Text.Json;
using System.Text.Json.Nodes;
using Overcore.Components;
using Overcore.Networking;

public sealed class MatchConnection : Script
{
    private NetworkManager _network = null!;

    public override void Start()
    {
        _network = NetworkManager.Instance ?? throw new InvalidOperationException("Add a Network Manager to the scene.");
        _network.MessageReceived += HandleMessage;
        _network.Error += message => LogWarning(message);
        _network.Connect();
    }

    private void HandleMessage(JsonElement message)
    {
        // Handle game-specific messages here, on the scene thread.
        if (message.TryGetProperty("type", out var type) && type.GetString() == "notice")
            Log(message.GetProperty("message").GetString() ?? "");
    }

    public override void OnDestroy()
    {
        if (_network is not null) _network.MessageReceived -= HandleMessage;
    }

    public Task SendReadyAsync() =>
        _network.SendMessageAsync(new JsonObject { ["type"] = "ready" });
}
```

Set `Url`, `PlayerName`, `Playlist`, `BuildMode` and `AutoJoin` on the `NetworkManager` in the inspector before connecting. `AutoJoin` sends Lootopia's `{ type: "join", name, playlist, build }` shape when the socket opens. A Lootopia-style `{ type: "welcome", id }` response populates `ClientId`. Other JSON messages are passed as cloned `JsonElement`s through `MessageReceived`; transport callbacks are dispatched by the scene's `Update`, not the socket's background receive task.

## Transform snapshots

The owner sends messages like:

```json
{"type":"transform","id":"player-17","position":{"x":1,"y":0,"z":4},"rotation":{"x":0,"y":0.7,"z":0,"w":0.7}}
```

A server must validate and relay these snapshots to relevant clients. Each receiving client needs a non-owned scene object whose `NetworkObject.NetworkId` matches `id`; `NetworkTransform` applies the snapshot and eases toward it. Message send rate defaults to 20 Hz, and remote smoothing is exponential. Only world position and rotation are currently synchronized.

## Scope and security

This is an initial client-side netcode foundation—not a dedicated server, a complete Unity Netcode / Unreal replication equivalent, or a cheat-resistant authority model. The application/server still owns authentication, validation, spawn/despawn, interest filtering, gameplay state, damage/hit validation, and match lifecycle. There is no client prediction, rollback, lag compensation, reliability layer beyond WebSocket delivery, or transform interpolation buffer for time-delayed rendering. Do not trust client-sent transforms or damage for competitive gameplay.

Lootopia's WebSocket server accepts `join`, `state`, `shoot`, and `ready`; its `state` packet uses a game-specific schema and it does not relay generic `transform` messages — so `NetworkTransform` cannot talk to it. The adapter below can.

## Lootopia protocol adapter

`LootopiaSession` is the client half of Lootopia's own match protocol, so an Overcore game can play in a room hosted by Lootopia's server (and vice versa) with no server changes. The server stays authoritative exactly where Lootopia puts authority: it rate-limits and validates movement, ray-tests shot claims against its roster, owns health/shield, ticks storm damage, and tells each client the outcomes. The client reports intent — where it stands, which way it faces and aims, how fast, its movement sector, pose flags, weapon — and renders what it is told.

| Direction | Message | Meaning |
| :--- | :--- | :--- |
| out | `join` | Sent by `NetworkManager.AutoJoin` (`{name, playlist, build}`); rooms are `{playlist}:{build\|zero}`. |
| out | `state` (~11 Hz) | Local snapshot: `x/y/z`, aim `yaw`/`pitch`, body `face`, `speed`, `dir` sector, `crouched/sliding/aiming/airborne`, `weapon`, `health`, `alive`. |
| out | `shoot`, `ready` | A shot claim (`weapon`, `yaw`, `pitch`) for the server to adjudicate; a ready notice. |
| in | `welcome` | Our server id, room, and the players already present (partial states). |
| in | `players` | The full roster, rebroadcast on every accepted state and hit — the replication stream. |
| in | `player-shot` | A peer's accepted shot: origin + aim, for muzzle flashes. |
| in | `damage` | Adjudicated damage with authoritative health/shield (a hit, or `source: "storm"`). |
| in | `elimination`, `victory`, `notice` | Our kill confirmed; last-survivor-standing; room notices. |

```csharp
public sealed class MatchPlayer : Script
{
    private LootopiaSession _session = null!;

    public override void Start()
    {
        _session = gameObject.AddComponent(new LootopiaSession());
        // ^ or add it in the inspector. NetworkManager does the join; the session
        //   samples this object (LocalPlayer defaults to its own GameObject).
        _session.DamageReceived += damage => {/* health/shield already updated */};
        _session.RemoteShotReceived += shot => {/* muzzle flash at shot.X/Z */};
        _session.EliminationConfirmed += victimName => {/* toast */};
        _session.VictoryReceived += () => {/* end the match */};
    }

    public override void Update(float deltaTime)
    {
        _session.LocalAiming = /* right mouse held */;
        _session.LocalWeapon = /* current weapon index */;
        if (/* fired this frame */) _session.SendShotAlongAim();
    }
}
```

Two conventions are worth knowing. **Angles**: Lootopia measures yaw so forward is `(sin yaw, 0, cos yaw)` and pitch is aim elevation; Overcore faces −Z at yaw 0, exactly a half-turn away, and the session converts both ways (positions need no conversion — both worlds are Y-up metres about the same origin, and the server clamps to ±75 m regardless). `AimDirection` overrides the crosshair source when it is not the body forward. **Sectors**: `dir` is the 8-way movement sector relative to facing from Lootopia's `movement.ts` (0 forward, clockwise 45° steps), computed from the smoothed velocity; on the receiving side it is a blend-space direction — sector 2 is `(MoveX 1, MoveY 0)` — which is why `LootopiaRemoteAvatar` can feed a directional `BlendTree2D` directly.

Peer proxies smooth exactly as Lootopia's `peers.ts` does: positions chase their targets with a `1 − exp(−11·dt)` blend (all three axes, so peers stand on roofs), facing with a critically damped shortest-arc spring (0.12 s). Set `LootopiaSession.RemoteAvatarTemplate` to an (inactive) avatar — a `LootopiaRiggedAvatar`-rigged mannequin is the obvious candidate — and each peer spawns a clone whose root is its proxy, Animator driven by `LootopiaRemoteAvatar`, with the rig posing its aim floor (or following an `AIAimTarget`) from the replica's `Aiming` flag. Dead peers hide; departed peers are destroyed.

What the adapter deliberately does not do: predict the local player (Lootopia doesn't either — the server clamps steps to 14 m/s and the client trusts its own simulation), interpolate a delayed snapshot buffer (the exp chase is the whole trick), or invent gameplay the server doesn't adjudicate. Match flow (lobby, countdown, loot) is Lootopia-client territory a port brings along separately.
