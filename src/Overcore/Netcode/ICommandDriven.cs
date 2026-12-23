namespace Overcore.Netcode;

/// <summary>A component a player steers, one <see cref="PlayerCommand"/> per simulation tick.</summary>
public interface ICommandDriven
{
    /// <summary>The most bytes <see cref="WriteState"/> may write.</summary>
    const int MaxStateSize = 64;

    /// <summary>Writes what a client needs to know of this player and returns the number of bytes.</summary>
    int WriteState(Span<byte> destination);

    /// <summary>Writes what only this player's own client is told, at most <see cref="MaxStateSize"/> bytes.</summary>
    int WriteOwnerState(Span<byte> destination) => 0;

    /// <summary>Advances by one tick. Must depend only on the component's state, the command and the step.</summary>
    void Simulate(in PlayerCommand command, float deltaTime);

    /// <summary>Feeds the simulated state into a hash, to tell whether two runs agree.</summary>
    void HashState(ref StateHash hash);
}

/// <summary>Marks a component that only makes sense on a machine with a screen. A dedicated server disables it.</summary>
public interface IClientOnly;
