using Overcore.Components;
using Overcore.Netcode;

namespace Overcore.Networking;

/// <summary>One tick of a Lootopia player, run identically by the client predicting it and the server.</summary>
public static class LootopiaSimulation
{
    /// <param name="fired">True when a shot leaves on this tick.</param>
    public static LootopiaMovementState Step(
        LootopiaMovementState state, in PlayerCommand command, float deltaTime, CharacterController? body,
        out bool fired)
    {
        fired = false;
        if (state.Dead)
        {
            if (body is not null) body.Transform.WorldPosition = state.Position;
            return state;
        }

        state = LootopiaMovement.Step(state, command, deltaTime, body);
        fired = LootopiaWeapons.Step(ref state.Arsenal, command, deltaTime);
        return state;
    }
}
