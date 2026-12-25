using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// What a remote player is doing, as the client was told it: the pose flags from their last snapshot and the
/// horizontal movement worked out from where their avatar has been drawn.
/// </summary>
/// <remarks>
/// <para>
/// Another player's velocity is not on the wire. The snapshot carries where they are and which pose flags are set
/// (<see cref="LootopiaStateCodec"/>), so a client that wants to animate them has to read the movement off the
/// positions it is already drawing — which is honest, because that is exactly the movement a viewer sees.
/// </para>
/// <para>
/// The derived speed is refused above <see cref="TeleportSpeed"/>. A respawn is a jump in position, not a sprint:
/// without that guard every respawn would play a frame of the sprint cycle at sixty metres a second, and the one thing
/// an animation system must never do to a spectator is make them look like they are glitching.
/// </para>
/// </remarks>
public sealed class LootopiaRemoteActor : Script, Netcode.IClientOnly
{
    /// <summary>A frame that covers more than this much ground is a teleport, not movement.</summary>
    public const float TeleportSpeed = 30f;

    private Vector3 _lastPosition;
    private bool _hasPosition;

    /// <summary>Horizontal speed in metres per second, from the drawn positions.</summary>
    public float Speed { get; private set; }

    /// <summary>Horizontal direction of travel in world space as (X, Z); zero when standing still.</summary>
    public Vector2 Direction { get; private set; }

    /// <summary>Whether their last state said they were aiming.</summary>
    public bool Aiming { get; private set; }

    /// <summary>Whether their last state said they were crouched.</summary>
    public bool Crouched { get; private set; }

    /// <summary>Whether their last state said they were sliding.</summary>
    public bool Sliding { get; private set; }

    /// <summary>Whether their last state said they were off the ground.</summary>
    public bool Airborne { get; private set; }

    /// <summary>Whether their last state said they were eliminated.</summary>
    public bool Dead { get; private set; }

    /// <summary>Takes the pose flags out of a player's snapshot state.</summary>
    /// <param name="state">The state the server sent for this player.</param>
    /// <remarks>
    /// Only the flags are used. The snapshot's velocity is not transmitted, so a state read off the wire has a zero
    /// one — using it would animate every remote player as standing still while they slid past.
    /// </remarks>
    public void Show(in LootopiaMovementState state)
    {
        Aiming = state.Aiming;
        Crouched = state.Crouched;
        Sliding = state.Sliding;
        Airborne = !state.Grounded;
        Dead = state.Dead;
    }

    /// <summary>
    /// Feeds the position the avatar has just been drawn at, and derives the movement from the step it took.
    /// </summary>
    /// <param name="position">Where the avatar is now, in world space.</param>
    /// <param name="deltaTime">Seconds since the previous call. Zero or less leaves the movement unchanged.</param>
    public void ShowPosition(Vector3 position, float deltaTime)
    {
        if (_hasPosition && deltaTime > 0f)
        {
            Vector3 step = position - _lastPosition;
            step.Y = 0f;
            float distance = step.Length();
            float speed = distance / deltaTime;

            if (speed > TeleportSpeed)
            {
                // A respawn or a correction, not a sprint.
                Speed = 0f;
                Direction = Vector2.Zero;
            }
            else
            {
                Speed = speed;
                Direction = distance > 1e-4f ? new Vector2(step.X, step.Z) / distance : Vector2.Zero;
            }
        }

        _lastPosition = position;
        _hasPosition = true;
    }

    /// <summary>Forgets the last position, so the next one starts a fresh measurement rather than a step.</summary>
    /// <remarks>
    /// The speed goes with it. A step is only a speed relative to the previous place, so with no previous place the
    /// honest reading is that this player is not known to be moving — not the speed they were moving at when whatever
    /// made them forget happened.
    /// </remarks>
    public void ForgetPosition()
    {
        _hasPosition = false;
        Speed = 0f;
        Direction = Vector2.Zero;
    }
}
