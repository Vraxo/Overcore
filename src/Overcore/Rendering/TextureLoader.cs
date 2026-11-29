using Overcore.Core;
using Overcore.Rendering;
using Veldrid;

namespace Overcore;

public static class TextureLoader
{
    public static Texture LoadTextureFromFile(GraphicsDevice gd, string path, TextureColorSpace colorSpace = TextureColorSpace.Srgb)
    {
        string assetPath = !Path.IsPathRooted(path) && File.Exists(path) ? Path.GetFullPath(path) : path;
        ImageData? image = ImageLoader.LoadFromFile(assetPath);
        if (image is null)
        {
            Console.WriteLine($"[TextureLoader] Error: Texture file not found or could not be decoded at '{path}'");
            return null;
        }

        return CreateTexture(gd, image.Value, colorSpace);
    }

    public static Texture LoadTextureFromMemory(
        GraphicsDevice gd,
        ReadOnlyMemory<byte> encodedImage,
        TextureColorSpace colorSpace = TextureColorSpace.Srgb)
    {
        ImageData? image = ImageLoader.LoadFromMemory(encodedImage);
        if (image is null)
        {
            Console.WriteLine("[TextureLoader] Embedded image could not be decoded.");
            return null;
        }

        return CreateTexture(gd, image.Value, colorSpace);
    }

    private static Texture CreateTexture(GraphicsDevice gd, ImageData image, TextureColorSpace colorSpace)
    {
        ResourceFactory factory = gd.ResourceFactory;
        uint mipLevels = (uint)Math.Floor(Math.Log(Math.Max(image.Width, image.Height), 2)) + 1;

        Veldrid.Texture veldridTexture = factory.CreateTexture(TextureDescription.Texture2D(
            (uint)image.Width,
            (uint)image.Height,
            mipLevels,
            1,
            colorSpace == TextureColorSpace.Srgb
                ? PixelFormat.R8_G8_B8_A8_UNorm_SRgb
                : PixelFormat.R8_G8_B8_A8_UNorm,
            TextureUsage.Sampled | TextureUsage.GenerateMipmaps));

        gd.UpdateTexture(
            veldridTexture,
            image.Data,
            0, 0, 0,
            (uint)image.Width, (uint)image.Height, 1,
            0, 0);

        CommandList cl = factory.CreateCommandList();
        cl.Begin();
        cl.GenerateMipmaps(veldridTexture);
        cl.End();
        gd.SubmitCommands(cl);
        gd.WaitForIdle();
        cl.Dispose();

        TextureView textureView = factory.CreateTextureView(veldridTexture);
        return new Texture(veldridTexture, textureView);
    }
}
