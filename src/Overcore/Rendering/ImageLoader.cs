using Overcore.Core.Logging;
using Overcore.Utils;
using StbImageSharp;

namespace Overcore.Core;

public static class ImageLoader
{
    public static ImageData? LoadFromFile(string path, bool flipVertical = true)
    {
        using var stream = ProjectFiles.Open(path);

        if (stream is null)
        {
            Logger.Error($"[ImageLoader] Error: Image file not found at '{path}'");
            return null;
        }

        try
        {
            int originalFlipState = StbImage.stbi__vertically_flip_on_load_global;
            StbImage.stbi_set_flip_vertically_on_load(flipVertical ? 1 : 0);

            ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);

            StbImage.stbi_set_flip_vertically_on_load(originalFlipState);

            return new ImageData { Data = image.Data, Width = image.Width, Height = image.Height };
        }
        catch (Exception e)
        {
            Logger.Error($"[ImageLoader] Error loading image '{path}': {e.Message}");
            return null;
        }
    }

    /// <summary>Decodes an encoded PNG/JPEG payload, including one carried inside a GLB buffer.</summary>
    public static ImageData? LoadFromMemory(ReadOnlyMemory<byte> encodedImage, bool flipVertical = true)
    {
        if (encodedImage.IsEmpty)
            return null;

        int originalFlipState = StbImage.stbi__vertically_flip_on_load_global;
        try
        {
            StbImage.stbi_set_flip_vertically_on_load(flipVertical ? 1 : 0);
            using MemoryStream stream = new(encodedImage.ToArray(), writable: false);
            ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            return new ImageData { Data = image.Data, Width = image.Width, Height = image.Height };
        }
        catch (Exception e)
        {
            Logger.Error($"[ImageLoader] Error decoding embedded image: {e.Message}");
            return null;
        }
        finally
        {
            StbImage.stbi_set_flip_vertically_on_load(originalFlipState);
        }
    }
}
