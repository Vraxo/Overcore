using OpenTK.Graphics.OpenGL4;
using System.Runtime.InteropServices;
using Overcore.Rendering;

namespace Overcore.Rendering.OpenTK;

internal static class EnvironmentMapUploader
{
    public static OpenTKTexture Upload(Half[][] faces, int size, bool mipmapped)
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, handle);
        for (int face = 0; face < 6; face++)
        {
            byte[] bytes = MemoryMarshal.AsBytes(faces[face].AsSpan()).ToArray();
            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba16f,
                size, size, 0, PixelFormat.Rgba, PixelType.HalfFloat, bytes);
        }
        SetParameters(mipmapped);
        return new OpenTKTexture(handle, TextureTarget.TextureCubeMap, mipmapped ? MathF.Floor(MathF.Log2(size)) : 0f);
    }

    public static OpenTKTexture Upload(IReadOnlyList<Half[][]> mips, int baseSize)
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.TextureCubeMap, handle);
        for (int level = 0; level < mips.Count; level++)
        {
            int size = Math.Max(1, baseSize >> level);
            for (int face = 0; face < 6; face++)
            {
                byte[] bytes = MemoryMarshal.AsBytes(mips[level][face].AsSpan()).ToArray();
                GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, level, PixelInternalFormat.Rgba16f,
                    size, size, 0, PixelFormat.Rgba, PixelType.HalfFloat, bytes);
            }
        }
        SetParameters(mipmapped: true);
        return new OpenTKTexture(handle, TextureTarget.TextureCubeMap, mips.Count - 1);
    }

    private static void SetParameters(bool mipmapped)
    {
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter,
            (int)(mipmapped ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
        GL.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
    }
}
