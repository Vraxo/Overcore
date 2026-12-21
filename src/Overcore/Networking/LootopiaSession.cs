using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Overcore.Networking;

/// <summary>
/// One replicated remote player: the latest roster state the server reported, the scene object
/// that stands in for them, and the smoothing state that ghosts the proxy between roster
/// broadcasts the way Lootopia's <c>tickPeers</c> does (exponential position chase, critically
/// damped yaw). The proxy's transform is the replicated truth; visuals parented under it (a
/// <see cref="LootopiaRemoteAvatar"/> template) follow.
/// </summary>
public sealed class LootopiaPeerReplica
{
    internal LootopiaPeerReplica(string id, LootopiaPeerState latest, GameObject proxy)
    {
        Id = id;
        Latest = latest;
        Proxy = proxy;
        SmoothedFace = latest.Face;
    }

    /// <summary>The server-assigned player id.</summary>
    public string Id { get; }

    /// <summary>The most recent roster state for this player, replaced on every broadcast.</summary>
    public LootopiaPeerState Latest { get; internal set; }

    /// <summary>The scene object whose transform the session drives.</summary>
    public GameObject Proxy { get; }

    /// <summary>Where the proxy is heading, in world position (Lootopia and Overcore share axes).</summary>
    public Vector3 TargetPosition => new(Latest.X, Latest.Y, Latest.Z);

    /// <summary>The smoothed body yaw in Lootopia convention, chasing <see cref="LootopiaPeerState.Face"/>.</summary>
    public float SmoothedFace { get; internal set; }

    /// <summary>How fast the proxy itself moved last tick, m/s — the speed with no roster figure to trust.</summary>
    public float InferredSpeed { get; internal set; }

    internal float YawVelocity;
}

/// <summary>
/// A Lootopia match session over <see cref="NetworkManager"/>: the client half of Lootopia's
/// WebSocket protocol (docs/networking.md, "Lootopia protocol adapter"). It samples the local
/// player into <c>state</c> packets ~11 times a second, turns roster broadcasts into smoothed
/// peer proxies, sends shot claims, and surfaces the server's authoritative verdicts (damage,
/// eliminations, victory) as events. Health, shield, storm damage and hit validation stay
/// server-side — the session only reports what it is told and carries what the server confirms.
/// </summary>
/// <remarks>
/// Put one on the local player (or anywhere) beside a <see cref="NetworkManager"/> configured
/// with the Lootopia server's URL and <c>AutoJoin</c> on. Set the <c>Local*</c> fields from your
/// gameplay code (weapon, crouch, aim), point <see cref="AimDirection"/> along the crosshair if it
/// is not the body forward that matters, and call <see cref="SendShotAlongAim"/> when firing.
/// </remarks>
public sealed class LootopiaSession : Script
{
    private readonly Dictionary<string, LootopiaPeerReplica> _peers = new(StringComparer.Ordinal);

    private float _sendTimer;
    private float _lastDeltaTime;
    private Vector3 _lastSamplePosition;
    private Vector3 _smoothedVelocity;
    private bool _hasSample;
    private int _sector;

    /// <summary>The session in the active scene, if one is enabled (for <see cref="LootopiaRemoteAvatar"/> lookups).</summary>
    public static LootopiaSession? Instance { get; private set; }

    /// <summary>Whose transform and velocity the <c>state</c> packets describe. Defaults to this object.</summary>
    public GameObject? LocalPlayer { get; set; }

    /// <summary>
    /// An avatar to clone per remote player (its root becomes the peer proxy; give it an Animator
    /// so <see cref="LootopiaRemoteAvatar"/> can drive its blend tree). Null keeps bare transform
    /// proxies. Keep the template object itself inactive in the scene.
    /// </summary>
    public GameObject? RemoteAvatarTemplate { get; set; }

    /// <summary>Seconds between <c>state</c> packets. Lootopia sends every 90 ms.</summary>
    public float SendIntervalSeconds { get; set; } = 0.09f;

    /// <summary>
    /// The crosshair direction in world space, from which the packet's <c>yaw</c>/<c>pitch</c> are
    /// read. Zero (the default) reads the local player's own forward.
    /// </summary>
    public Vector3 AimDirection { get; set; }

    /// <summary>The weapon index reported in <c>state</c> and echoed in shot claims (0 rifle, 1 shotgun, 2 none).</summary>
    public int LocalWeapon { get; set; }

    public bool LocalCrouched { get; set; }

    public bool LocalSliding { get; set; }

    public bool LocalAiming { get; set; }

    public bool LocalAirborne { get; set; }

    /// <summary>Our health as the server last confirmed it; damage events keep it current.</summary>
    public float LocalHealth { get; set; } = 100f;

    /// <summary>Our shield as the server last confirmed it.</summary>
    public float LocalShield { get; set; } = 50f;

    /// <summary>False once the server eliminates us; the session then reports <c>alive: false</c>.</summary>
    public bool LocalAlive { get; set; } = true;

    /// <summary>Our server-assigned id, from the <c>welcome</c> message (mirrors <see cref="NetworkManager.ClientId"/>).</summary>
    public string SelfId { get; private set; } = string.Empty;

    /// <summary>Every remote player currently in the room, by id.</summary>
    public IReadOnlyDictionary<string, LootopiaPeerReplica> Peers => _peers;

    /// <summary>A peer appeared in the roster (or was seeded by <c>welcome</c>).</summary>
    public event Action<LootopiaPeerReplica>? PeerAppeared;

    /// <summary>A peer left the roster; its proxy has been destroyed.</summary>
    public event Action<string>? PeerRemoved;

    /// <summary>The server adjudicated damage against us (hit or storm). Locals are already updated.</summary>
    public event Action<LootopiaDamage>? DamageReceived;

    /// <summary>We eliminated a peer; the argument is their display name.</summary>
    public event Action<string>? EliminationConfirmed;

    /// <summary>We are the last survivor standing.</summary>
    public event Action? VictoryReceived;

    /// <summary>A room notice ("{name} DROPPED IN", storm warnings in a fuller client, and so on).</summary>
    public event Action<string>? NoticeReceived;

    /// <summary>A peer fired; draw the muzzle flash from the shot's origin and direction.</summary>
    public event Action<LootopiaPlayerShot>? RemoteShotReceived;

    public override void OnEnable()
    {
        Instance ??= this;
        if (NetworkManager.Instance is { } manager)
        {
            manager.MessageReceived += ReceiveMessage;
        }
    }

    public override void OnDisable()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        if (NetworkManager.Instance is { } manager)
        {
            manager.MessageReceived -= ReceiveMessage;
        }
    }

    public override void Start()
    {
        LocalPlayer ??= gameObject;
        // A manager enabled after us (script order) still gets its handler.
        if (NetworkManager.Instance is { } manager)
        {
            manager.MessageReceived -= ReceiveMessage;
            manager.MessageReceived += ReceiveMessage;
        }
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f)
        {
            return;
        }

        _lastDeltaTime = deltaTime;
        TickSend(deltaTime);
        TickPeers(deltaTime);
    }

    // ------------------------------------------------------------------ sending

    /// <summary>
    /// Samples the local player into the state the next <c>state</c> packet will carry: position,
    /// smoothed velocity and speed, aim yaw/pitch from <see cref="AimDirection"/>, body face, and
    /// the movement sector (which holds its last value while effectively stationary, as in
    /// Lootopia's movement code).
    /// </summary>
    public LootopiaLocalState CaptureLocalState()
    {
        Transform root = (LocalPlayer ?? GameObject)?.Transform
            ?? throw new InvalidOperationException("LootopiaSession is not attached to a GameObject.");
        Vector3 position = root.WorldPosition;

        if (_hasSample && _lastDeltaTime > 0f)
        {
            Vector3 instant = (position - _lastSamplePosition) / _lastDeltaTime;
            float blend = 1f - MathF.Exp(-10f * _lastDeltaTime);
            _smoothedVelocity += (instant - _smoothedVelocity) * blend;
        }

        _lastSamplePosition = position;
        _hasSample = true;

        Vector3 aim = AimDirection.LengthSquared() > 1e-12f
            ? Vector3.Normalize(AimDirection)
            : root.Forward;
        float yaw = MathF.Atan2(aim.X, aim.Z);
        float pitch = MathF.Asin(Math.Clamp(aim.Y, -1f, 1f));

        Vector3 forward = root.Forward;
        float face = LootopiaAngles.WrapAngle(MathF.Atan2(forward.X, forward.Z));

        float speed = MathF.Sqrt((_smoothedVelocity.X * _smoothedVelocity.X)
            + (_smoothedVelocity.Z * _smoothedVelocity.Z));
        if (speed > 0.35f)
        {
            _sector = LootopiaAngles.SectorFromVelocity(_smoothedVelocity.X, _smoothedVelocity.Z, yaw);
        }

        return new LootopiaLocalState
        {
            X = position.X,
            Y = position.Y,
            Z = position.Z,
            Yaw = yaw,
            Pitch = pitch,
            Face = face,
            Speed = speed,
            Crouched = LocalCrouched,
            Dir = _sector,
            Sliding = LocalSliding,
            Aiming = LocalAiming,
            Airborne = LocalAirborne,
            Weapon = LocalWeapon,
            Health = LocalHealth,
            Alive = LocalAlive,
        };
    }

    /// <summary>Sends a shot claim; the server decides whether it hits anything.</summary>
    public void SendShot(int weapon, float yaw, float pitch) =>
        Send(LootopiaProtocol.BuildShoot(weapon, yaw, pitch));

    /// <summary>Sends a shot claim along <see cref="AimDirection"/> (or the local forward) with <see cref="LocalWeapon"/>.</summary>
    public void SendShotAlongAim()
    {
        LootopiaLocalState state = CaptureLocalState();
        SendShot(LocalWeapon, state.Yaw, state.Pitch);
    }

    public void SendReady() => Send(LootopiaProtocol.BuildReady());

    private void TickSend(float deltaTime)
    {
        _sendTimer += deltaTime;
        if (_sendTimer < SendIntervalSeconds)
        {
            return;
        }

        _sendTimer = MathF.Max(0f, _sendTimer - SendIntervalSeconds);
        if (NetworkManager.Instance is not { State: NetworkConnectionState.Connected })
        {
            return;
        }

        Send(LootopiaProtocol.BuildState(CaptureLocalState()));
    }

    private static void Send(JsonObject message)
    {
        if (NetworkManager.Instance is not { } manager)
        {
            return;
        }

        _ = SendSafelyAsync(manager, message);
    }

    private static async System.Threading.Tasks.Task SendSafelyAsync(NetworkManager manager, JsonObject message)
    {
        try
        {
            await manager.SendMessageAsync(message).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The socket closed between the state check and the send; the next tick sees it too.
        }
    }

    // ------------------------------------------------------------------ receiving

    /// <summary>
    /// The transport entry point: every Lootopia server message arrives here (subscribed to
    /// <see cref="NetworkManager.MessageReceived"/>), already on the scene thread.
    /// </summary>
    public void ReceiveMessage(JsonElement message)
    {
        if (LootopiaProtocol.TryParseWelcome(message, out LootopiaWelcome welcome))
        {
            SelfId = welcome.Id;
            ApplyRoster(welcome.Peers);
            return;
        }

        if (LootopiaProtocol.TryParseRoster(message, out IReadOnlyList<LootopiaPeerState> peers))
        {
            ApplyRoster(peers);
            return;
        }

        if (LootopiaProtocol.TryParseDamage(message, out LootopiaDamage damage))
        {
            if (SelfId.Length == 0 || damage.Target == SelfId)
            {
                LocalHealth = damage.Health;
                LocalShield = damage.Shield;
                if (damage.Eliminated)
                {
                    LocalAlive = false;
                }

                DamageReceived?.Invoke(damage);
            }

            return;
        }

        if (LootopiaProtocol.TryParseElimination(message, out LootopiaElimination elimination)
            && SelfId.Length > 0
            && elimination.Killer == SelfId)
        {
            EliminationConfirmed?.Invoke(elimination.Name);
            return;
        }

        if (LootopiaProtocol.TryParseVictory(message, out string victoryId) && victoryId == SelfId && SelfId.Length > 0)
        {
            VictoryReceived?.Invoke();
            return;
        }

        if (LootopiaProtocol.TryParsePlayerShot(message, out LootopiaPlayerShot shot))
        {
            RemoteShotReceived?.Invoke(shot);
            return;
        }

        if (LootopiaProtocol.TryParseNotice(message, out string notice))
        {
            NoticeReceived?.Invoke(notice);
        }
    }

    private void ApplyRoster(IReadOnlyList<LootopiaPeerState> peers)
    {
        HashSet<string> found = new(StringComparer.Ordinal);
        foreach (LootopiaPeerState peer in peers)
        {
            if (peer.Id.Length == 0 || peer.Id == SelfId)
            {
                continue;
            }

            found.Add(peer.Id);
            if (_peers.TryGetValue(peer.Id, out LootopiaPeerReplica? replica))
            {
                replica.Latest = peer;
            }
            else
            {
                replica = SpawnReplica(peer);
                _peers.Add(peer.Id, replica);
                PeerAppeared?.Invoke(replica);
            }
        }

        foreach (string departed in _peers.Keys.Where(id => !found.Contains(id)).ToList())
        {
            LootopiaPeerReplica replica = _peers[departed];
            _peers.Remove(departed);
            GameObject.Destroy(replica.Proxy);
            PeerRemoved?.Invoke(departed);
        }
    }

    private LootopiaPeerReplica SpawnReplica(LootopiaPeerState peer)
    {
        GameObject proxy;
        if (RemoteAvatarTemplate is not null)
        {
            proxy = GameObject.Instantiate(RemoteAvatarTemplate);
            proxy.Name = $"LootopiaPeer[{peer.Name}]";
            if (proxy.GetComponent<LootopiaRemoteAvatar>() is null)
            {
                proxy.AddComponent(new LootopiaRemoteAvatar());
            }
        }
        else
        {
            proxy = new GameObject($"LootopiaPeer[{peer.Name}]");
            GameObject?.scene?.AddGameObject(proxy);
        }

        LootopiaPeerReplica replica = new(peer.Id, peer, proxy);
        proxy.Transform.WorldPosition = replica.TargetPosition;
        proxy.Transform.Rotation = Quaternion.CreateFromAxisAngle(
            Vector3.UnitY, replica.SmoothedFace + MathF.PI);
        proxy.GetComponent<LootopiaRemoteAvatar>()?.Bind(replica);
        return replica;
    }

    // ------------------------------------------------------------------ peer smoothing (peers.ts tickPeers)

    private void TickPeers(float deltaTime)
    {
        float blend = 1f - MathF.Exp(-11f * deltaTime);
        foreach (LootopiaPeerReplica replica in _peers.Values)
        {
            Transform proxy = replica.Proxy.Transform;
            Vector3 before = proxy.WorldPosition;
            proxy.WorldPosition = before + ((replica.TargetPosition - before) * blend);
            replica.InferredSpeed = deltaTime > 0f
                ? Vector3.Distance(before, proxy.WorldPosition) / deltaTime
                : 0f;

            float velocity = replica.YawVelocity;
            replica.SmoothedFace = LootopiaAngles.SmoothDampAngle(
                replica.SmoothedFace, replica.Latest.Face, ref velocity, 0.12f, deltaTime);
            replica.YawVelocity = velocity;
            // Lootopia yaw 0 faces +Z; Overcore yaw 0 faces −Z — the half-turn between conventions.
            proxy.Rotation = Quaternion.CreateFromAxisAngle(
                Vector3.UnitY, replica.SmoothedFace + MathF.PI);
        }
    }
}
