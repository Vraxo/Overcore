using System.Diagnostics;

namespace OvercoreServer;

/// <summary>How long ticks take, and what was going on in the slow ones.</summary>
public sealed class TickTimes
{
    private const int Kept = 5;

    private readonly List<float> _all = [];
    private readonly List<(double Ms, uint Tick, int Gen0, int Gen2)> _slowest = [];
    private long _started;
    private long _allocatedBefore;
    private long _allocated;
    private int _gen0;
    private int _gen2;

    public void Begin()
    {
        _gen0 = GC.CollectionCount(0);
        _gen2 = GC.CollectionCount(2);
        _allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        _started = Stopwatch.GetTimestamp();
    }

    public void End(uint tick)
    {
        double ms = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        _allocated += GC.GetAllocatedBytesForCurrentThread() - _allocatedBefore;
        _all.Add((float)ms);
        _slowest.Add((ms, tick, GC.CollectionCount(0) - _gen0, GC.CollectionCount(2) - _gen2));
        _slowest.Sort((a, b) => b.Ms.CompareTo(a.Ms));
        if (_slowest.Count > Kept) _slowest.RemoveAt(Kept);
    }

    public override string ToString()
    {
        if (_all.Count == 0) return "no ticks";

        float[] sorted = [.. _all];
        Array.Sort(sorted);
        return $"tick time avg {sorted.Average():F3} ms, 99% under {sorted[(sorted.Length - 1) * 99 / 100]:F3} ms, " +
            $"worst {_slowest[0].Ms:F3} ms  allocated {_allocated / sorted.Length / 1024} KB a tick  " +
            $"collections {GC.CollectionCount(0)}/{GC.CollectionCount(2)}  slowest " +
            string.Join(", ", _slowest.Select(s =>
                $"#{s.Tick} {s.Ms:F0} ms" + (s.Gen0 > 0 ? $" (gc{(s.Gen2 > 0 ? " full" : string.Empty)})" : string.Empty)));
    }
}
