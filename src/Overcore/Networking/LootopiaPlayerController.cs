using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The Lootopia player controller: third-person mouse-look camera, tiered movement
/// (walk 8 / sprint 12.5 / ADS 4.2 / crouch 3.8 / slide 14.5 m/s, jump 8.8 under gravity 22,
/// island bound 78 m), and the match inputs — LMB fire, RMB aim, R reload, 1/2/3 weapons,
/// E pickup, Ctrl crouch-toggle/slide, M map. It drives the session's local fields, feeds
/// the minimap/storm wall from match state, and fires through <see cref="LootopiaMatch"/>
/// along the camera direction. Lives on the player object beside the match/session the
/// <see cref="LootopiaIslandBuilder"/> wires up; everything is resolved lazily so start
/// order does not matter. Movement collides with the builder's world through a <see cref="CharacterController"/>.
/// </summary>
public class LootopiaPlayerController : Script, IClientOnly
{
    public const float WalkSpeed = LootopiaMovement.WalkSpeed;
    public const float SprintSpeed = LootopiaMovement.SprintSpeed;
    public const float AimSpeed = LootopiaMovement.AimSpeed;
    public const float CrouchSpeed = LootopiaMovement.CrouchSpeed;
    public const float SlideSpeed = LootopiaMovement.SlideSpeed;
    public const float SlideDuration = LootopiaMovement.SlideDuration;
    public const float Gravity = LootopiaMovement.Gravity;
    public const float JumpVelocity = LootopiaMovement.JumpVelocity;
    public const float IslandBound = LootopiaMovement.IslandBound;
    public const float EyeHeight = 1.08f;

    /// <summary>Movement ticks per second; the server must run at the same rate.</summary>
    public const int TickRate = 60;

    /// <summary>
    /// The look sensitivity the template runs at, before the menu's multiplier — Lootopia's own 0.0022 radians per
    /// pixel.
    /// </summary>
    public const float DefaultMouseSensitivity = 0.0022f;

    /// <summary>Look sensitivity in radians per pixel; the menu scales <see cref="DefaultMouseSensitivity"/>.</summary>
    [Range(0.0005f, 0.02f, 0.0001f)]
    public float MouseSensitivity { get; set; } = DefaultMouseSensitivity;

    public float HipCameraDistance { get; set; } = LootopiaWeapons.HipCameraDistance;

    public float AimCameraDistance { get; set; } = LootopiaWeapons.AimCameraDistance;

    public float CameraHeight { get; set; } = LootopiaWeapons.CameraHeight;

    /// <summary>World velocity after the last <see cref="Update"/> (movement tiers + jump arc). Read by rigs/avatars posing the body.</summary>
    public Vector3 CurrentVelocity { get; private set; }

    /// <summary>Camera aim direction (unit, pitched) from the last <see cref="Update"/> — the same vector shots are fired along.</summary>
    public Vector3 CurrentAimDirection { get; private set; } = new(0f, 0f, -1f);

    /// <summary>True while aiming (RMB) after the last <see cref="Update"/> (forced off while sliding, as in the store).</summary>
    public bool IsAimingNow { get; private set; }

    /// <summary>True after the last <see cref="Update"/> while crouch-toggled or sliding.</summary>
    public bool IsCrouchedNow { get; private set; }

    /// <summary>True after the last <see cref="Update"/> while a slide is running.</summary>
    public bool IsSlidingNow { get; private set; }

    /// <summary>True after the last <see cref="Update"/> while off the ground (jumping/falling).</summary>
    public bool IsAirborneNow { get; private set; }

    /// <summary>
    /// Set while playing on a server: weapons follow the prediction and combat is the server's to judge.
    /// </summary>
    public bool ServerOwned { get; set; }

    /// <summary>
    /// The player being watched after elimination: the camera circles them, not us. Null to watch ourselves.
    /// </summary>
    public GameObject? Spectating { get; set; }

    /// <summary>The server tick other players are being drawn at, sent with each command for lag compensation.</summary>
    public double ViewTick { get; set; }

    /// <summary>Raised with each command after it has been simulated here, one per movement tick.</summary>
    public event Action<PlayerCommand>? CommandSimulated;

    /// <summary>Puts the player somewhere else, at rest.</summary>
    public void Respawn(Vector3 position)
    {
        _state = LootopiaMovementState.At(position);
        _previousPosition = position;
        _lastDrawn = position;
        Transform.WorldPosition = position;
        _prediction.Clear();
        _correction = Vector3.Zero;
    }

    /// <summary>Multiplies the time fed to the movement clock, to stay in step with a server.</summary>
    public float TickScale { get; set; } = 1f;

    /// <summary>How many times a server has overruled where this player is.</summary>
    public int Corrections => _prediction.Corrections;

    /// <summary>
    /// Takes the server's state for this player as of one of its commands, replaying the newer ones if it was not
    /// what was predicted. A small correction is blended in over a few frames.
    /// </summary>
    public void Reconcile(uint acknowledged, in LootopiaMovementState server)
    {
        CharacterController body = LootopiaMovement.Body(GameObject!);
        float interval = (float)_clock.Interval;
        // Replaying moves the body, which is this object, so put it back where it was drawn afterwards.
        Vector3 drawn = Transform.WorldPosition;
        Vector3 before = _state.Position;
        if (_prediction.Reconcile(
            acknowledged, server, ref _state, (state, command) => LootopiaSimulation.Step(state, command, interval, body, out _)))
        {
            Vector3 moved = _state.Position - before;
            _previousPosition += moved;
            _correction = moved.Length() > SnapDistance ? Vector3.Zero : _correction - moved;
        }

        Transform.WorldPosition = drawn;
    }

    // The tracer of a predicted shot, drawn at once. Whether it hit is for the server to say.
    private void ShowShot(in PlayerCommand command)
    {
        (_, Vector3 direction) = LootopiaWeapons.Ray(_state.Position, command.Yaw, command.Pitch, _state.Aiming);
        Vector3 muzzle = _state.Position + new Vector3(0f, 1.35f, 0f) + (direction * 0.9f);
        _match!.ShowShot(new LootopiaShotInfo(_state.Arsenal.Weapon, muzzle, direction, 12f, false, null));
    }

    // Beyond this a correction is a teleport, not something to glide through.
    private const float SnapDistance = 3f;

    private readonly LootopiaPrediction _prediction = new();
    // Where the player is drawn relative to where they are, fading to nothing after a correction.
    private Vector3 _correction;

    private LootopiaMatch? _match;
    private GameObject? _cameraObject;
    private Minimap? _minimap;
    private LootopiaStormWall? _stormWall;
    private SceneStorm? _storm;
    private List<LootopiaTarget> _targets = [];
    private readonly HashSet<string> _markerIds = [];

    private float _yaw;
    private float _pitch = -0.08f;
    private readonly FixedTickClock _clock = new(TickRate);
    private LootopiaMovementState _state = new() { Grounded = true };
    private Vector3 _previousPosition;
    private Vector3? _lastDrawn;
    private PlayerButtons _presses;
    private uint _commandTick;
    private bool _started;
    private bool _mapOpen = true;

    public override void Update(float deltaTime)
    {
        ResolveReferences();
        if (_match is null || GameObject is null)
        {
            return;
        }

        if (!_started)
        {
            _started = true;
            if (!_match.Active && !_match.Finished)
            {
                _match.StartMatch();
            }
        }

        // --- look (Lootopia convention: yaw from +Z, pitch up positive) ---
        Vector2 mouse = Input.MouseDelta;
        _yaw -= mouse.X * MouseSensitivity;
        _pitch = Math.Clamp(_pitch - mouse.Y * MouseSensitivity, -PlayerCommand.MaxPitch, PlayerCommand.MaxPitch);

        float cosPitch = MathF.Cos(_pitch);
        var forward3 = new Vector3(MathF.Sin(_yaw) * cosPitch, MathF.Sin(_pitch), MathF.Cos(_yaw) * cosPitch);
        var rightFlat = new Vector2(-MathF.Cos(_yaw), MathF.Sin(_yaw));
        bool aiming = Input.IsMouseButtonDown(MouseButton.Right);

        // --- movement: input becomes commands, simulated at the fixed tick ---
        Vector3 position = SimulateMovement(deltaTime, aiming);
        aiming = aiming && !_state.Sliding;
        Transform.WorldPosition = position;
        _lastDrawn = Transform.WorldPosition;
        Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw + MathF.PI);

        // --- camera rig ---
        if (_cameraObject is not null)
        {
            float distance = aiming ? AimCameraDistance : HipCameraDistance;
            Vector3 focus = Spectating?.Transform.WorldPosition ?? position;
            Vector3 camPos = focus + new Vector3(0f, CameraHeight, 0f) - (forward3 * distance);
            camPos.Y = Math.Max(camPos.Y, 0.4f);
            _cameraObject.Transform.WorldPosition = camPos;
            _cameraObject.Transform.WorldRotation = LookRotation(forward3);
        }

        // --- actions + session feed ---
        if (ServerOwned)
        {
            _match.ShowArsenal(_state.Arsenal);
        }
        else if (_match.Active)
        {
            if (Input.WasKeyPressed(Key.Number1)) _match.SelectWeapon(0);
            if (Input.WasKeyPressed(Key.Number2)) _match.SelectWeapon(1);
            if (Input.WasKeyPressed(Key.Number3)) _match.SelectWeapon(2);
            if (Input.WasKeyPressed(Key.R)) _match.Reload();
            if (Input.WasKeyPressed(Key.E)) _match.TryCollectPickup(position);

            if (Input.IsMouseButtonDown(MouseButton.Left))
            {
                if (_match.Weapon == 2)
                {
                    _match.UsePotion();
                }
                else
                {
                    Vector3 eye = position + new Vector3(0f, EyeHeight, 0f);
                    Vector3 muzzle = position + new Vector3(0f, 1.35f, 0f) + (forward3 * 0.9f)
                        + new Vector3(rightFlat.X, 0f, rightFlat.Y) * 0.22f;
                    _match.TryFire(eye, forward3, muzzle, aiming, _targets);
                }
            }
        }

        // Readouts for rigs/avatars posing this body (velocity, aim and pose).
        bool crouched = _state.Crouched;
        bool sliding = _state.Sliding;
        CurrentVelocity = new Vector3(_state.Velocity.X, _state.VerticalVelocity, _state.Velocity.Y);
        CurrentAimDirection = forward3;
        IsAimingNow = aiming;
        IsCrouchedNow = crouched;
        IsSlidingNow = sliding;
        IsAirborneNow = !_state.Grounded;

        if (Input.WasKeyPressed(Key.M) && _minimap?.GameObject is not null)
        {
            _mapOpen = !_mapOpen;
            _minimap.GameObject.SetActive(_mapOpen);
        }

        FeedMinimap(position);
        if (_stormWall is not null)
        {
            _stormWall.Radius = _match.StormRadius;
        }
        if (_storm is not null)
        {
            _storm.EyeRadius = _match.StormRadius;
            _storm.Center = new Vector2(LootopiaMatch.StormCenter.X, LootopiaMatch.StormCenter.Z);
        }
    }

    /// <summary>
    /// Samples the keyboard into one <see cref="PlayerCommand"/> per tick and runs the shared movement rules on
    /// it. Returns where to draw the player: between the last two ticks, so motion stays smooth at any frame rate.
    /// </summary>
    private Vector3 SimulateMovement(float deltaTime, bool aiming)
    {
        Vector3 current = Transform.WorldPosition;
        if (_lastDrawn != current)
        {
            // First frame, or something else moved the player (a spawn or teleport): carry on from there.
            _state.Position = current;
            _previousPosition = current;
        }

        // A press can fall between two ticks, so it is held until a tick takes it.
        if (_match!.Active)
        {
            if (Input.WasKeyPressed(Key.Space)) _presses |= PlayerButtons.Jump;
            if (Input.WasKeyPressed(Key.ControlLeft) || Input.WasKeyPressed(Key.ControlRight)) _presses |= PlayerButtons.Crouch;
            if (Input.WasKeyPressed(Key.R)) _presses |= PlayerButtons.Reload;
            if (Input.WasKeyPressed(Key.E)) _presses |= PlayerButtons.Use;
            if (Input.WasKeyPressed(Key.Number1)) _presses |= PlayerButtons.Weapon1;
            if (Input.WasKeyPressed(Key.Number2)) _presses |= PlayerButtons.Weapon2;
            if (Input.WasKeyPressed(Key.Number3)) _presses |= PlayerButtons.Weapon3;
        }

        PlayerButtons held = PlayerButtons.None;
        if (Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight)) held |= PlayerButtons.Sprint;
        if (aiming) held |= PlayerButtons.Aim;
        if (Input.IsMouseButtonDown(MouseButton.Left)) held |= PlayerButtons.Fire;

        sbyte moveX = PlayerCommand.Axis((Input.IsKeyDown(Key.D) ? 1f : 0f) - (Input.IsKeyDown(Key.A) ? 1f : 0f));
        sbyte moveY = PlayerCommand.Axis((Input.IsKeyDown(Key.W) ? 1f : 0f) - (Input.IsKeyDown(Key.S) ? 1f : 0f));

        CharacterController body = LootopiaMovement.Body(GameObject!);
        for (int ticks = _clock.Advance(deltaTime * TickScale); ticks > 0; ticks--)
        {
            double view = Math.Max(0.0, ViewTick);
            var command = new PlayerCommand(
                ++_commandTick, moveX, moveY, _yaw, _pitch, held | _presses,
                (uint)view, (byte)((view - Math.Floor(view)) * 256.0));
            _presses = PlayerButtons.None;
            _previousPosition = _state.Position;
            _state = LootopiaSimulation.Step(_state, command, (float)_clock.Interval, body, out bool fired);
            if (fired && ServerOwned) ShowShot(command);
            _prediction.Record(command, _state);
            CommandSimulated?.Invoke(command);
        }

        _correction *= MathF.Exp(-12f * deltaTime);
        return Vector3.Lerp(_previousPosition, _state.Position, Math.Clamp(_clock.Alpha, 0f, 1f)) + _correction;
    }

    /// <summary>Lootopia's movement-tier expression, in its own priority order.</summary>
    public static float MoveSpeed(bool sliding, bool crouched, bool sprinting, bool aiming) =>
        LootopiaMovement.MoveSpeed(sliding, crouched, sprinting, aiming);

    /// <summary>Exponential velocity approach (rate 9/s, 14/s while sliding), as in movePlayer.</summary>
    public static Vector2 Accelerate(Vector2 current, Vector2 desired, float deltaTime, bool sliding) =>
        LootopiaMovement.Accelerate(current, desired, deltaTime, sliding);

    /// <summary>Gravity integration with the flat-island ground plane at y=0.</summary>
    public static (float Y, float VelocityY, bool Grounded) IntegrateVertical(float y, float velocityY, float deltaTime, bool grounded) =>
        LootopiaMovement.IntegrateVertical(y, velocityY, deltaTime, grounded);

    /// <summary>World rotation looking along <paramref name="forward"/> with world-up held.</summary>
    public static Quaternion LookRotation(Vector3 forward)
    {
        Vector3 backward = -Vector3.Normalize(forward);
        Vector3 right = Vector3.Cross(Vector3.UnitY, backward);
        if (right.LengthSquared() < 1e-10f)
        {
            right = Vector3.Cross(Vector3.UnitZ, backward);
        }

        right = Vector3.Normalize(right);
        Vector3 up = Vector3.Cross(backward, right);

        var matrix = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            backward.X, backward.Y, backward.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.CreateFromRotationMatrix(matrix);
    }

    private void FeedMinimap(Vector3 position)
    {
        if (_minimap is null || _match is null)
        {
            return;
        }

        _minimap.LocalPlayerWorld = position;
        _minimap.StormCenter = LootopiaMatch.StormCenter;
        _minimap.StormRadius = _match.StormRadius;

        // Team-mates are marked apart, which is the only place a side is visible in this build.
        LootopiaOnline? online = GameObject!.GetComponent<LootopiaOnline>();
        var current = new HashSet<string>();
        foreach ((int id, GameObject avatar) in online?.Others ?? new Dictionary<int, GameObject>())
        {
            string marker = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            current.Add(marker);
            bool teamMate = online is { SelfId: > 0 } && LootopiaTeams.Together(online.Playlist, online.SelfId, id);
            // Cyan for a team-mate, red for anybody else, grey for a player who has left — one palette, shared with
            // the tint on the bodies and the markers over their heads.
            Vector3 color = LootopiaSideColours.Enemy;
            if (!avatar.ActiveSelf)
            {
                color = LootopiaSideColours.Left;
            }
            else if (teamMate)
            {
                color = LootopiaSideColours.TeamMate;
            }

            _minimap.SetMarker(marker, avatar.Transform.WorldPosition, color);
        }

        foreach (string stale in _markerIds)
        {
            if (!current.Contains(stale))
            {
                _minimap.RemoveMarker(stale);
            }
        }

        _markerIds.Clear();
        _markerIds.UnionWith(current);
    }

    private void ResolveReferences()
    {
        _match ??= GameObject?.GetComponent<LootopiaMatch>();
        if (_cameraObject is null)
        {
            _cameraObject = FindSceneObject<Camera>("Camera")?.GameObject;
        }

        _minimap ??= FindSceneObject<Minimap>(null);
        _stormWall ??= FindSceneObject<LootopiaStormWall>(null);
        _storm ??= FindSceneObject<SceneStorm>(null);

        if (_targets.Count == 0 && GameObject?.scene is { } scene)
        {
            foreach (GameObject go in scene.GameObjects)
            {
                foreach (LootopiaTargetDummy dummy in go.GetComponentsInChildren<LootopiaTargetDummy>())
                {
                    _targets.Add(dummy.Target);
                }
            }
        }
    }

    private T? FindSceneObject<T>(string? objectName) where T : Component
    {
        if (GameObject?.scene is not { } scene)
        {
            return null;
        }

        foreach (GameObject go in scene.GameObjects)
        {
            if (objectName is not null)
            {
                if (go.Name == objectName && go.GetComponent<T>() is { } named)
                {
                    return named;
                }

                continue;
            }

            if (go.GetComponent<T>() is { } component)
            {
                return component;
            }

            if (go.GetComponentInChildren<T>() is { } child)
            {
                return child;
            }
        }

        return null;
    }
}
