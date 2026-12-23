using Overcore.Attributes;
using Overcore.Components;
using Overcore.Rendering.Pipeline;

namespace Overcore.Rendering;

/// <summary>
/// A render target as an asset (docs/render-pipeline.md §4.6, increment 6): size, formats and MSAA
/// samples on a <see cref="ScriptableObject"/>, so it round-trips through the asset system like
/// <see cref="TerrainData"/> and a <see cref="Camera"/> can name it as its
/// <see cref="Camera.TargetTexture"/>. Extra target-bound cameras render before the main camera; the
/// texture they fill is then sampleable like any other (assign it to a material's texture slot, take
/// its backend handle).
/// </summary>
/// <remarks>
/// The GPU texture is owned by whichever renderer driver first renders into it — this asset only holds
/// the handle that driver publishes (<see cref="ITexture.GetBackendHandle"/>: a GL texture id on the
/// OpenGL backend, an <c>Overcore.Texture</c> wrapper on Veldrid). <see cref="Dispose"/> is therefore a
/// no-op: dropping the asset does not free GPU memory (the driver recreates the target when it next
/// binds the asset at a new size), and sampling after the creating driver is disposed is a use-after-free
/// the caller owns. Before the first render into it, <see cref="GetBackendHandle"/> throws — there is
/// nothing to sample yet.
/// </remarks>
[CreateAssetMenu("Rendering/Render Texture", "NewRenderTexture", 0)]
public class RenderTexture : ScriptableObject, ITexture
{
    private int _width = 256;
    private int _height = 256;
    private TargetColorFormat _colorFormat = TargetColorFormat.Rgba8;
    private TargetDepthFormat _depthFormat = TargetDepthFormat.Depth24Stencil8;
    private int _msaaSamples = 1;
    private object? _backendHandle;

    /// <summary>Target width in pixels (at least 1).</summary>
    [Range(1, 16384, 1)]
    public int Width
    {
        get => _width;
        set => _width = Math.Max(1, value);
    }

    /// <summary>Target height in pixels (at least 1).</summary>
    [Range(1, 16384, 1)]
    public int Height
    {
        get => _height;
        set => _height = Math.Max(1, value);
    }

    /// <summary>Colour attachment format. Rgba8 (display-ready) matches the graph's composite target.</summary>
    public TargetColorFormat ColorFormat
    {
        get => _colorFormat;
        set => _colorFormat = value == TargetColorFormat.None ? TargetColorFormat.Rgba8 : value;
    }

    /// <summary>Depth attachment format; ignored by drivers that composite into a scratch target first.</summary>
    public TargetDepthFormat DepthFormat
    {
        get => _depthFormat;
        set => _depthFormat = value;
    }

    /// <summary>MSAA samples on the target (1 = none, the composite-shaped default).</summary>
    [Range(1, 8, 1)]
    public int MsaaSamples
    {
        get => _msaaSamples;
        set => _msaaSamples = Math.Clamp(value, 1, 8);
    }

    /// <summary>The backend-neutral shape of this target — the same descriptor vocabulary the render graph pools by.</summary>
    public RenderTargetDescriptor Descriptor => new(
        Math.Max(1, Width), Math.Max(1, Height), 1, ColorFormat, DepthFormat, Math.Max(1, MsaaSamples));

    /// <summary>Whether a driver has created the GPU texture and rendered into it at least once.</summary>
    public bool IsCreated => _backendHandle is not null;

    /// <summary>
    /// The backend texture handle: an <see cref="int"/> GL texture id on OpenGL (0 is never published),
    /// an <c>Overcore.Texture</c> on Veldrid. Throws until a renderer has rendered into this target.
    /// </summary>
    public object GetBackendHandle() => _backendHandle
        ?? throw new InvalidOperationException(
            $"RenderTexture '{Name}' has not been rendered into yet; assign it to a Camera.TargetTexture and render a frame first.");

    /// <summary>Publishes the creating driver's handle. Driver-owned: see the class remarks.</summary>
    internal void SetBackendHandle(object handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _backendHandle = handle;
    }

    /// <summary>Driver-owned GPU state (see remarks): releasing the asset does not free the texture.</summary>
    public void Dispose()
    {
    }
}
