using OpenTK.Graphics.OpenGL4;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// The local shadow data as one RGBA32F row: four texels per mat4 for every atlas slot, then one rect texel per slot.
/// </summary>
/// <remarks>
/// <para>
/// They are matrix data, not uniforms. Keeping 24 mat4 values in the fragment stage's default uniform block consumes
/// 384 components on a stage whose GL 3.3 minimum is 1024, and the rest of the scene shader used enough of that
/// budget that drivers with little headroom could refuse to link the scene program. The bone palette already uses
/// this same data-texture pattern for the same reason.
/// </para>
/// <para>
/// The layout is <see cref="Overcore.Rendering.Shadows.LocalShadowMatrixData"/>'s, so it is testable without a
/// context; this type owns only the GL handle and the upload. One instance serves both the static and skinned
/// programs because the matrices are frame data, not per-program state.
/// </para>
/// </remarks>
internal sealed class OpenGLLocalShadowMatrixTexture : IDisposable
{
    /// <summary>Four RGBA texels per matrix.</summary>
    public const int TexelsPerMatrix = Overcore.Rendering.Shadows.LocalShadowMatrixData.TexelsPerMatrix;

    /// <summary>One slot per atlas face.</summary>
    public const int MatrixCount = Overcore.Rendering.Shadows.LocalShadowMatrixData.MatrixCount;

    public const int Width = Overcore.Rendering.Shadows.LocalShadowMatrixData.Width;

    private readonly int _handle;
    private bool _disposed;

    public OpenGLLocalShadowMatrixTexture(TextureUnit unit)
    {
        TextureUnit = unit;

        _handle = GL.GenTexture();
        GL.ActiveTexture(unit);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
    }

    /// <summary>The unit this texture lives on, which the renderer binds before drawing.</summary>
    public TextureUnit TextureUnit { get; }

    public int Handle => _handle;

    /// <summary>
    /// Uploads one row of matrices and rects (see <see cref="LocalShadowMatrixData"/>) in the row-major order <c>GL.UniformMatrix4(..., transpose: false)</c>
    /// consumed. Allocation and upload happen together so the texture is never left uninitialized.
    /// </summary>
    public void Upload(float[] matrices)
    {
        ArgumentNullException.ThrowIfNull(matrices);
        if (matrices.Length != Width * 4)
        {
            throw new ArgumentException(
                $"Expected {Width * 4} floats for {MatrixCount} matrices, got {matrices.Length}.",
                nameof(matrices));
        }

        GL.ActiveTexture(TextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
        GL.TexImage2D(
            TextureTarget.Texture2D,
            0,
            PixelInternalFormat.Rgba32f,
            Width,
            1,
            0,
            PixelFormat.Rgba,
            PixelType.Float,
            matrices);
    }

    public void Bind()
    {
        GL.ActiveTexture(TextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        GL.DeleteTexture(_handle);
        _disposed = true;
    }
}