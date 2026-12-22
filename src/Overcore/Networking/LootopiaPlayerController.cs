using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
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
/// order does not matter. Movement assumes the flat island top at y=0 (the builder's world).
/// </summary>
public class LootopiaPlayerController : Script
{
    public const float WalkSpeed = 8f;
    public const float SprintSpeed = 12.5f;
    public const float AimSpeed = 4.2f;
    public const float CrouchSpeed = 3.8f;
    public const float SlideSpeed = 14.5f;
    public const float SlideDuration = 0.72f;
    public const float Gravity = 22f;
    public const float JumpVelocity = 8.8f;
    public const float IslandBound = 78f;
    public const float EyeHeight = 1.08f;

    [Range(0.0005f, 0.02f, 0.0001f)]
    public float MouseSensitivity { get; set; } = 0.0022f;

    public float HipCameraDistance { get; set; } = 4.4f;

    public float AimCameraDistance { get; set; } = 2.0f;

    public float CameraHeight { get; set; } = 1.7f;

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

    private LootopiaMatch? _match;
    private LootopiaSession? _session;
    private GameObject? _cameraObject;
    private Minimap? _minimap;
    private LootopiaStormWall? _stormWall;
    private List<LootopiaTarget> _targets = [];
    private readonly HashSet<string> _markerIds = [];

    private float _yaw;
    private float _pitch = -0.08f;
    private Vector2 _velocity;
    private float _velocityY;
    private bool _grounded = true;
    private bool _crouchToggled;
    private float _slideTimer;
    private Vector2 _slideDirection;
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
        _pitch = Math.Clamp(_pitch - mouse.Y * MouseSensitivity, -1.35f, 1.35f);

        float cosPitch = MathF.Cos(_pitch);
        var forward3 = new Vector3(MathF.Sin(_yaw) * cosPitch, MathF.Sin(_pitch), MathF.Cos(_yaw) * cosPitch);
        var forwardFlat = new Vector2(MathF.Sin(_yaw), MathF.Cos(_yaw));
        var rightFlat = new Vector2(-MathF.Cos(_yaw), MathF.Sin(_yaw));

        // --- movement tiers ---
        float inputX = (Input.IsKeyDown(Key.D) ? 1f : 0f) - (Input.IsKeyDown(Key.A) ? 1f : 0f);
        float inputZ = (Input.IsKeyDown(Key.W) ? 1f : 0f) - (Input.IsKeyDown(Key.S) ? 1f : 0f);
        bool shift = Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight);
        bool aiming = Input.IsMouseButtonDown(MouseButton.Right);
        bool sliding = _slideTimer > 0f;
        bool crouched = _crouchToggled || sliding;
        bool sprinting = shift && (inputX != 0f || inputZ != 0f) && !crouched && !aiming;
        if (sliding)
        {
            aiming = false;
        }

        if ((Input.WasKeyPressed(Key.ControlLeft) || Input.WasKeyPressed(Key.ControlRight)) && _match.Active)
        {
            if (shift && _grounded && !sliding)
            {
                _slideTimer = SlideDuration;
                _slideDirection = forwardFlat;
            }
            else
            {
                _crouchToggled = !_crouchToggled;
            }
        }

        if (_slideTimer > 0f)
        {
            _slideTimer = Math.Max(0f, _slideTimer - deltaTime);
            sliding = _slideTimer > 0f;
            crouched = _crouchToggled || sliding;
        }

        Vector2 moveDir = Vector2.Zero;
        if (inputX != 0f || inputZ != 0f)
        {
            Vector2 input = Vector2.Normalize(new Vector2(inputX, inputZ));
            moveDir = (rightFlat * input.X) + (forwardFlat * input.Y);
        }

        float speed = MoveSpeed(sliding, crouched, sprinting, aiming);
        Vector2 desired = sliding ? _slideDirection * SlideSpeed : moveDir * speed;
        _velocity = Accelerate(_velocity, desired, deltaTime, sliding);
        if (inputX == 0f && inputZ == 0f && !sliding && _velocity.Length() < 0.35f)
        {
            _velocity = Vector2.Zero;
        }

        Vector3 position = Transform.WorldPosition;
        position.X += _velocity.X * deltaTime;
        position.Z += _velocity.Y * deltaTime;

        if (Input.WasKeyPressed(Key.Space) && _grounded && _match.Active)
        {
            _velocityY = JumpVelocity;
            _grounded = false;
        }

        (position.Y, _velocityY, _grounded) = IntegrateVertical(position.Y, _velocityY, deltaTime, _grounded);

        float radius = MathF.Sqrt(position.X * position.X + position.Z * position.Z);
        if (radius > IslandBound)
        {
            float scale = IslandBound / radius;
            position.X *= scale;
            position.Z *= scale;
        }

        Transform.WorldPosition = position;
        Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yaw + MathF.PI);

        // --- camera rig ---
        if (_cameraObject is not null)
        {
            float distance = aiming ? AimCameraDistance : HipCameraDistance;
            Vector3 camPos = position + new Vector3(0f, CameraHeight, 0f) - (forward3 * distance);
            camPos.Y = Math.Max(camPos.Y, 0.4f);
            _cameraObject.Transform.WorldPosition = camPos;
            _cameraObject.Transform.WorldRotation = LookRotation(forward3);
        }

        // --- actions + session feed ---
        if (_match.Active)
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

        // Readouts for rigs/avatars posing this body (the same values fed to the session below).
        CurrentVelocity = new Vector3(_velocity.X, _velocityY, _velocity.Y);
        CurrentAimDirection = forward3;
        IsAimingNow = aiming;
        IsCrouchedNow = crouched;
        IsSlidingNow = sliding;
        IsAirborneNow = !_grounded;

        if (_session is not null)
        {
            _session.AimDirection = forward3;
            _session.LocalCrouched = crouched;
            _session.LocalSliding = sliding;
            _session.LocalAiming = aiming;
            _session.LocalAirborne = !_grounded;
        }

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
    }

    /// <summary>Lootopia's movement-tier expression, in its own priority order.</summary>
    public static float MoveSpeed(bool sliding, bool crouched, bool sprinting, bool aiming) =>
        sliding ? SlideSpeed
        : crouched ? CrouchSpeed
        : sprinting ? SprintSpeed
        : aiming ? AimSpeed
        : WalkSpeed;

    /// <summary>Exponential velocity approach (rate 9/s, 14/s while sliding), as in movePlayer.</summary>
    public static Vector2 Accelerate(Vector2 current, Vector2 desired, float deltaTime, bool sliding)
    {
        float blend = 1f - MathF.Exp(-(sliding ? 14f : 9f) * deltaTime);
        return current + ((desired - current) * blend);
    }

    /// <summary>Gravity integration with the flat-island ground plane at y=0.</summary>
    public static (float Y, float VelocityY, bool Grounded) IntegrateVertical(float y, float velocityY, float deltaTime, bool grounded)
    {
        if (grounded && velocityY <= 0f && y <= 0f)
        {
            return (0f, 0f, true);
        }

        velocityY -= Gravity * deltaTime;
        y += velocityY * deltaTime;
        return y <= 0f ? (0f, 0f, true) : (y, velocityY, false);
    }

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

        if (_session is null)
        {
            return;
        }

        var current = new HashSet<string>();
        foreach ((string id, LootopiaPeerReplica replica) in _session.Peers)
        {
            current.Add(id);
            Vector3 color = replica.Latest.Alive ? new Vector3(0.35f, 1f, 0.45f) : new Vector3(0.45f, 0.45f, 0.45f);
            _minimap.SetMarker(id, replica.TargetPosition, color);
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
        _session ??= GameObject?.GetComponent<LootopiaSession>() ?? LootopiaSession.Instance;
        if (_cameraObject is null)
        {
            _cameraObject = FindSceneObject<Camera>("Camera")?.GameObject;
        }

        _minimap ??= FindSceneObject<Minimap>(null);
        _stormWall ??= FindSceneObject<LootopiaStormWall>(null);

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
