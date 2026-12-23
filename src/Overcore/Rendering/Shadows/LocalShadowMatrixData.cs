using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>
/// Packs the local shadow matrices and atlas rects into the row of vec4 texels the OpenGL receiver samples.
/// </summary>
/// <remarks>
/// <para>
/// Kept separate from the GL upload so the layout is testable without a graphics context. The matrices come
/// first, in slot order (slot <c>i</c> is face <c>i</c> of the atlas admission order, four consecutive RGBA
/// texels each), and one rect texel per slot follows at <see cref="RectTexelOffset"/>: (minU, minV, sizeU,
/// sizeV) of that face's atlas tile. Matrices and rects ride one texture so the receiver spends one sampler
/// unit on both. Unused matrix slots are identity and unused rects are zero, so a slot the frame did not
/// fill transforms by identity and samples a degenerate rect at the atlas corner — neither is reachable,
/// because the receiver loop only walks admitted lights.
/// </para>
/// <para>
/// The floats are written in <see cref="Matrix4x4"/> field order — row 0, then row 1, and so on — because that is
/// exactly the memory order <c>GL.UniformMatrix4(..., transpose: false)</c> sent for the old array. GL reads that
/// sequence as columns, so the matrix a shader sees has the System.Numerics matrix's rows as its columns; the new
/// shader reconstructs it with <c>mat4(row0, row1, row2, row3)</c>, whose arguments are also columns. Both paths
/// therefore compute <c>v * M</c> for the row-vector convention <see cref="Matrix4x4"/> uses.
/// </para>
/// </remarks>
internal static class LocalShadowMatrixData
{
    /// <summary>One slot per atlas face (<see cref="LocalShadowAtlas.MaxFaces"/> point/spot faces).</summary>
    public const int MatrixCount = LocalShadowAtlas.MaxFaces;

    /// <summary>One RGBA texel per matrix row.</summary>
    public const int TexelsPerMatrix = 4;

    /// <summary>Texel where the rect row starts: after every matrix.</summary>
    public const int RectTexelOffset = MatrixCount * TexelsPerMatrix;

    /// <summary>Width of the data texture in texels: matrix texels plus one rect texel per slot.</summary>
    public const int Width = RectTexelOffset + MatrixCount;

    /// <summary>Four floats per texel.</summary>
    public const int FloatCount = Width * 4;

    /// <summary>
    /// Writes <see cref="MatrixCount"/> matrices (16 row-major floats each) and one atlas rect per slot into
    /// <paramref name="destination"/>.
    /// </summary>
    /// <param name="frame">The frame whose local-light views and tiles are packed. Unused slots become identity matrices and zero rects.</param>
    /// <param name="destination">At least <see cref="FloatCount"/> floats.</param>
    public static void Pack(ShadowFrame frame, Span<float> destination)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (destination.Length < FloatCount)
        {
            throw new ArgumentException(
                $"The destination needs {FloatCount} floats, got {destination.Length}.", nameof(destination));
        }

        for (int index = 0; index < MatrixCount; index++)
        {
            Write(destination.Slice(index * 16, 16), Matrix4x4.Identity);
        }

        destination.Slice(RectTexelOffset * 4, MatrixCount * 4).Clear();

        float inverseSide = 1f / LocalShadowAtlas.Side;
        foreach (LocalShadowLight light in frame.LocalLights)
        {
            int faces = Math.Min(Math.Min(light.FaceCount, light.ViewProjections.Length), light.Tiles.Length);
            for (int face = 0; face < faces; face++)
            {
                int slot = light.FirstSlot + face;
                if ((uint)slot >= MatrixCount)
                {
                    continue;
                }

                Write(destination.Slice(slot * 16, 16), light.ViewProjections[face]);
                Vector4 tile = light.Tiles[face];
                destination[(RectTexelOffset + slot) * 4 + 0] = tile.X * inverseSide;
                destination[(RectTexelOffset + slot) * 4 + 1] = tile.Y * inverseSide;
                destination[(RectTexelOffset + slot) * 4 + 2] = tile.Z * inverseSide;
                destination[(RectTexelOffset + slot) * 4 + 3] = tile.W * inverseSide;
            }
        }
    }

    private static void Write(Span<float> destination, Matrix4x4 matrix)
    {
        destination[0] = matrix.M11;
        destination[1] = matrix.M12;
        destination[2] = matrix.M13;
        destination[3] = matrix.M14;
        destination[4] = matrix.M21;
        destination[5] = matrix.M22;
        destination[6] = matrix.M23;
        destination[7] = matrix.M24;
        destination[8] = matrix.M31;
        destination[9] = matrix.M32;
        destination[10] = matrix.M33;
        destination[11] = matrix.M34;
        destination[12] = matrix.M41;
        destination[13] = matrix.M42;
        destination[14] = matrix.M43;
        destination[15] = matrix.M44;
    }
}