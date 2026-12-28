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
/// <para>
/// Other players wear the same character as the local one: the avatar template carries a
/// <see cref="LootopiaRiggedAvatar"/>, and everything that rig needs to animate comes from a
/// <see cref="LootopiaRemoteActor"/> — the pose flags out of each snapshot, and the movement measured from the
/// positions this class draws.
/// </para>
/// </summary>
public class LootopiaOnline : Script, IClientOnly
{
    private readonly record struct Pose(Vector3 Position, float Yaw);

    private sealed record Remote(GameObject Avatar, InterpolationBuffer<Pose> Poses)
    {
        public byte? Shots { get; set; }

        /// <summary>The avatar's movement readout, when the avatar wears the rigged character.</summary>
        public LootopiaRemoteActor? Actor { get; set; }

        /// <summary>The tick of the last snapshot that told of this player.</summary>
        public uint LastSeen { get; set; }
    }

    // Half a second. Distant players are not in every snapshot, and snapshots get lost.
    private const uint ForgetTicks = 30;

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

    /// <summary>
    /// The playlist this client joins. It goes on the wire as the room key, so it has to be the one the server is
    /// serving: Lootopia's rooms are playlists, and a server that is running another one turns this client away.
    /// </summary>
    public LootopiaPlaylist Playlist { get; set; } = LootopiaPlaylist.Solo;

    /// <summary>
    /// The server's id for this player, or 0 before it has let us in. Ids start at one, which is what makes 0 a
    /// safe "not known yet" for <see cref="LootopiaTeams"/>.
    /// </summary>
    public int SelfId => _client?.PlayerId ?? 0;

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
            _client = new GameClient(new UdpTransport()) { Room = (byte)Playlist };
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
        if (_controller is not null) _controller.Spectating = Watched();
        // What is on screen now is what the player will aim at when the next command is made.
        if (_controller is { ServerOwned: true }) _controller.ViewTick = _interpolation.Tick;
    }

    /// <summary>The avatar of the player we have been told we are watching, once there is one.</summary>
    public GameObject? Watched() =>
        GameObject!.GetComponent<LootopiaMatch>() is { ServerOwned: true } match
        && _others.TryGetValue(match.Round.Watching, out Remote? other)
            ? other.Avatar
            : null;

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
    /// Takes in a snapshot: corrects our own player, and gives every other one in it an avatar and a new state to
    /// move towards. Players not heard of for a while, having left or gone far away, lose their avatars.
    /// </summary>
    public void Apply(ServerSnapshot snapshot, int ownId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Decoded once, and before anything is announced: the count of sides belongs in the elimination line that
        // ApplyOwn is about to raise, which would otherwise describe the snapshot before this one.
        List<(PlayerSnapshot Player, LootopiaMovementState State, float Yaw, float Pitch, byte Shots)> decoded = [];
        List<int> standing = [];
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (!LootopiaStateCodec.TryRead(
                player.State.Span, out LootopiaMovementState state, out float yaw, out float pitch, out byte shots))
            {
                continue;
            }

            decoded.Add((player, state, yaw, pitch, shots));
            if (!state.Dead)
            {
                standing.Add(player.Id);
            }
        }

        // A side is arithmetic on the id, so the client counts sides from the snapshot it has already decoded: no byte
        // on the wire, and the HUD's number cannot disagree with the server's because it is the same sum.
        if (GameObject?.GetComponent<LootopiaMatch>() is { } score)
        {
            score.SidesAlive = LootopiaScore.SidesLeft(Playlist, standing);
        }

        _interpolation.Observe(snapshot.Tick);
        ApplyOwn(snapshot, ownId);
        foreach ((PlayerSnapshot player, LootopiaMovementState state, float yaw, float pitch, byte shots) in decoded)
        {
            if (player.Id == ownId) continue;

            if (!_others.TryGetValue(player.Id, out Remote? other))
            {
                GameObject avatar = CreateAvatar(player.Id);
                _others[player.Id] = other = new Remote(avatar, new InterpolationBuffer<Pose>(Lerp))
                {
                    Actor = avatar.GetComponent<LootopiaRemoteActor>(),
                };
                Place(other.Avatar, new Pose(state.Position, yaw));
            }

            other.LastSeen = snapshot.Tick;
            // The flags are the server's; the movement is measured from where the avatar is drawn (LootopiaRemoteActor).
            other.Actor?.Show(state);
            other.Poses.Add(snapshot.Tick, new Pose(state.Position, yaw));
            other.Avatar.SetActive(!state.Dead);
            if (other.Shots is { } before && before != shots)
            {
                Vector3 direction = LootopiaWeapons.Ray(state.Position, yaw, pitch, state.Aiming).Direction;
                GameObject!.GetComponent<LootopiaEffects>()?.ShowRemoteShot(
                    state.Position + new Vector3(0f, 1.35f, 0f) + (direction * 0.9f), direction, state.Arsenal.Weapon);
            }

            other.Shots = shots;
        }

        Forget(other => snapshot.Tick > other.LastSeen + ForgetTicks);
    }

    private void Forget(Func<Remote, bool> which)
    {
        foreach (int gone in _others.Where(pair => which(pair.Value)).Select(pair => pair.Key).ToList())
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
            if (!other.Poses.TrySample(_interpolation.Tick, out Pose pose))
            {
                continue;
            }

            Place(other.Avatar, pose);
            other.Actor?.ShowPosition(pose.Position, deltaTime);
        }
    }

    private void ApplyOwn(ServerSnapshot snapshot, int ownId)
    {
        if (!LootopiaStateCodec.TryReadOwner(
            snapshot.OwnState.Span, out LootopiaMovementState state, out LootopiaVitals vitals))
        {
            return;
        }

        _controller?.Reconcile(snapshot.LastCommandTick, state);
        if (GameObject!.GetComponent<LootopiaMatch>() is not { } match) return;

        match.ShowVitals(vitals, state.Dead);
        if (LootopiaStateCodec.TryReadRound(snapshot.OwnState.Span, out LootopiaRound round))
        {
            match.ShowRound(round, ownId);
        }
    }

    private static Pose Lerp(Pose from, Pose to, float amount) => new(
        // A respawn is a jump, not a very fast walk.
        Vector3.Distance(from.Position, to.Position) > 3f
            ? (amount < 1f ? from.Position : to.Position)
            : Vector3.Lerp(from.Position, to.Position, amount),
        // The short way round.
        from.Yaw + (MathF.IEEERemainder(to.Yaw - from.Yaw, MathF.Tau) * amount));

    private static void Place(GameObject avatar, Pose pose)
    {
        avatar.Transform.WorldPosition = pose.Position;
        avatar.Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Yaw + MathF.PI);
    }

    private void SetServerOwned(bool owned)
    {
        _controller!.ServerOwned = owned;
        _controller.ViewTick = 0;
        if (GameObject!.GetComponent<LootopiaMatch>() is { } match) match.ServerOwned = owned;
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

        // Sides are arithmetic on the id, so a clone only needs to be told which id it is and which one is looking:
        // LootopiaTeamMark decides from those whether to tint the body and hang a marker over it.
        LootopiaTeamMark mark = avatar.GetComponent<LootopiaTeamMark>() ?? avatar.AddComponent(new LootopiaTeamMark());
        mark.Playlist = Playlist;
        mark.SelfId = SelfId;
        mark.PlayerId = playerId;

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
        SetServerOwned(true);
    }

    private void OnDisconnected(DisconnectReason reason)
    {
        Logger.Warning(reason == DisconnectReason.WrongPlaylist
            ? $"[Online] {Address} is serving another playlist — this island is a {LootopiaPlaylists.Name(Playlist)} " +
              "match, and a server serves one room. Start it with the matching --playlist."
            : $"[Online] Disconnected from {Address}: {reason}.");
        _controller!.TickScale = 1f;
        SetServerOwned(false);
        _controller.Spectating = null;
        Forget(_ => true);
    }
}
