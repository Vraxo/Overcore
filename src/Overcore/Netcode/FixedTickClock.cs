namespace Overcore.Netcode;

/// <summary>Turns uneven elapsed time into a whole number of fixed simulation ticks.</summary>
public sealed class FixedTickClock
{
    private readonly int _maxCatchUp;
    private double _accumulator;

    /// <param name="tickRate">Ticks per second.</param>
    /// <param name="maxCatchUp">
    /// The most ticks one call may return. Time beyond that is dropped, so a stall does not snowball.
    /// </param>
    public FixedTickClock(int tickRate, int maxCatchUp = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tickRate, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCatchUp, 1);
        TickRate = tickRate;
        _maxCatchUp = maxCatchUp;
    }

    public int TickRate { get; }

    public double Interval => 1.0 / TickRate;

    /// <summary>Ticks that were due but dropped because the host fell too far behind.</summary>
    public long DroppedTicks { get; private set; }

    /// <summary>How far into the next tick the clock is, 0 to 1, for interpolating what is drawn.</summary>
    public float Alpha => (float)(_accumulator / Interval);

    /// <summary>Adds elapsed seconds and returns how many ticks to run now.</summary>
    public int Advance(double elapsedSeconds)
    {
        if (elapsedSeconds > 0 && double.IsFinite(elapsedSeconds))
        {
            _accumulator += elapsedSeconds;
        }

        // The tolerance keeps a host that passes exactly one interval from landing a hair short of it.
        long due = (long)((_accumulator / Interval) + 1e-6);
        _accumulator = Math.Max(0, _accumulator - (due * Interval));
        if (due <= _maxCatchUp) return (int)due;

        DroppedTicks += due - _maxCatchUp;
        return _maxCatchUp;
    }
}
