using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>Everything Lootopia movement carries from one tick to the next.</summary>
public record struct LootopiaMovementState
{
    public Vector3 Position;

    /// <summary>Horizontal velocity: X is world X, Y is world Z.</summary>
    public Vector2 Velocity;

    public float VerticalVelocity;
    public bool Grounded;
    public bool CrouchToggled;
    public float SlideTimer;
    public Vector2 SlideDirection;

    // How the last tick ended up, for animation.
    public bool Aiming;
    public bool Crouched;
    public bool Sliding;

    /// <summary>Eliminated and waiting to come back: the player cannot act.</summary>
    public bool Dead;

    public LootopiaArsenal Arsenal;

    public static LootopiaMovementState At(Vector3 position) =>
        new() { Position = position, Grounded = position.Y <= 0f, Arsenal = LootopiaArsenal.Full };
}

/// <summary>
/// Lootopia's movement rules as one function of (state, command, step). The client and the server both call this,
/// which is what will let the client predict and the server correct it.
/// </summary>
public static class LootopiaMovement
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
    public const float BodyRadius = 0.42f;
    public const float StandHeight = 1.8f;
    public const float CrouchHeight = 1.3f;
    public const float SlideHeight = 1.05f;

    // How far below the feet counts as still standing on it, so that running downhill does not become a series of
    // small falls. A sliding player on the steepest mountain drops about 0.27 m a tick.
    private const float GroundSnap = 0.35f;

    /// <summary>
    /// The capsule a Lootopia player collides with, added to <paramref name="player"/> if it has none. Players do
    /// not block each other. Limits follow Lootopia: 0.6 m autostep and slopes up to 0.9 rad.
    /// </summary>
    public static CharacterController Body(GameObject player) =>
        player.GetComponent<CharacterController>() ?? player.AddComponent(new CharacterController
        {
            Radius = BodyRadius,
            Height = StandHeight,
            Center = new Vector3(0f, StandHeight / 2f, 0f),
            SkinWidth = 0.01f,
            StepOffset = 0.6f,
            SlopeLimit = 0.9f * (180f / MathF.PI),
            DetectCollisions = false,
        });

    /// <param name="body">
    /// The capsule to move through the world's colliders. Without one, or with no physics world running, nothing is
    /// in the way. Either way there is ground at y=0. The body is left at the returned position.
    /// </param>
    public static LootopiaMovementState Step(
        LootopiaMovementState state, in PlayerCommand command, float deltaTime, CharacterController? body = null)
    {
        var forward = new Vector2(MathF.Sin(command.Yaw), MathF.Cos(command.Yaw));
        var right = new Vector2(-MathF.Cos(command.Yaw), MathF.Sin(command.Yaw));

        Vector2 input = command.Move;
        bool moving = input != Vector2.Zero;
        bool shift = command.Has(PlayerButtons.Sprint);
        bool sliding = state.SlideTimer > 0f;
        bool aiming = command.Has(PlayerButtons.Aim) && !sliding;

        if (command.Has(PlayerButtons.Crouch))
        {
            if (shift && state.Grounded && !sliding)
            {
                state.SlideTimer = SlideDuration;
                state.SlideDirection = forward;
            }
            else
            {
                state.CrouchToggled = !state.CrouchToggled;
            }
        }

        if (state.SlideTimer > 0f)
        {
            state.SlideTimer = Math.Max(0f, state.SlideTimer - deltaTime);
            sliding = state.SlideTimer > 0f;
        }

        bool crouched = state.CrouchToggled || sliding;
        bool sprinting = shift && moving && !crouched && !aiming;

        Vector2 direction = Vector2.Zero;
        if (moving)
        {
            Vector2 stick = Vector2.Normalize(input);
            direction = (right * stick.X) + (forward * stick.Y);
        }

        Vector2 desired = sliding
            ? state.SlideDirection * SlideSpeed
            : direction * MoveSpeed(sliding, crouched, sprinting, aiming);
        state.Velocity = Accelerate(state.Velocity, desired, deltaTime, sliding);
        if (!moving && !sliding && state.Velocity.Length() < 0.35f)
        {
            state.Velocity = Vector2.Zero;
        }

        bool jumping = command.Has(PlayerButtons.Jump) && state.Grounded;
        if (jumping)
        {
            state.VerticalVelocity = JumpVelocity;
            state.Grounded = false;
        }

        Vector3 travel = new(state.Velocity.X * deltaTime, 0f, state.Velocity.Y * deltaTime);
        if (body is { IsRegistered: true })
        {
            Resize(body, sliding ? SlideHeight : crouched ? CrouchHeight : StandHeight);
            MoveThroughWorld(ref state, body, travel, deltaTime);
        }
        else
        {
            state.Position += travel;
            (state.Position.Y, state.VerticalVelocity, state.Grounded) =
                IntegrateVertical(state.Position.Y, state.VerticalVelocity, deltaTime, state.Grounded);
        }

        float radius = MathF.Sqrt((state.Position.X * state.Position.X) + (state.Position.Z * state.Position.Z));
        if (radius > IslandBound)
        {
            float scale = IslandBound / radius;
            state.Position.X *= scale;
            state.Position.Z *= scale;
        }

        if (body is not null)
        {
            body.Transform.WorldPosition = state.Position;
        }

        state.Aiming = aiming;
        state.Crouched = crouched;
        state.Sliding = sliding;
        return state;
    }

    private static void Resize(CharacterController body, float height)
    {
        // Each setter rebuilds the physics shape, so only touch them on a change of stance.
        if (body.Height == height) return;

        body.Height = height;
        body.Center = new Vector3(0f, height / 2f, 0f);
    }

    private static void MoveThroughWorld(
        ref LootopiaMovementState state, CharacterController body, Vector3 travel, float deltaTime)
    {
        body.Transform.WorldPosition = state.Position;
        if (state.Grounded)
        {
            body.Move(travel);
            state.Grounded = TrySettle(body, GroundSnap);
            state.VerticalVelocity = 0f;
        }
        else
        {
            state.VerticalVelocity -= Gravity * deltaTime;
            travel.Y = state.VerticalVelocity * deltaTime;
            CollisionFlags flags = body.Move(travel);
            if ((flags & CollisionFlags.Above) != 0 && state.VerticalVelocity > 0f)
            {
                state.VerticalVelocity = 0f;
            }

            if ((flags & CollisionFlags.Below) != 0 && state.VerticalVelocity <= 0f && TrySettle(body, 0.05f))
            {
                state.VerticalVelocity = 0f;
                state.Grounded = true;
            }
        }

        state.Position = body.Transform.WorldPosition;

        // The plane y=0 is under everything, so that a scene with no ground collider still has ground.
        if (state.Position.Y <= 0f)
        {
            state.Position.Y = 0f;
            state.VerticalVelocity = 0f;
            state.Grounded = true;
        }
    }

    /// <summary>
    /// Lowers the body onto walkable ground within <paramref name="distance"/>, or leaves it where it is. Moving
    /// straight down tells ground from a wall being brushed at the same time, or a face too steep to stand on.
    /// </summary>
    private static bool TrySettle(CharacterController body, float distance)
    {
        Vector3 before = body.Transform.WorldPosition;
        CollisionFlags flags = body.Move(-Vector3.UnitY * distance);
        if ((flags & (CollisionFlags.Below | CollisionFlags.Sides)) == CollisionFlags.Below) return true;

        body.Transform.WorldPosition = before;
        return false;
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

    /// <summary>Gravity integration over the ground plane at y=0, for when there is no physics world.</summary>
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
}
