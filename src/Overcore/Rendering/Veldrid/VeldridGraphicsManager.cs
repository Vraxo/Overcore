using Veldrid;
using Veldrid.Sdl2;

namespace Overcore;

public class VeldridGraphicsManager : IDisposable
{
    public GraphicsDevice GraphicsDevice { get; }
    public CommandList CommandList { get; }

    // MSAA resources
    public Framebuffer MsaaFramebuffer { get; private set; }
    private Veldrid.Texture _msaaColorTarget;
    private Veldrid.Texture _msaaDepthTarget;
    public TextureView MsaaColorView { get; private set; }

    // Final render target resources
    public Framebuffer FinalFramebuffer { get; private set; }
    public Veldrid.Texture FinalColorTarget { get; private set; }
    public TextureView FinalColorView { get; private set; }

    // Bloom resources (half resolution)
    public Framebuffer BloomFramebuffer { get; private set; }
    public Veldrid.Texture BloomColorTarget { get; private set; }
    public TextureView BloomColorView { get; private set; }

    // Temporary "ping-pong" buffer for blurring
    public Framebuffer BloomTempFramebuffer { get; private set; }
    public Veldrid.Texture BloomTempColorTarget { get; private set; }
    public TextureView BloomTempColorView { get; private set; }

    // §4.4 prepass: world normal (colour) + sampleable D32 depth, full resolution
    public Framebuffer PrepassFramebuffer { get; private set; }
    public Veldrid.Texture PrepassNormalTarget { get; private set; }
    public TextureView PrepassNormalView { get; private set; }
    public Veldrid.Texture PrepassDepthTarget { get; private set; }
    public TextureView PrepassDepthView { get; private set; }

    // §4.5 GTAO / DOF intermediates, resolved-HDR shaped (the graph's GtaoOut/DofOut descriptors)
    public Framebuffer GtaoFramebuffer { get; private set; }
    public Veldrid.Texture GtaoColorTarget { get; private set; }
    public TextureView GtaoColorView { get; private set; }
    public Framebuffer DofFramebuffer { get; private set; }
    public Veldrid.Texture DofColorTarget { get; private set; }
    public TextureView DofColorView { get; private set; }


    public Framebuffer SwapchainFramebuffer => GraphicsDevice.SwapchainFramebuffer;

    private readonly TextureSampleCount _msaaSampleCount;

    public VeldridGraphicsManager(GraphicsDevice graphicsDevice, Sdl2Window window, TextureSampleCount msaaSampleCount)
    {
        _msaaSampleCount = msaaSampleCount;
        GraphicsDevice = graphicsDevice;
        CommandList = GraphicsDevice.ResourceFactory.CreateCommandList();

        CreateResources((int)window.Width, (int)window.Height);
    }

    public void Resize(int width, int height)
    {
        // The swapchain is resized automatically by the window resize event handler in VeldridStartup.
        // We only need to recreate our intermediate buffers.
        DisposeResources();
        CreateResources(width, height);
    }

    private void CreateResources(int width, int height)
    {
        // Use a 16-bit float format for our intermediate render targets to support HDR values.
        const PixelFormat colorFormat = PixelFormat.R16_G16_B16_A16_Float;

        // MSAA Targets
        _msaaColorTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled,
            sampleCount: _msaaSampleCount));

        _msaaDepthTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, PixelFormat.D24_UNorm_S8_UInt,
            TextureUsage.DepthStencil,
            sampleCount: _msaaSampleCount));

        MsaaFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(
            _msaaDepthTarget, _msaaColorTarget));

        MsaaColorView = GraphicsDevice.ResourceFactory.CreateTextureView(_msaaColorTarget);

        // Final Target
        FinalColorTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled));

        FinalColorView = GraphicsDevice.ResourceFactory.CreateTextureView(FinalColorTarget);

        FinalFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(null, FinalColorTarget));

        // Bloom Target (half res)
        uint bloomWidth = (uint)Math.Max(1, width / 2);
        uint bloomHeight = (uint)Math.Max(1, height / 2);
        BloomColorTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            bloomWidth, bloomHeight, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled));

        BloomColorView = GraphicsDevice.ResourceFactory.CreateTextureView(BloomColorTarget);

        BloomFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(null, BloomColorTarget));

        // Bloom Temp Target (half res)
        BloomTempColorTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            bloomWidth, bloomHeight, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled));

        BloomTempColorView = GraphicsDevice.ResourceFactory.CreateTextureView(BloomTempColorTarget);

        BloomTempFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(null, BloomTempColorTarget));

        // §4.4 prepass: world normal (R16G16B16A16F) + sampleable D32 depth, full resolution.
        PrepassNormalTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled));
        PrepassNormalView = GraphicsDevice.ResourceFactory.CreateTextureView(PrepassNormalTarget);
        PrepassDepthTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, PixelFormat.D32_Float_S8_UInt,
            TextureUsage.DepthStencil | TextureUsage.Sampled));
        PrepassDepthView = GraphicsDevice.ResourceFactory.CreateTextureView(PrepassDepthTarget);
        PrepassFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(
            PrepassDepthTarget, PrepassNormalTarget));

        // §4.5 GTAO / DOF intermediates.
        GtaoColorTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled));
        GtaoColorView = GraphicsDevice.ResourceFactory.CreateTextureView(GtaoColorTarget);
        GtaoFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(null, GtaoColorTarget));

        DofColorTarget = GraphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, colorFormat,
            TextureUsage.RenderTarget | TextureUsage.Sampled));
        DofColorView = GraphicsDevice.ResourceFactory.CreateTextureView(DofColorTarget);
        DofFramebuffer = GraphicsDevice.ResourceFactory.CreateFramebuffer(new FramebufferDescription(null, DofColorTarget));
    }

    private void DisposeResources()
    {
        MsaaColorView?.Dispose();
        _msaaColorTarget?.Dispose();
        _msaaDepthTarget?.Dispose();
        MsaaFramebuffer?.Dispose();

        FinalColorView?.Dispose();
        FinalColorTarget?.Dispose();
        FinalFramebuffer?.Dispose();

        BloomColorView?.Dispose();
        BloomColorTarget?.Dispose();
        BloomFramebuffer?.Dispose();

        BloomTempColorView?.Dispose();
        BloomTempColorTarget?.Dispose();
        BloomTempFramebuffer?.Dispose();

        PrepassNormalView?.Dispose();
        PrepassNormalTarget?.Dispose();
        PrepassDepthView?.Dispose();
        PrepassDepthTarget?.Dispose();
        PrepassFramebuffer?.Dispose();

        GtaoColorView?.Dispose();
        GtaoColorTarget?.Dispose();
        GtaoFramebuffer?.Dispose();

        DofColorView?.Dispose();
        DofColorTarget?.Dispose();
        DofFramebuffer?.Dispose();
    }

    public void Dispose()
    {
        DisposeResources();
        CommandList.Dispose();
        // The GraphicsDevice is managed by the backend, so we don't dispose it here.
    }
}