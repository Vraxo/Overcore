using Overcore.Rendering.Pipeline;
using Veldrid;

namespace Overcore;

/// <summary>
/// Executes a <see cref="CompiledGraph"/> on Veldrid (docs/render-pipeline.md §4.1): pooled textures per
/// (descriptor, slot), allocated lazily on <see cref="BeginFrame"/> and kept for reuse across frames, with
/// pass bodies dispatched to handlers registered per payload type. Unlike OpenGL there is no generic
/// resolve here — MSAA resolve on this backend is a fullscreen draw (<see cref="ResolveRenderer"/>), so the
/// driver registers it like every other pass; reaching a pass with no handler throws rather than silently
/// drawing nothing.
/// </summary>
/// <remarks>
/// The executor is long-lived (the pool persists); the driver sets <see cref="CommandList"/> per frame
/// before executing, and handlers reach it through the executor they captured at registration. Imported
/// targets (swapchain, host framebuffers) are supplied via <see cref="SetImportedTarget"/> and never
/// allocated or disposed here. Array depth targets attach layer 0 in their pooled framebuffer — shadow
/// handlers bind per-layer framebuffers themselves, as the shadow renderer always has.
/// </remarks>
internal sealed class VeldridRenderGraphExecutor : IRenderBackendExecutor, IDisposable
{
    private sealed class PooledTarget
    {
        public Veldrid.Texture? ColorTexture;
        public TextureView? ColorView;
        public Veldrid.Texture? DepthTexture;
        public TextureView? DepthView;
        public Framebuffer? Framebuffer;
    }

    private sealed record ImportedTarget(Framebuffer Framebuffer, TextureView? ColorView, TextureView? DepthView);

    private readonly GraphicsDevice _device;
    private readonly Dictionary<(RenderTargetDescriptor Descriptor, int Slot), PooledTarget> _pool = [];
    private readonly Dictionary<RenderTargetHandle, ImportedTarget> _imported = [];
    private readonly Dictionary<Type, Action<CompiledPass, FrameContext>> _handlers = [];
    private CompiledGraph? _graph;
    private bool _disposed;

    public VeldridRenderGraphExecutor(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
    }

    /// <summary>The command list of the frame being executed; set by the driver before <see cref="ExecutePass"/> calls.</summary>
    public CommandList? CommandList { get; set; }

    /// <summary>Registers the body for passes carrying a <typeparamref name="T"/> payload.</summary>
    public void Register<T>(Action<CompiledPass, FrameContext> handler) where T : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[typeof(T)] = handler;
    }

    /// <summary>Supplies the native framebuffer (and views, when known) for an imported target.</summary>
    public void SetImportedTarget(
        RenderTargetHandle handle, Framebuffer framebuffer, TextureView? colorView = null, TextureView? depthView = null)
    {
        ArgumentNullException.ThrowIfNull(framebuffer);
        _imported[handle] = new ImportedTarget(framebuffer, colorView, depthView);
    }

    public void BeginFrame(CompiledGraph graph, FrameContext frame)
    {
        ArgumentNullException.ThrowIfNull(graph);
        // Pooling is lazy: a slot's textures are created the first time a handler resolves it this frame,
        // so passes whose bodies still own their targets (the graphics manager's, during the driver
        // migration) allocate nothing here.
        _graph = graph;
    }

    public void ExecutePass(CompiledPass pass, FrameContext frame)
    {
        if (_handlers.TryGetValue(pass.Data.GetType(), out Action<CompiledPass, FrameContext>? handler))
        {
            handler(pass, frame);
            return;
        }

        throw new InvalidOperationException(
            $"Veldrid executor has no handler for pass '{pass.Name}' ({pass.Data.GetType().Name}); " +
            "register one with Register<T> (resolve included — it is a draw on this backend).");
    }

    public void EndFrame(CompiledGraph graph, FrameContext frame) => _graph = null;

    /// <summary>The framebuffer <paramref name="handle"/> draws into this frame (pooled or imported).</summary>
    public Framebuffer GetFramebuffer(RenderTargetHandle handle)
    {
        (CompiledTarget target, PooledTarget? pooled, ImportedTarget? imported) = Resolve(handle);
        if (imported is not null)
        {
            return imported.Framebuffer;
        }

        pooled!.Framebuffer ??= CreateFramebuffer(target.Descriptor, pooled);
        return pooled.Framebuffer;
    }

    /// <summary>The colour view behind <paramref name="handle"/>, or null for depth-only targets.</summary>
    public TextureView? GetColorView(RenderTargetHandle handle)
    {
        (_, PooledTarget? pooled, ImportedTarget? imported) = Resolve(handle);
        return imported is not null ? imported.ColorView : pooled!.ColorView;
    }

    /// <summary>The depth view behind <paramref name="handle"/>, or null for colour-only targets.</summary>
    public TextureView? GetDepthView(RenderTargetHandle handle)
    {
        (_, PooledTarget? pooled, ImportedTarget? imported) = Resolve(handle);
        return imported is not null ? imported.DepthView : pooled!.DepthView;
    }

    private (CompiledTarget Target, PooledTarget? Pooled, ImportedTarget? Imported) Resolve(RenderTargetHandle handle)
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
            if (!_imported.TryGetValue(handle, out ImportedTarget? imported))
            {
                throw new InvalidOperationException(
                    $"Imported target '{target.Name}' has no native framebuffer supplied; call SetImportedTarget first.");
            }

            return (target, null, imported);
        }

        return (target, Acquire(target.Descriptor, target.Slot), null);
    }

    private Framebuffer CreateFramebuffer(RenderTargetDescriptor descriptor, PooledTarget pooled)
    {
        ResourceFactory factory = _device.ResourceFactory;
        if (pooled.ColorTexture is not null && pooled.DepthTexture is not null)
        {
            return factory.CreateFramebuffer(new FramebufferDescription(pooled.DepthTexture, pooled.ColorTexture));
        }

        if (pooled.ColorTexture is not null)
        {
            return factory.CreateFramebuffer(new FramebufferDescription(null, pooled.ColorTexture));
        }

        // Depth-only: layer 0 of the depth texture, as the GL executor's array note and the shadow
        // renderer's per-layer framebuffers both do.
        var depth = new FramebufferAttachmentDescription(pooled.DepthTexture!, 0);
        return factory.CreateFramebuffer(
            new FramebufferDescription(depth, Array.Empty<FramebufferAttachmentDescription>()));
    }

    private PooledTarget Acquire(RenderTargetDescriptor descriptor, int slot)
    {
        var key = (descriptor, slot);
        if (_pool.TryGetValue(key, out PooledTarget? existing))
        {
            return existing;
        }

        ResourceFactory factory = _device.ResourceFactory;
        var pooled = new PooledTarget();
        TextureSampleCount samples = descriptor.Samples switch
        {
            1 => TextureSampleCount.Count1,
            2 => TextureSampleCount.Count2,
            4 => TextureSampleCount.Count4,
            8 => TextureSampleCount.Count8,
            _ => throw new InvalidOperationException(
                $"Sample count {descriptor.Samples} is not one Veldrid can allocate (1, 2, 4, 8)."),
        };

        if (descriptor.Color != TargetColorFormat.None)
        {
            PixelFormat format = descriptor.Color == TargetColorFormat.Rgba16Float
                ? PixelFormat.R16_G16_B16_A16_Float
                : PixelFormat.R8_G8_B8_A8_UNorm;
            pooled.ColorTexture = factory.CreateTexture(TextureDescription.Texture2D(
                (uint)descriptor.Width, (uint)descriptor.Height, 1, (uint)descriptor.Layers,
                format, TextureUsage.RenderTarget | TextureUsage.Sampled, samples));
            pooled.ColorView = factory.CreateTextureView(pooled.ColorTexture);
        }

        if (descriptor.Depth != TargetDepthFormat.None)
        {
            PixelFormat format = descriptor.Depth == TargetDepthFormat.Depth32Float
                ? PixelFormat.D32_Float_S8_UInt
                : PixelFormat.D24_UNorm_S8_UInt;
            pooled.DepthTexture = factory.CreateTexture(TextureDescription.Texture2D(
                (uint)descriptor.Width, (uint)descriptor.Height, 1, (uint)descriptor.Layers,
                format, TextureUsage.DepthStencil | TextureUsage.Sampled, samples));
            pooled.DepthView = factory.CreateTextureView(pooled.DepthTexture);
        }

        _pool[key] = pooled;
        return pooled;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (PooledTarget pooled in _pool.Values)
        {
            pooled.Framebuffer?.Dispose();
            pooled.ColorView?.Dispose();
            pooled.DepthView?.Dispose();
            pooled.ColorTexture?.Dispose();
            pooled.DepthTexture?.Dispose();
        }

        _pool.Clear();
        _disposed = true;
    }
}
