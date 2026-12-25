using Overcore.Rendering.Pipeline;
using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// Executes a <see cref="CompiledGraph"/> on OpenGL (docs/render-pipeline.md §4.1): pooled framebuffers per
/// (descriptor, slot), allocated lazily on <see cref="BeginFrame"/> and kept for reuse across frames, with
/// pass bodies dispatched to handlers registered per payload type. The resolve pass is generic here — a
/// colour blit between the pooled MSAA and resolved targets — because that is all it is on this backend.
/// Everything else (shadow depth, scene, bloom, composite, UI) is a handler the driver registers; reaching
/// a pass with no handler throws rather than silently drawing nothing.
/// </summary>
/// <remarks>
/// Imported targets (the host-sampled composite, the window) are supplied by the driver through
/// <see cref="SetImportedTarget"/>; the executor never allocates or deletes them. Array targets attach
/// layer 0 to their framebuffer — shadow handlers that render into other layers bind per-layer views
/// themselves, as the shadow renderer always has.
/// </remarks>
internal sealed class OpenGLRenderGraphExecutor : IRenderBackendExecutor, IDisposable
{
    private sealed class PooledTarget
    {
        public required int Framebuffer;
        public required int ColorTexture;
        public required int DepthTexture;
        /// <summary>The frame this target was last resolved in, so a generation nothing draws into can be freed.</summary>
        public int Stamp;
    }

    private readonly Dictionary<(RenderTargetDescriptor Descriptor, int Slot), PooledTarget> _pool = [];
    private readonly Dictionary<RenderTargetHandle, (int Framebuffer, int ColorTexture)> _imported = [];
    private readonly Dictionary<Type, Action<CompiledPass, FrameContext>> _handlers = [];
    private readonly List<(RenderTargetDescriptor Descriptor, int Slot)> _staleKeys = [];
    private CompiledGraph? _graph;
    private int _frameStamp;
    private bool _disposed;

    /// <summary>
    /// The GPU pass timer, when the driver has one: each pass is bracketed around its handler, so the breakdown comes
    /// out named the way the graph describes the frame. Null means unmeasured, and costs one null check per pass.
    /// </summary>
    internal OpenGLGpuTimer? Timings { get; set; }

    /// <summary>Registers the body for passes carrying a <typeparamref name="T"/> payload.</summary>
    public void Register<T>(Action<CompiledPass, FrameContext> handler) where T : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[typeof(T)] = handler;
    }

    /// <summary>Supplies the native framebuffer (and colour texture, when known) for an imported target.</summary>
    public void SetImportedTarget(RenderTargetHandle handle, int framebuffer, int colorTexture = 0)
        => _imported[handle] = (framebuffer, colorTexture);

    public void BeginFrame(CompiledGraph graph, FrameContext frame)
    {
        ArgumentNullException.ThrowIfNull(graph);
        // Pooling is lazy: a slot's framebuffer is created the first time a handler resolves it this frame,
        // so passes whose bodies still own their targets (the post-processor's, during the driver migration)
        // allocate nothing here.
        _graph = graph;
        _frameStamp++;
        // The report follows the frame: a pass this graph no longer has stops being named, and its queries go with it.
        Timings?.RetainPasses([.. graph.Passes.Select(pass => pass.Name)]);
    }

    public void ExecutePass(CompiledPass pass, FrameContext frame)
    {
        // Each pass is one GPU timing region, closed even when its handler throws: a query left open would make every
        // later BeginQuery in the frame an error.
        Timings?.BeginRegion(pass.Name);
        try
        {
            // A registered handler always wins — including for resolve, while the post-processor still owns the
            // MSAA/resolved pair the generic blit below would otherwise read. The generic path serves handlers
            // that draw into the pooled targets directly.
            if (_handlers.TryGetValue(pass.Data.GetType(), out Action<CompiledPass, FrameContext>? handler))
            {
                handler(pass, frame);
                return;
            }

            if (pass.Data is ResolvePassData)
            {
                Resolve(pass);
                return;
            }

            throw new InvalidOperationException(
                $"OpenGL executor has no handler for pass '{pass.Name}' ({pass.Data.GetType().Name}); " +
                "register one with Register<T>.");
        }
        finally
        {
            Timings?.EndRegion();
        }
    }

    public void EndFrame(CompiledGraph graph, FrameContext frame)
    {
        ReleaseStaleTargets();
        _graph = null;
    }

    /// <summary>The framebuffer <paramref name="handle"/> draws into this frame (pooled or imported).</summary>
    public int GetFramebuffer(RenderTargetHandle handle) => Resolve(handle).Framebuffer;

    /// <summary>The colour texture behind <paramref name="handle"/>, or 0 for depth-only targets.</summary>
    public int GetColorTexture(RenderTargetHandle handle) => Resolve(handle).ColorTexture;

    /// <summary>The depth texture behind <paramref name="handle"/>, or 0 for colour-only targets.</summary>
    public int GetDepthTexture(RenderTargetHandle handle) => Resolve(handle).DepthTexture;

    private (int Framebuffer, int ColorTexture, int DepthTexture) Resolve(RenderTargetHandle handle)
    {
        if (_graph is null)
        {
            throw new InvalidOperationException("No frame is in progress; targets resolve between BeginFrame and EndFrame.");
        }

        CompiledTarget? target = _graph.FindTarget(handle);
        if (target is null)
        {
            throw new InvalidOperationException($"Target {handle} is not part of the frame being executed.");
        }

        if (target.IsImported)
        {
            if (!_imported.TryGetValue(handle, out var imported))
            {
                throw new InvalidOperationException(
                    $"Imported target '{target.Name}' has no native framebuffer supplied; call SetImportedTarget first.");
            }

            return (imported.Framebuffer, imported.ColorTexture, 0);
        }

        PooledTarget pooled = Acquire(target.Descriptor, target.Slot);
        return (pooled.Framebuffer, pooled.ColorTexture, pooled.DepthTexture);
    }

    private void Resolve(CompiledPass pass)
    {
        CompiledTarget? source = _graph?.FindTarget(pass.Reads[0]);
        CompiledTarget? destination = _graph?.FindTarget(pass.Writes[0]);
        if (source is null || destination is null
            || source.Descriptor.Samples <= destination.Descriptor.Samples)
        {
            return;
        }

        RenderTargetDescriptor box = destination.Descriptor;
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, GetFramebuffer(pass.Reads[0]));
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, GetFramebuffer(pass.Writes[0]));
        GL.BlitFramebuffer(
            0, 0, box.Width, box.Height,
            0, 0, box.Width, box.Height,
            ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private PooledTarget Acquire(RenderTargetDescriptor descriptor, int slot)
    {
        var key = (descriptor, slot);
        if (_pool.TryGetValue(key, out PooledTarget? existing))
        {
            // Reuse is what makes the pool a pool — but the entry is only kept if this frame draws into it, so
            // reusing one has to count as using it.
            Touch(existing);
            return existing;
        }

        int framebuffer = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        int color = 0;
        int depth = 0;

        if (descriptor.Color != TargetColorFormat.None)
        {
            color = GL.GenTexture();
            TextureTarget target = descriptor.Samples > 1
                ? TextureTarget.Texture2DMultisample
                : TextureTarget.Texture2D;
            GL.BindTexture(target, color);
            SetParameters(target);
            var (internalFormat, pixelType) = descriptor.Color == TargetColorFormat.Rgba16Float
                ? (PixelInternalFormat.Rgba16f, PixelType.Float)
                : (PixelInternalFormat.Rgba8, PixelType.UnsignedByte);
            if (descriptor.Samples > 1)
            {
                GL.TexImage2DMultisample(
                    TextureTargetMultisample.Texture2DMultisample, descriptor.Samples, internalFormat, descriptor.Width, descriptor.Height, true);
            }
            else
            {
                GL.TexImage2D(
                    target, 0, internalFormat, descriptor.Width, descriptor.Height, 0,
                    PixelFormat.Rgba, pixelType, IntPtr.Zero);
            }

            GL.FramebufferTexture2D(
                FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, target, color, 0);
        }

        if (descriptor.Depth != TargetDepthFormat.None)
        {
            depth = GL.GenTexture();
            bool multisample = descriptor.Samples > 1;
            if (multisample && descriptor.Layers > 1)
            {
                throw new InvalidOperationException(
                    $"Pooled target {descriptor} asks for a multisample depth array; array depth targets are " +
                    "single-sampled by construction (see DepthArray), and no graph target combines the two.");
            }

            TextureTarget target = (descriptor.Layers > 1, multisample) switch
            {
                (true, _) => TextureTarget.Texture2DArray,
                (_, true) => TextureTarget.Texture2DMultisample,
                _ => TextureTarget.Texture2D,
            };
            GL.BindTexture(target, depth);
            SetParameters(target);
            (PixelInternalFormat internalFormat, PixelFormat pixelFormat, PixelType pixelType) =
                descriptor.Depth == TargetDepthFormat.Depth32Float
                    ? (PixelInternalFormat.DepthComponent32f, PixelFormat.DepthComponent, PixelType.Float)
                    : (PixelInternalFormat.Depth24Stencil8, PixelFormat.DepthStencil, PixelType.UnsignedInt248);
            if (multisample)
            {
                // Attachments must agree on sample counts or the framebuffer is incomplete.
                GL.TexImage2DMultisample(
                    TextureTargetMultisample.Texture2DMultisample, descriptor.Samples, internalFormat,
                    descriptor.Width, descriptor.Height, true);
            }
            else if (descriptor.Layers > 1)
            {
                GL.TexImage3D(
                    target, 0, internalFormat, descriptor.Width, descriptor.Height, descriptor.Layers, 0,
                    pixelFormat, pixelType, IntPtr.Zero);
            }
            else
            {
                GL.TexImage2D(
                    target, 0, internalFormat, descriptor.Width, descriptor.Height, 0,
                    pixelFormat, pixelType, IntPtr.Zero);
            }
            FramebufferAttachment attachment = descriptor.Depth == TargetDepthFormat.Depth32Float
                ? FramebufferAttachment.DepthAttachment
                : FramebufferAttachment.DepthStencilAttachment;
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, attachment, target, depth, 0);
        }

        if (GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferErrorCode.FramebufferComplete)
        {
            throw new InvalidOperationException(
                $"Pooled target {descriptor} produced an incomplete framebuffer.");
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        var pooled = new PooledTarget
        {
            Framebuffer = framebuffer,
            ColorTexture = color,
            DepthTexture = depth,
            Stamp = _frameStamp,
        };
        _pool[key] = pooled;
        return pooled;
    }

    /// <summary>Marks a reused target as used by the frame in progress.</summary>
    private void Touch(PooledTarget pooled) => pooled.Stamp = _frameStamp;

    /// <summary>
    /// Frees pooled targets the frame that just ran did not draw into. The pool is keyed by descriptor, so a new
    /// render scale — or a resized window — is a new generation of textures; without this the old generation would
    /// stay allocated for the life of the process. Adaptive quality is by design the feature that changes the size
    /// at runtime, so leaving it in would mean a full set of scene targets leaked per scale step.
    /// </summary>
    private void ReleaseStaleTargets()
    {
        _staleKeys.Clear();
        foreach (var entry in _pool)
        {
            if (entry.Value.Stamp != _frameStamp)
            {
                _staleKeys.Add(entry.Key);
            }
        }

        foreach (var key in _staleKeys)
        {
            DeletePooled(_pool[key]);
            _pool.Remove(key);
        }

        _staleKeys.Clear();
    }

    private static void DeletePooled(PooledTarget pooled)
    {
        if (pooled.ColorTexture != 0)
        {
            GL.DeleteTexture(pooled.ColorTexture);
        }

        if (pooled.DepthTexture != 0)
        {
            GL.DeleteTexture(pooled.DepthTexture);
        }

        GL.DeleteFramebuffer(pooled.Framebuffer);
    }

    private static void SetParameters(TextureTarget target)
    {
        // Multisample textures have no filter/wrap state (the sampling is fixed by the storage);
        // setting those parameters is an InvalidEnum on strict drivers, Mesa included.
        if (target == TextureTarget.Texture2DMultisample)
        {
            return;
        }

        GL.TexParameter(target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (PooledTarget pooled in _pool.Values)
        {
            DeletePooled(pooled);
        }

        _pool.Clear();
        _disposed = true;
    }
}
