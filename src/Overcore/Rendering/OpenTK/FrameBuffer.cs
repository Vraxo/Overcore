using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

internal sealed class Framebuffer : IDisposable
{
    public int Handle { get; }
    public int ColorTexture { get; }
    public int? DepthStencilRenderbuffer { get; }

    /// <summary>The sampleable depth texture, when the builder was asked for one (the §4.4 prepass).</summary>
    public int? DepthTexture { get; }

    public Framebuffer(int handle, int colorTexture, int? depthStencilRenderbuffer = null, int? depthTexture = null)
    {
        Handle = handle;
        ColorTexture = colorTexture;
        DepthStencilRenderbuffer = depthStencilRenderbuffer;
        DepthTexture = depthTexture;
    }

    public void Dispose()
    {
        GL.DeleteFramebuffer(Handle);
        GL.DeleteTexture(ColorTexture);
        if (DepthStencilRenderbuffer.HasValue)
        {
            GL.DeleteRenderbuffer(DepthStencilRenderbuffer.Value);
        }

        if (DepthTexture.HasValue)
        {
            GL.DeleteTexture(DepthTexture.Value);
        }

        GC.SuppressFinalize(this);
    }
}