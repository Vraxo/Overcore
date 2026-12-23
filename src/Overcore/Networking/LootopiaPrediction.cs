using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// What a client needs to move at once and still obey the server: every command it has simulated and where that
/// left it. When the server's state for a command differs, the client takes the server's and simulates the newer
/// commands again on top of it.
/// </summary>
public sealed class LootopiaPrediction
{
    // Four seconds at 60 Hz, far beyond any playable round trip.
    private const int Capacity = 240;
    private const float PositionTolerance = 0.02f;
    private const float VelocityTolerance = 0.1f;

    private readonly List<(PlayerCommand Command, LootopiaMovementState State)> _history = [];

    /// <summary>How many times the server has overruled the prediction.</summary>
    public int Corrections { get; private set; }

    public void Clear() => _history.Clear();

    /// <summary>Remembers a command that has just been simulated, and its result.</summary>
    public void Record(in PlayerCommand command, in LootopiaMovementState state)
    {
        _history.Add((command, state));
        if (_history.Count > Capacity) _history.RemoveAt(0);
    }

    /// <summary>Holds the server's word against what was predicted.</summary>
    /// <param name="acknowledged">The newest command the server had simulated.</param>
    /// <param name="server">The server's state after it.</param>
    /// <param name="current">The predicted present, replaced when it was built on a wrong past.</param>
    /// <param name="step">The movement rules, to simulate the unacknowledged commands again.</param>
    /// <returns>True when <paramref name="current"/> was corrected.</returns>
    public bool Reconcile(
        uint acknowledged,
        in LootopiaMovementState server,
        ref LootopiaMovementState current,
        Func<LootopiaMovementState, PlayerCommand, LootopiaMovementState> step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (acknowledged == 0 || _history.Count == 0) return false;

        // Older entries will not be asked about again. The acknowledged one can be: a starved server repeats it.
        int stale = 0;
        while (stale < _history.Count && _history[stale].Command.Tick < acknowledged) stale++;
        _history.RemoveRange(0, stale);
        if (_history.Count == 0) return false;

        bool known = _history[0].Command.Tick == acknowledged;
        if (known && Agrees(_history[0].State, server)) return false;

        LootopiaMovementState state = server;
        if (known) _history[0] = (_history[0].Command, server);
        for (int i = known ? 1 : 0; i < _history.Count; i++)
        {
            state = step(state, _history[i].Command);
            _history[i] = (_history[i].Command, state);
        }

        current = state;
        Corrections++;
        return true;
    }

    private static bool Agrees(in LootopiaMovementState predicted, in LootopiaMovementState server) =>
        Vector3.Distance(predicted.Position, server.Position) <= PositionTolerance
        && Vector2.Distance(predicted.Velocity, server.Velocity) <= VelocityTolerance
        && MathF.Abs(predicted.VerticalVelocity - server.VerticalVelocity) <= VelocityTolerance
        && MathF.Abs(predicted.SlideTimer - server.SlideTimer) <= 0.02f
        && predicted.Grounded == server.Grounded
        && predicted.CrouchToggled == server.CrouchToggled
        && predicted.Dead == server.Dead
        && MathF.Abs(predicted.Arsenal.Cooldown - server.Arsenal.Cooldown) <= 0.02f
        && predicted.Arsenal with { Cooldown = 0f } == server.Arsenal with { Cooldown = 0f };
}
