using Overcore.Rendering.Pipeline;
using OpenTK.Graphics.OpenGL4;
using System.Numerics;

namespace Overcore.Rendering.OpenTK;

/// <summary>
/// One frame's Forward+ data as a single packed RGBA32F texture: the light table
/// (<see cref="ForwardPlus.PackLights"/> rows), one texel per screen tile holding its list's offset and length,
/// then the flattened tile lists themselves — three linear regions, addressed by texel index in the shader.
/// </summary>
/// <remarks>
/// <para>
/// One texture rather than three because texture units are the scarce resource on this backend: units 0–15 are
/// already fully owned (material maps, bone palette, shadow maps and matrices, the three environment sets and the
/// BRDF LUT), so the tiled data takes Texture16, the first unit past the guaranteed sixteen. Where a driver
/// reports fewer than 17 image units the texture is never created and <see cref="Supported"/> is false; the
/// upload then returns a zero header and the receivers' loops stay empty rather than sampling a missing texture.
/// </para>
/// <para>
/// The layout mirrors <see cref="OpenGLLocalShadowMatrixTexture"/>'s reasoning: matrix-scale data in uniforms
/// exhausts the fragment stage's default block, and shader storage buffers are not in GL 4.1 as macOS-class
/// drivers expose it. A data texture with nearest filtering is the portable shape. Texel <c>t</c> lives at
/// <c>(t % Width, t / Width)</c>; the shader's <c>TiledTexel</c> helper does that arithmetic.
/// </para>
/// <para>
/// Capacity is bounded rather than open-ended: the table is capped by the light budget and the tile table by the
/// grid, but the flattened lists grow with scene density. Past capacity the packing truncates tile lists (whole
/// tiles keep whole prefixes of their lists) and warns once — a dropped local light is visible, an unbounded
/// allocation per frame would not be acceptable either.
/// </para>
/// </remarks>
internal sealed class OpenGLTiledLightTexture : IDisposable
{
    /// <summary>Texels per row. 2048 is the GL 3.3 minimum maximum texture size, so both dimensions are safe.</summary>
    public const int Width = 2048;

    /// <summary>Rows allocated once at construction; uploads touch only the rows the frame used.</summary>
    public const int MaxHeight = 512;

    /// <summary>Total texels the texture holds: table, tile table and lists together.</summary>
    public const int CapacityTexels = Width * MaxHeight;

    private readonly int _handle;
    private float[] _data = new float[Width * 4];
    private bool _warnedTruncation;
    private bool _disposed;

    public OpenGLTiledLightTexture(TextureUnit unit)
    {
        TextureUnit = unit;

        GL.GetInteger(GetPName.MaxTextureImageUnits, out int maxImageUnits);
        Supported = maxImageUnits > OpenGLSceneRenderer.SamplerIndex(unit);
        if (!Supported)
        {
            return;
        }

        _handle = GL.GenTexture();
        GL.ActiveTexture(unit);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        // Allocated whole, zero-filled, once: per-frame uploads are sub-rectangles into it.
        GL.TexImage2D(
            TextureTarget.Texture2D,
            0,
            PixelInternalFormat.Rgba32f,
            Width,
            MaxHeight,
            0,
            PixelFormat.Rgba,
            PixelType.Float,
            new float[CapacityTexels * 4]);
    }

    /// <summary>The unit this texture lives on, which the renderer binds before drawing.</summary>
    public TextureUnit TextureUnit { get; }

    /// <summary>Whether the driver exposes this texture's unit. When false, uploads are no-ops returning a zero header.</summary>
    public bool Supported { get; }

    /// <summary>
    /// Packs one frame's table and assignment and uploads the used rows. Returns the header the receivers put in
    /// their <c>uTiledLights</c> uniform: tile columns, tile rows, the table's texel count (the tile table starts
    /// there, the lists right after the tile table), and a spare lane. A zero header disables the shader loops.
    /// </summary>
    public Vector4 Upload(Vector4[] packedRows, ForwardPlus.TileAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(packedRows);
        ArgumentNullException.ThrowIfNull(assignment);
        if (!Supported || packedRows.Length == 0)
        {
            return Vector4.Zero;
        }

        int tableTexels = packedRows.Length;
        int tileCount = assignment.Cols * assignment.Rows;
        if (tableTexels + tileCount > CapacityTexels)
        {
            WarnTruncation();
            return Vector4.Zero;
        }

        int listCapacity = CapacityTexels - tableTexels - tileCount;
        int upperTexels = tableTexels + tileCount + Math.Min(assignment.LightIndices.Length, listCapacity);
        int upperRows = (upperTexels + Width - 1) / Width;
        if (_data.Length < upperRows * Width * 4)
        {
            _data = new float[upperRows * Width * 4];
        }

        // Region 1: the light table, four texels per light, in surviving order.
        for (int i = 0; i < tableTexels; i++)
        {
            _data[i * 4 + 0] = packedRows[i].X;
            _data[i * 4 + 1] = packedRows[i].Y;
            _data[i * 4 + 2] = packedRows[i].Z;
            _data[i * 4 + 3] = packedRows[i].W;
        }

        // Regions 2 and 3 together: each tile's (offset, count) texel, and its entries at listBase + offset.
        // A tile that no longer fits keeps the prefix that fit; later tiles then pack from there, still whole
        // texels at correct offsets, so no tile ever reads another tile's entries.
        int listBase = tableTexels + tileCount;
        int offset = 0;
        for (int tile = 0; tile < tileCount; tile++)
        {
            int available = assignment.TileOffsets[tile + 1] - assignment.TileOffsets[tile];
            int count = Math.Min(available, Math.Max(0, listCapacity - offset));
            if (count < available)
            {
                WarnTruncation();
            }

            int entry = (tableTexels + tile) * 4;
            _data[entry + 0] = offset;
            _data[entry + 1] = count;
            _data[entry + 2] = 0f;
            _data[entry + 3] = 0f;

            int source = assignment.TileOffsets[tile];
            int destination = (listBase + offset) * 4;
            for (int k = 0; k < count; k++)
            {
                _data[destination + k * 4 + 0] = assignment.LightIndices[source + k];
                _data[destination + k * 4 + 1] = 0f;
                _data[destination + k * 4 + 2] = 0f;
                _data[destination + k * 4 + 3] = 0f;
            }

            offset += count;
        }

        int totalTexels = listBase + offset;
        int rowsUsed = Math.Max(1, (totalTexels + Width - 1) / Width);
        Array.Clear(_data, totalTexels * 4, rowsUsed * Width * 4 - totalTexels * 4);

        GL.ActiveTexture(TextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
        GL.TexSubImage2D(
            TextureTarget.Texture2D,
            0,
            0,
            0,
            Width,
            rowsUsed,
            PixelFormat.Rgba,
            PixelType.Float,
            _data);

        return new Vector4(assignment.Cols, assignment.Rows, tableTexels, 0f);
    }

    /// <summary>Binds the texture on its unit. Called once per frame before the colour passes draw.</summary>
    public void Bind()
    {
        if (!Supported)
        {
            return;
        }

        GL.ActiveTexture(TextureUnit);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
    }

    private void WarnTruncation()
    {
        if (_warnedTruncation)
        {
            return;
        }

        _warnedTruncation = true;
        Overcore.Core.Logging.Logger.Warning(
            "[Forward+] Tiled light data exceeds the light-table texture; some tiles will miss local lights this frame.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_handle != 0)
        {
            GL.DeleteTexture(_handle);
        }

        _disposed = true;
    }
}
