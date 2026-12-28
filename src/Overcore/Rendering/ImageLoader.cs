using Overcore.Core.Logging;
using Overcore.Rendering;
using Overcore.Utils;
using StbImageSharp;

namespace Overcore.Core;

/// <summary>
/// Turns an image file into RGBA8 pixels: PNG and JPEG through StbImage, and <c>.ktx2</c> through
/// <see cref="Ktx2"/> — which also means BC1/BC2/BC3/BC4/BC5 data arrives here as pixels like everything else.
/// </summary>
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
            // A KTX2 is not something StbImage can look at, and its identifier is what says so — an extension can lie,
            // and a file renamed to .ktx2 should still say what it is rather than fail as a corrupt PNG.
            byte[]? ktx2 = ReadIfKtx2(stream);
            if (ktx2 is not null)
            {
                return Ktx2.Decode(ktx2, flipVertical);
            }

            stream.Position = 0;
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

    /// <summary>
    /// Decodes an encoded PNG/JPEG payload, including one carried inside a GLB buffer. A KTX2 payload is decoded too,
    /// which is what a material pointing at a compressed texture ends up doing.
    /// </summary>
    public static ImageData? LoadFromMemory(ReadOnlyMemory<byte> encodedImage, bool flipVertical = true)
    {
        if (encodedImage.IsEmpty)
            return null;

        if (Ktx2.Is(encodedImage.Span))
        {
            try
            {
                return Ktx2.Decode(encodedImage, flipVertical);
            }
            catch (Exception e)
            {
                Logger.Error($"[ImageLoader] Error decoding KTX2 image: {e.Message}");
                return null;
            }
        }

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

    // The whole file when it starts like a KTX2, and nothing otherwise — leaving the stream where it was.
    private static byte[]? ReadIfKtx2(Stream stream)
    {
        if (!stream.CanSeek)
        {
            return null;
        }

        Span<byte> head = stackalloc byte[12];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (read < head.Length || !Ktx2.Is(head))
        {
            stream.Position = 0;
            return null;
        }

        using MemoryStream copy = new();
        stream.Position = 0;
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
