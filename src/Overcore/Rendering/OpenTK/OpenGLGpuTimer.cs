using Overcore.Core.Logging;
using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// GPU frame time on OpenGL, through timestamp queries (<c>GL_TIME_ELAPSED</c>): the scene graph and the interface
/// bracketed once per frame, with the result read a frame or two later.
/// </summary>
/// <remarks>
/// <para>
/// Three queries rotate, and each frame polls the two that are not in flight with
/// <c>GL_QUERY_RESULT_AVAILABLE</c> before reading them. That ordering is the whole point: reading a query that has
/// not finished blocks the CPU until the GPU catches up, which would make the measurement change the thing it
/// measures. A result that arrives late is discarded by the ring — the cost of a watermark, not of a stall.
/// </para>
/// <para>
/// Queries are created once and reused; there is no per-frame allocation beyond two one-element buffers. On a context
/// without timestamp support the timer says so once and every reading stays unknown, rather than reporting zero as if
/// the frame were free.
/// </para>
/// </remarks>
internal sealed class OpenGLGpuTimer : IDisposable
{
    private const int RingSize = 3;

    private readonly int[] _queries = new int[RingSize];
    private readonly bool[] _pending = new bool[RingSize];
    private readonly int[] _available = new int[1];
    private readonly long[] _nanoseconds = new long[1];
    private int _next;
    private bool _running;
    private bool _disposed;

    public OpenGLGpuTimer()
    {
        try
        {
            for (int i = 0; i < RingSize; i++)
            {
                _queries[i] = GL.GenQuery();
            }

            Supported = true;
        }
        catch (Exception exception)
        {
            // No timestamp queries (an old context, a driver that refuses them): the readout shows "gpu —" and
            // nothing else about the frame changes.
            Supported = false;
            Logger.Warning(
                $"[OpenGL] GPU timing queries are unavailable ({exception.Message}); frame timings stay wall-clock only.");
        }
    }

    /// <summary>Whether this context accepted the queries.</summary>
    public bool Supported { get; }

    /// <summary>The window the readings land in, published to <see cref="RenderDiagnostics"/> as they arrive.</summary>
    public GpuFrameTimer Window { get; } = new(32);

    /// <summary>
    /// Starts this frame's measurement, after collecting whatever the earlier queries have finished. Safe to call on
    /// a backend without support — it does nothing.
    /// </summary>
    public void Begin()
    {
        if (!Supported || _running || _disposed)
        {
            return;
        }

        Collect();
        // GL_TIME_ELAPSED is bracketed (begin/end), not sampled: QueryCounter only takes GL_TIMESTAMP.
        GL.BeginQuery(QueryTarget.TimeElapsed, _queries[_next]);
        _pending[_next] = true;
        _running = true;
    }

    /// <summary>Ends this frame's measurement; the result is read once the driver says it is ready.</summary>
    public void End()
    {
        if (!Supported || !_running || _disposed)
        {
            return;
        }

        GL.EndQuery(QueryTarget.TimeElapsed);
        _running = false;
        _next = (_next + 1) % RingSize;
    }

    /// <summary>Reads every finished query without blocking, and publishes the window to the diagnostics.</summary>
    private void Collect()
    {
        for (int i = 0; i < RingSize; i++)
        {
            if (!_pending[i])
            {
                continue;
            }

            GL.GetQueryObject(_queries[i], GetQueryObjectParam.QueryResultAvailable, _available);
            if (_available[0] == 0)
            {
                continue;
            }

            GL.GetQueryObject(_queries[i], GetQueryObjectParam.QueryResult, _nanoseconds);
            _pending[i] = false;
            Window.Record(_nanoseconds[0] / 1_000_000.0);
        }

        RenderDiagnostics.GpuFrameMs = Window.HasSample ? Window.LastMs : null;
        RenderDiagnostics.GpuAverageMs = Window.HasSample ? Window.AverageMs : null;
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

        for (int i = 0; i < RingSize; i++)
        {
            if (_queries[i] != 0)
            {
                GL.DeleteQuery(_queries[i]);
            }
        }
    }
}
