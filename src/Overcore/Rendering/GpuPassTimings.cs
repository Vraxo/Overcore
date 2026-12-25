using System.Globalization;

namespace Overcore.Rendering;

/// <summary>One pass's GPU time in milliseconds: the mean over the window, and the newest sample.</summary>
public readonly record struct GpuPassSample(string Pass, double AverageMs, double LastMs);

/// <summary>
/// Per-pass GPU times: one rolling window per pass, kept in the order the frame first recorded them, so a report reads
/// in the order the frame ran.
/// </summary>
/// <remarks>
/// <para>
/// A whole-frame GPU time answers "was the GPU slow" and nothing else. The next question is always *what* was slow,
/// and answering it from the frame total means bisecting by turning effects off. A number per pass answers it
/// directly: the shadow pass at 0.4 ms is not the problem, the scene pass at 7 ms is.
/// </para>
/// <para>
/// The bookkeeping is separate from the driver's queries on purpose — the ring, the averaging and the ordering are
/// arithmetic, and they are tested without a GPU. A backend hands this class finished numbers and nothing else.
/// </para>
/// <para>
/// The totals are sums of the windows rather than a measurement of their own: one query per pass cannot be nested
/// inside another in OpenGL, so the frame total is what its passes accounted for. A gap between the two would be GPU
/// work submitted outside any pass, which is itself the finding.
/// </para>
/// </remarks>
public sealed class GpuPassTimings
{
    private readonly Dictionary<string, GpuFrameTimer> _windows = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private readonly int _capacity;
    private GpuPassSample[] _samples = [];
    private bool _dirty = true;

    /// <summary>Windows holding the last <paramref name="capacity"/> samples per pass; 32 is about half a second at 60 fps.</summary>
    public GpuPassTimings(int capacity = 32)
    {
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>How many samples each pass's window holds.</summary>
    public int Capacity => _capacity;

    /// <summary>How many passes have at least one window.</summary>
    public int Count => _order.Count;

    /// <summary>Whether anything has been measured — false reads as "this backend has no per-pass timings".</summary>
    public bool HasSamples => _order.Count > 0;

    /// <summary>
    /// The passes and their times, in recording order. The array is rebuilt only when something changed, so a HUD can
    /// read it every frame.
    /// </summary>
    public IReadOnlyList<GpuPassSample> Samples
    {
        get
        {
            if (!_dirty)
            {
                return _samples;
            }

            _samples = new GpuPassSample[_order.Count];
            for (int i = 0; i < _order.Count; i++)
            {
                GpuFrameTimer window = _windows[_order[i]];
                _samples[i] = new GpuPassSample(_order[i], window.AverageMs, window.LastMs);
            }

            _dirty = false;
            return _samples;
        }
    }

    /// <summary>The mean of every pass's newest sample, in milliseconds.</summary>
    public double LastTotalMs
    {
        get
        {
            double total = 0.0;
            foreach (string pass in _order)
            {
                total += _windows[pass].LastMs;
            }

            return total;
        }
    }

    /// <summary>The sum of the passes' averages, in milliseconds.</summary>
    public double AverageTotalMs
    {
        get
        {
            double total = 0.0;
            foreach (string pass in _order)
            {
                total += _windows[pass].AverageMs;
            }

            return total;
        }
    }

    /// <summary>
    /// Records one finished pass time. A negative or non-finite sample, or a nameless pass, is dropped rather than
    /// averaged: a driver reporting nonsense should not move a number a benchmark quotes.
    /// </summary>
    public void Record(string pass, double milliseconds)
    {
        if (string.IsNullOrWhiteSpace(pass) || !double.IsFinite(milliseconds) || milliseconds < 0.0)
        {
            return;
        }

        if (!_windows.TryGetValue(pass, out GpuFrameTimer? window))
        {
            window = new GpuFrameTimer(_capacity);
            _windows[pass] = window;
            _order.Add(pass);
        }

        window.Record(milliseconds);
        _dirty = true;
    }

    /// <summary>Forgets every pass — what a backend does when it stops measuring, so a stale report does not linger.</summary>
    public void Clear()
    {
        if (_order.Count == 0)
        {
            return;
        }

        _windows.Clear();
        _order.Clear();
        _dirty = true;
    }

    /// <summary>
    /// Keeps only <paramref name="passes"/>, in that order, handing back the names that were dropped. This is how the
    /// report follows the frame rather than history: a frame whose graph no longer has a bloom pass stops reporting
    /// one, and the caller knows which queries to delete.
    /// </summary>
    public List<string> Retain(IEnumerable<string> passes)
    {
        ArgumentNullException.ThrowIfNull(passes);

        List<string> wanted = [];
        List<string> removed = [];
        foreach (string pass in passes)
        {
            if (string.IsNullOrWhiteSpace(pass) || wanted.Contains(pass))
            {
                continue;
            }

            wanted.Add(pass);
        }

        // The common case is a frame repeating the last graph: same names, same order, nothing to do.
        if (wanted.Count == _order.Count)
        {
            bool same = true;
            for (int i = 0; i < wanted.Count && same; i++)
            {
                same = string.Equals(wanted[i], _order[i], StringComparison.Ordinal);
            }

            if (same)
            {
                return removed;
            }
        }

        foreach (string pass in _order)
        {
            if (!wanted.Contains(pass))
            {
                _windows.Remove(pass);
                removed.Add(pass);
            }
        }

        _order.Clear();
        foreach (string pass in wanted)
        {
            if (_windows.ContainsKey(pass))
            {
                _order.Add(pass);
            }
        }

        _dirty = true;
        return removed;
    }

    /// <summary>
    /// The breakdown as one line, most expensive first and capped: the string a benchmark prints. Empty when nothing
    /// was measured, so a caller can decide whether to print a parenthetical at all.
    /// </summary>
    public string Describe(int maxPasses = 5)
    {
        if (_order.Count == 0 || maxPasses <= 0)
        {
            return string.Empty;
        }

        List<GpuPassSample> ordered = [.. Samples];
        ordered.Sort((first, second) => second.AverageMs.CompareTo(first.AverageMs));

        int count = Math.Min(maxPasses, ordered.Count);
        string[] parts = new string[count];
        for (int i = 0; i < count; i++)
        {
            parts[i] = string.Create(CultureInfo.InvariantCulture,
                $"{ordered[i].Pass} {ordered[i].AverageMs:0.00}");
        }

        return string.Join(" · ", parts);
    }
}
