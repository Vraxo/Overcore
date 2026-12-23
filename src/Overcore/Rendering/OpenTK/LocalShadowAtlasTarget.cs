using OpenTK.Graphics.OpenGL4;
using System.Numerics;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// The local shadow atlas as one 2D depth texture: every admitted point/spot face renders into its own
/// tile of this single texture (see <see cref="Overcore.Rendering.Shadows.LocalShadowAtlas"/>).
/// </summary>
/// <remarks>
/// A sibling of <see cref="ShadowDepthTarget"/>, which stays the cascades' array target: the atlas is
/// deliberately not an array, because tiles of different sizes cannot be layers of one texture. Depth
/// only, NEAREST sampling, clamped — the same terms as the cascade target, so receivers on both paths
/// reason about them the same way. The framebuffer is bound whole-texture; per face the caller sets the
/// tile viewport with <see cref="SetTileViewport"/> and draws. Clearing is whole-texture and happens once
/// per frame before any face draws: tiles are disjoint, so a face never reads depth another face left
/// behind, and a texel no caster covered stays at the far plane ("nothing occludes").
/// </remarks>
internal sealed class LocalShadowAtlasTarget : IDisposable
{
    private readonly int _framebuffer;
    private readonly int _texture;
    private bool _disposed;

    /// <param name="side">Texels on a side (the atlas is square).</param>
    public LocalShadowAtlasTarget(int side)
    {
        Side = Math.Max(1, side);

        _texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _texture);
        GL.TexImage2D(
            TextureTarget.Texture2D,
            0,
            PixelInternalFormat.DepthComponent24,
            Side,
            Side,
            0,
            PixelFormat.DepthComponent,
            PixelType.UnsignedInt,
            IntPtr.Zero);

        // NEAREST and clamp, as on the cascade target: Repeat would wrap a tile's far edge onto its near
        // side, and filtering would blend across tile borders into a neighbouring light's depths.
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBaseLevel, 0);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, 0);

        _framebuffer = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        GL.FramebufferTexture2D(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.DepthAttachment,
            TextureTarget.Texture2D,
            _texture,
            0);

        FramebufferErrorCode status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != FramebufferErrorCode.FramebufferComplete)
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            Dispose();

            throw new InvalidOperationException(
                $"[LocalShadowAtlasTarget] The {Side}x{Side} atlas framebuffer is incomplete: {status}");
        }

        // Depth only, as on the cascade target.
        GL.DrawBuffer(DrawBufferMode.None);
        GL.ReadBuffer(ReadBufferMode.None);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    /// <summary>Texels on a side.</summary>
    public int Side { get; }

    /// <summary>The texture handle, for a receiver to sample.</summary>
    public int Texture => _texture;

    /// <summary>Binds the atlas framebuffer whole. The caller clears it and sets tile viewports per face.</summary>
    public void Bind() => GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);

    /// <summary>Clears the whole atlas to the far plane, so every tile starts at "nothing occludes".</summary>
    public void Clear()
    {
        GL.ClearDepth(1.0);
        GL.Clear(ClearBufferMask.DepthBufferBit);
    }

    /// <summary>Sizes the viewport to one face's tile (a texel rect, origin bottom-left).</summary>
    public void SetTileViewport(Vector4 tile) =>
        GL.Viewport((int)tile.X, (int)tile.Y, (int)tile.Z, (int)tile.W);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        GL.DeleteFramebuffer(_framebuffer);
        GL.DeleteTexture(_texture);
        _disposed = true;
    }
}
