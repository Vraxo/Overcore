using Overcore.Core.Logging;
using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// GPU pass times on OpenGL, through timestamp queries (<c>GL_TIME_ELAPSED</c>): each pass of the frame bracketed in its
/// own query, with the results read a frame or two later.
/// </summary>
/// <remarks>
/// <para>
/// Three queries rotate *per pass*, and each frame polls the ones that are not in flight with
/// <c>GL_QUERY_RESULT_AVAILABLE</c> before reading them. That ordering is the whole point: reading a query that has not
/// finished blocks the CPU until the GPU catches up, which would make the measurement change the thing it measures. A
/// result that arrives late is not lost — it lands in the pass's window when the driver says it is ready.
/// </para>
/// <para>
/// There is deliberately no whole-frame query: OpenGL refuses to begin a <c>GL_TIME_ELAPSED</c> query while another is
/// active, so a frame bracket and a pass bracket cannot coexist. The frame total is the sum of its passes, which is the
/// more useful number anyway — a gap between the total and the wall clock is GPU work submitted outside every pass, and
/// that is itself the finding.
/// </para>
/// <para>
/// Queries are created per pass name on first use and deleted when the pass set changes. On a context without timestamp
/// support the timer says so once and every reading stays unknown, rather than reporting zero as if the frame were free.
/// </para>
/// </remarks>
internal sealed class OpenGLGpuTimer : IDisposable
{
    private const int RingSize = 3;

    /// <summary>One pass's rotating queries. A region is a pass, and its ring is what makes the read non-blocking.</summary>
    private sealed class Region
    {
        public readonly int[] Queries = new int[RingSize];
        public readonly bool[] Pending = new bool[RingSize];
        public int Next;
    }

    private readonly Dictionary<string, Region> _regions = new(StringComparer.Ordinal);
    private readonly int[] _available = new int[1];
    private readonly long[] _nanoseconds = new long[1];
    private Region? _active;
    private bool _disposed;

    public OpenGLGpuTimer()
    {
        try
        {
            // One query proves the context before any pass needs one; the ring per pass is created on first use. The
            // error is checked rather than assumed: glGenQueries on a context without the extension raises a GL error
            // and returns zero, and it does not throw, so a try/catch alone would claim support that is not there.
            int probe = GL.GenQuery();
            ErrorCode error = GL.GetError();
            if (probe != 0 && error == ErrorCode.NoError)
            {
                GL.DeleteQuery(probe);
                Supported = true;
            }
            else
            {
                Supported = false;
                Logger.Warning(
                    $"[OpenGL] GPU timing queries are unavailable ({error}); frame timings stay wall-clock only.");
            }
        }
        catch (Exception exception)
        {
            // A context that refuses the call outright: the readout shows "gpu —" and nothing else about the frame
            // changes. Reporting zero would read as a free frame.
            Supported = false;
            Logger.Warning(
                $"[OpenGL] GPU timing queries are unavailable ({exception.Message}); frame timings stay wall-clock only.");
        }
    }

    /// <summary>Whether this context accepted the queries.</summary>
    public bool Supported { get; }

    /// <summary>The per-pass windows the readings land in, published to <see cref="RenderDiagnostics"/> as they arrive.</summary>
    public GpuPassTimings Timings { get; } = new(32);

    /// <summary>
    /// Starts a frame: collects whatever earlier frames' queries have finished. Safe to call on a backend without
    /// support — it does nothing.
    /// </summary>
    public void BeginFrame()
    {
        if (!Supported || _disposed)
        {
            return;
        }

        Collect();
    }

    /// <summary>Starts a pass's measurement. Ignored when unsupported, or while another pass is still open.</summary>
    public void BeginRegion(string pass)
    {
        if (!Supported || _disposed || _active is not null || string.IsNullOrWhiteSpace(pass))
        {
            return;
        }

        Region region = GetRegion(pass);
        if (region.Queries[region.Next] == 0)
        {
            return;
        }

        // GL_TIME_ELAPSED is bracketed (begin/end), not sampled: QueryCounter only takes GL_TIMESTAMP.
        GL.BeginQuery(QueryTarget.TimeElapsed, region.Queries[region.Next]);
        region.Pending[region.Next] = true;
        _active = region;
    }

    /// <summary>Ends the open pass's measurement; the result is read once the driver says it is ready.</summary>
    public void EndRegion()
    {
        if (!Supported || _disposed || _active is null)
        {
            return;
        }

        GL.EndQuery(QueryTarget.TimeElapsed);
        _active.Next = (_active.Next + 1) % RingSize;
        _active = null;
    }

    /// <summary>
    /// Ends a frame: reads what is ready and publishes the per-pass breakdown with the totals the readout shows.
    /// </summary>
    public void EndFrame()
    {
        if (!Supported || _disposed)
        {
            return;
        }

        Collect();
        RenderDiagnostics.GpuPasses = Timings.Samples;
        RenderDiagnostics.GpuFrameMs = Timings.HasSamples ? Timings.LastTotalMs : null;
        RenderDiagnostics.GpuAverageMs = Timings.HasSamples ? Timings.AverageTotalMs : null;
    }

    /// <summary>
    /// Keeps the timer on the frame's actual pass set: queries for passes the graph no longer has are deleted, and the
    /// report stops naming them. Cheap when the set has not changed, which is every frame in practice.
    /// </summary>
    public void RetainPasses(IReadOnlyList<string> passes)
    {
        if (!Supported || _disposed)
        {
            return;
        }

        foreach (string removed in Timings.Retain(passes))
        {
            if (!_regions.Remove(removed, out Region? region))
            {
                continue;
            }

            foreach (int query in region.Queries)
            {
                if (query != 0)
                {
                    GL.DeleteQuery(query);
                }
            }
        }
    }

    private Region GetRegion(string pass)
    {
        if (_regions.TryGetValue(pass, out Region? region))
        {
            return region;
        }

        region = new Region();
        for (int i = 0; i < RingSize; i++)
        {
            region.Queries[i] = GL.GenQuery();
        }

        // A context that ran out of queries, or refused them after the probe: this pass goes unmeasured rather than
        // making every later GL call an error.
        if (region.Queries.Any(query => query == 0))
        {
            Logger.Warning($"[OpenGL] No query could be created for the '{pass}' pass; it goes unmeasured.");
        }

        _regions[pass] = region;
        return region;
    }

    /// <summary>Reads every finished query without blocking, and records it into its pass's window.</summary>
    private void Collect()
    {
        foreach ((string pass, Region region) in _regions)
        {
            for (int i = 0; i < RingSize; i++)
            {
                if (!region.Pending[i])
                {
                    continue;
                }

                GL.GetQueryObject(region.Queries[i], GetQueryObjectParam.QueryResultAvailable, _available);
                if (_available[0] == 0)
                {
                    continue;
                }

                GL.GetQueryObject(region.Queries[i], GetQueryObjectParam.QueryResult, _nanoseconds);
                region.Pending[i] = false;
                Timings.Record(pass, _nanoseconds[0] / 1_000_000.0);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!Supported)
        {
            return;
        }

        foreach (Region region in _regions.Values)
        {
            foreach (int query in region.Queries)
            {
                if (query != 0)
                {
                    GL.DeleteQuery(query);
                }
            }
        }

        _regions.Clear();
    }
}
