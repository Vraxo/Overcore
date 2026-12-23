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

    public static LootopiaMovementState At(Vector3 position) => new() { Position = position, Grounded = position.Y <= 0f };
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

    public static LootopiaMovementState Step(LootopiaMovementState state, in PlayerCommand command, float deltaTime)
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

        state.Position.X += state.Velocity.X * deltaTime;
        state.Position.Z += state.Velocity.Y * deltaTime;

        if (command.Has(PlayerButtons.Jump) && state.Grounded)
        {
            state.VerticalVelocity = JumpVelocity;
            state.Grounded = false;
        }

        (state.Position.Y, state.VerticalVelocity, state.Grounded) =
            IntegrateVertical(state.Position.Y, state.VerticalVelocity, deltaTime, state.Grounded);

        float radius = MathF.Sqrt((state.Position.X * state.Position.X) + (state.Position.Z * state.Position.Z));
        if (radius > IslandBound)
        {
            float scale = IslandBound / radius;
            state.Position.X *= scale;
            state.Position.Z *= scale;
        }

        state.Aiming = aiming;
        state.Crouched = crouched;
        state.Sliding = sliding;
        return state;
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
}
