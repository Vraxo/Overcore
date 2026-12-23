using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Netcode;
using System.Diagnostics;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// Joins an OvercoreServer: sends the commands <see cref="LootopiaPlayerController"/> simulates and stands an
/// avatar where the server says each other player is. The local player is predicted but not yet corrected, and
/// the others move only as snapshots arrive.
/// </summary>
public class LootopiaOnline : Script, IClientOnly
{
    private readonly Dictionary<int, GameObject> _others = [];
    private readonly Stopwatch _clock = new();
    private GameClient? _client;
    private LootopiaPlayerController? _controller;

    /// <summary>The server's "host:port".</summary>
    public string Address { get; set; } = "127.0.0.1:7777";

    /// <summary>Cloned for each other player. Keep it inactive.</summary>
    public GameObject? AvatarTemplate { get; set; }

    /// <summary>The avatars by player id.</summary>
    public IReadOnlyDictionary<int, GameObject> Others => _others;

    public override void Start()
    {
        _controller = GameObject!.GetComponent<LootopiaPlayerController>();
        if (_controller is null)
        {
            Logger.Warning("[Online] There is no LootopiaPlayerController to send commands from.");
            return;
        }

        try
        {
            var server = UdpTransport.Resolve(Address);
            _client = new GameClient(new UdpTransport());
            _client.Joined += OnJoined;
            _client.SnapshotReceived += OnSnapshot;
            _client.Disconnected += OnDisconnected;
            _controller.CommandSimulated += Send;
            _clock.Start();
            _client.Connect(server, 0);
        }
        catch (Exception exception) when (exception is ArgumentException or System.Net.Sockets.SocketException)
        {
            Logger.Warning($"[Online] {exception.Message}");
        }
    }

    public override void Update(float deltaTime) => _client?.Poll(_clock.Elapsed.TotalSeconds);

    public override void OnDestroy()
    {
        if (_controller is not null) _controller.CommandSimulated -= Send;
        if (_client is not null)
        {
            // The scene is going away; there is nothing left to tidy up in it.
            _client.Disconnected -= OnDisconnected;
            _client.Dispose();
            _client = null;
        }
    }

    /// <summary>Places an avatar for every player in a snapshot but our own, and removes those who have gone.</summary>
    public void Apply(ServerSnapshot snapshot, int ownId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        HashSet<int> present = [];
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (player.Id == ownId
                || !LootopiaStateCodec.TryRead(player.State.Span, out LootopiaMovementState state, out float yaw))
            {
                continue;
            }

            present.Add(player.Id);
            if (!_others.TryGetValue(player.Id, out GameObject? avatar))
            {
                _others[player.Id] = avatar = CreateAvatar(player.Id);
            }

            avatar.Transform.WorldPosition = state.Position;
            avatar.Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw + MathF.PI);
        }

        foreach (int gone in _others.Keys.Where(id => !present.Contains(id)).ToList())
        {
            GameObject.Destroy(_others[gone]);
            _others.Remove(gone);
        }
    }

    private GameObject CreateAvatar(int playerId)
    {
        GameObject avatar;
        if (AvatarTemplate is not null)
        {
            avatar = GameObject.Instantiate(AvatarTemplate);
        }
        else
        {
            avatar = new GameObject();
            GameObject!.scene?.AddGameObject(avatar);
        }

        avatar.Name = $"Player {playerId}";
        avatar.SetActive(true);
        return avatar;
    }

    private void OnSnapshot(ServerSnapshot snapshot) => Apply(snapshot, _client!.PlayerId);

    private void Send(PlayerCommand command) => _client?.Send(command);

    private void OnJoined()
    {
        if (_client!.TickRate != LootopiaPlayerController.TickRate)
        {
            Logger.Warning(
                $"[Online] The server runs at {_client.TickRate} Hz and this client at " +
                $"{LootopiaPlayerController.TickRate} Hz. Leaving.");
            _client.Disconnect();
            return;
        }

        Logger.Info($"[Online] Joined {Address} as player {_client.PlayerId}.");
        _controller!.Respawn(_client.Spawn);
    }

    private void OnDisconnected(DisconnectReason reason)
    {
        Logger.Warning($"[Online] Disconnected from {Address}: {reason}.");
        Apply(new ServerSnapshot(0, 0, []), 0);
    }
}
