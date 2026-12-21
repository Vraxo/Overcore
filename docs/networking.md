# Networking

Overcore includes a lightweight, engine-thread-safe WebSocket client and snapshot transform component. The layer is deliberately transport-first: it gives game scripts a connection, a JSON message channel, object identities, and basic remote transform smoothing without prescribing a lobby, combat model, or server framework.

## Included

| Type | Role |
| --- | --- |
| `NetworkManager` | Connects to `ws://` / `wss://`, serializes sends, queues receives for the scene thread, exposes connection state and message events. |
| `NetworkObject` | Associates a scene object with a server-shared ID and marks which client owns it. |
| `NetworkTransform` | Sends an owned object's world position/rotation at a configurable rate and smooths snapshots for non-owned replicas. |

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

Lootopia's current WebSocket server accepts `join`, `state`, `shoot`, and `ready`; its `state` packet uses a game-specific schema and it does not relay generic `transform` messages. `NetworkManager` can connect and send the compatible join request, but using `NetworkTransform` with that server requires adding a server handler/relay for the `transform` message, or writing a small adapter that converts Overcore's snapshots to Lootopia's `state` schema. Online feature parity requires server-side work as well as this engine client layer.
