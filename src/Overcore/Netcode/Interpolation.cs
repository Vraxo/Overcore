namespace Overcore.Netcode;

/// <summary>
/// The moment at which other players are drawn: a fixed distance behind the newest snapshot, so that there is
/// almost always a later state to move towards, however unevenly snapshots arrive.
/// </summary>
/// <param name="tickRate">The server's ticks per second.</param>
/// <param name="delayTicks">How far behind to draw. 6 ticks at 60 Hz rides out two lost snapshots at 30 Hz.</param>
public sealed class InterpolationClock(int tickRate, int delayTicks = 6)
{
    private uint _newest;

    /// <summary>The server tick to draw, fractional between ticks.</summary>
    public double Tick { get; private set; }

    public void Observe(uint serverTick)
    {
        if (serverTick <= _newest) return;

        bool first = _newest == 0;
        _newest = serverTick;
        // Too far out to ease into: the first snapshot, or the first after a long gap.
        if (first || Math.Abs(serverTick - delayTicks - Tick) > tickRate / 2.0)
        {
            Tick = Math.Max(0.0, (double)serverTick - delayTicks);
        }
    }

    /// <summary>Moves on by real time, running a little fast or slow to stay the right distance behind.</summary>
    public void Advance(double seconds)
    {
        if (_newest == 0 || !(seconds > 0)) return;

        double drift = (double)_newest - delayTicks - Tick;
        double pace = 1.0 + Math.Clamp(drift * 0.02, -0.1, 0.1);
        // Never past what is known, so that silence holds everyone still.
        Tick = Math.Min(Tick + (seconds * tickRate * pace), _newest);
    }
}

/// <summary>The recent states of one remote object by server tick, sampled between them.</summary>
public sealed class InterpolationBuffer<T>(Func<T, T, float, T> lerp, int capacity = 32)
{
    private readonly List<(uint Tick, T Value)> _samples = [];

    /// <summary>Adds a newer state; an older one than the newest held is ignored.</summary>
    public void Add(uint tick, T value)
    {
        if (_samples.Count > 0 && tick <= _samples[^1].Tick) return;

        _samples.Add((tick, value));
        if (_samples.Count > capacity) _samples.RemoveAt(0);
    }

    /// <summary>The state at a tick, held at the first or last one known beyond them. False when empty.</summary>
    public bool TrySample(double tick, out T value)
    {
        value = default!;
        if (_samples.Count == 0) return false;

        int next = 0;
        while (next < _samples.Count && _samples[next].Tick <= tick) next++;

        if (next == 0 || next == _samples.Count)
        {
            value = _samples[Math.Min(next, _samples.Count - 1)].Value;
            return true;
        }

        (uint fromTick, T from) = _samples[next - 1];
        (uint toTick, T to) = _samples[next];
        value = lerp(from, to, (float)((tick - fromTick) / (toTick - fromTick)));
        return true;
    }
}
