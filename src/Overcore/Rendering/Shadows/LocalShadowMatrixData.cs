using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>
/// Packs the local shadow matrices into the row of vec4 texels the OpenGL receiver samples.
/// </summary>
/// <remarks>
/// <para>
/// Kept separate from the GL upload so the layout is testable without a graphics context. The order is the one the
/// old <c>mat4[24]</c> uniform array had: slot <c>i</c> is texture layer <c>i</c>, and each matrix occupies four
/// consecutive RGBA texels. Four point/spot lights with six cube faces each is 24 matrices.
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
    /// <summary>Four point/spot shadow lights, six cube faces each.</summary>
    public const int MatrixCount = 24;

    /// <summary>One RGBA texel per matrix row.</summary>
    public const int TexelsPerMatrix = 4;

    /// <summary>Width of the data texture in texels.</summary>
    public const int Width = MatrixCount * TexelsPerMatrix;

    /// <summary>Four floats per texel.</summary>
    public const int FloatCount = Width * 4;

    /// <summary>
    /// Writes <see cref="MatrixCount"/> matrices, 16 row-major floats each, into <paramref name="destination"/>.
    /// </summary>
    /// <param name="frame">The frame whose local-light views are packed. Unused slots become identity.</param>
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

        foreach (LocalShadowLight light in frame.LocalLights)
        {
            int faces = Math.Min(light.FaceCount, light.ViewProjections.Length);
            for (int face = 0; face < faces; face++)
            {
                int layer = light.FirstLayer + face;
                if ((uint)layer >= MatrixCount)
                {
                    continue;
                }

                Write(destination.Slice(layer * 16, 16), light.ViewProjections[face]);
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