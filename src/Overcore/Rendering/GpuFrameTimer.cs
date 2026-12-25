namespace Overcore.Rendering;

/// <summary>
/// A rolling window of GPU frame times in milliseconds — the bookkeeping around a driver's timestamp query, kept
/// apart from the query itself so the arithmetic can be tested without a GPU.
/// </summary>
/// <remarks>
/// <para>
/// Wall-clock frame time is the number a player feels but not the number that explains it: it contains the time the
/// CPU spent waiting for the GPU, the time it spent waiting for the compositor, and the time the operating system
/// spent on a context switch. A GPU timestamp is the one measurement that says the frame that was slow *on the GPU*
/// was slow on the GPU, which is the difference between turning a setting down and looking for the wrong bug.
/// </para>
/// <para>
/// The window is a mean over the last <see cref="Capacity"/> samples rather than an instant: a single query landing
/// between two frames of unequal cost is not a regression. It records what the driver reports and nothing else — it
/// never blocks, never polls, and has no opinion about how the number was obtained.
/// </para>
/// </remarks>
public sealed class GpuFrameTimer
{
    private readonly double[] _samples;
    private int _next;
    private int _count;

    /// <summary>A window holding the last <paramref name="capacity"/> samples; 32 is about half a second at 60 fps.</summary>
    public GpuFrameTimer(int capacity = 32)
    {
        Capacity = Math.Max(1, capacity);
        _samples = new double[Capacity];
    }

    /// <summary>How many samples the window holds before the oldest is overwritten.</summary>
    public int Capacity { get; }

    /// <summary>How many samples have been recorded, saturating at <see cref="Capacity"/>.</summary>
    public int Count => _count;

    /// <summary>Whether anything has been measured. False reads as "this backend has no GPU timing".</summary>
    public bool HasSample => _count > 0;

    /// <summary>The newest sample in milliseconds, or zero before the first one.</summary>
    public double LastMs => _count == 0 ? 0.0 : _samples[(_next - 1 + Capacity) % Capacity];

    /// <summary>The mean of the samples in the window in milliseconds, or zero before the first one.</summary>
    public double AverageMs
    {
        get
        {
            if (_count == 0)
            {
                return 0.0;
            }

            double total = 0.0;
            for (int i = 0; i < _count; i++)
            {
                total += _samples[i];
            }

            return total / _count;
        }
    }

    /// <summary>
    /// Records one frame's GPU time. A negative, zero or non-finite measurement is not a frame — a query that
    /// reported before it started, or a driver that returned garbage — so it is ignored rather than averaged in.
    /// </summary>
    public void Record(double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds <= 0.0)
        {
            return;
        }

        _samples[_next] = milliseconds;
        _next = (_next + 1) % Capacity;
        if (_count < Capacity)
        {
            _count++;
        }
    }

    /// <summary>Empties the window — what a context loss, a backend switch or a fresh benchmark run calls.</summary>
    public void Clear()
    {
        Array.Clear(_samples);
        _next = 0;
        _count = 0;
    }
}
