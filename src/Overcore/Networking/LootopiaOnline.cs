using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Netcode;
using System.Diagnostics;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// Joins an OvercoreServer: sends the commands <see cref="LootopiaPlayerController"/> simulates, has it take the
/// server's corrections, and draws each other player a tenth of a second in the past, moving smoothly between
/// the states the server sent.
/// </summary>
public class LootopiaOnline : Script, IClientOnly
{
    private readonly record struct Pose(Vector3 Position, float Yaw);

    private sealed record Remote(GameObject Avatar, InterpolationBuffer<Pose> Poses);

    private readonly Dictionary<int, Remote> _others = [];
    private readonly CommandClockSync _sync = new();
    private readonly Stopwatch _clock = new();
    private InterpolationClock _interpolation = new(LootopiaPlayerController.TickRate);
    private GameClient? _client;
    private LootopiaPlayerController? _controller;

    /// <summary>The server's "host:port".</summary>
    public string Address { get; set; } = "127.0.0.1:7777";

    /// <summary>Cloned for each other player. Keep it inactive.</summary>
    public GameObject? AvatarTemplate { get; set; }

    /// <summary>The avatars by player id.</summary>
    public IReadOnlyDictionary<int, GameObject> Others =>
        _others.ToDictionary(other => other.Key, other => other.Value.Avatar);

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

    public override void Update(float deltaTime)
    {
        _client?.Poll(_clock.Elapsed.TotalSeconds);
        Interpolate(deltaTime);
    }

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

    /// <summary>
    /// Takes in a snapshot: corrects our own player, and gives every other one an avatar and a new state to move
    /// towards. Players no longer in it lose their avatars.
    /// </summary>
    public void Apply(ServerSnapshot snapshot, int ownId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _interpolation.Observe(snapshot.Tick);
        HashSet<int> present = [];
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (!LootopiaStateCodec.TryRead(player.State.Span, out LootopiaMovementState state, out float yaw))
            {
                continue;
            }

            if (player.Id == ownId)
            {
                _controller?.Reconcile(snapshot.LastCommandTick, state);
                continue;
            }

            present.Add(player.Id);
            if (!_others.TryGetValue(player.Id, out Remote? other))
            {
                _others[player.Id] = other = new Remote(CreateAvatar(player.Id), new InterpolationBuffer<Pose>(Lerp));
                Place(other.Avatar, new Pose(state.Position, yaw));
            }

            other.Poses.Add(snapshot.Tick, new Pose(state.Position, yaw));
        }

        foreach (int gone in _others.Keys.Where(id => !present.Contains(id)).ToList())
        {
            GameObject.Destroy(_others[gone].Avatar);
            _others.Remove(gone);
        }
    }

    /// <summary>Moves the avatars on by <paramref name="deltaTime"/> seconds.</summary>
    public void Interpolate(float deltaTime)
    {
        _interpolation.Advance(deltaTime);
        foreach (Remote other in _others.Values)
        {
            if (other.Poses.TrySample(_interpolation.Tick, out Pose pose)) Place(other.Avatar, pose);
        }
    }

    private static Pose Lerp(Pose from, Pose to, float amount) => new(
        Vector3.Lerp(from.Position, to.Position, amount),
        // The short way round.
        from.Yaw + (MathF.IEEERemainder(to.Yaw - from.Yaw, MathF.Tau) * amount));

    private static void Place(GameObject avatar, Pose pose)
    {
        avatar.Transform.WorldPosition = pose.Position;
        avatar.Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Yaw + MathF.PI);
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

    private void OnSnapshot(ServerSnapshot snapshot)
    {
        _sync.Observe(snapshot.Buffered);
        _controller!.TickScale = _sync.Scale;
        Apply(snapshot, _client!.PlayerId);
    }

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
        _sync.Reset();
        _interpolation = new InterpolationClock(_client.TickRate);
        _controller!.Respawn(_client.Spawn);
    }

    private void OnDisconnected(DisconnectReason reason)
    {
        Logger.Warning($"[Online] Disconnected from {Address}: {reason}.");
        _controller!.TickScale = 1f;
        Apply(new ServerSnapshot(0, 0, 0, []), 0);
    }
}
