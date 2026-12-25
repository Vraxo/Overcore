using Overcore.Core.Logging;
using Overcore.Rendering;
using System.Runtime.InteropServices;
using Veldrid;

namespace Overcore.Core;

public class Snapshotter : IDisposable
{
    private readonly GraphicsDevice _graphicsDevice;
    private Veldrid.Texture _stagingTexture;
    private bool _snapshotPending;
    private uint _width;
    private uint _height;

    public Snapshotter(GraphicsDevice graphicsDevice)
    {
        _graphicsDevice = graphicsDevice;
    }

    public void RecordCopyCommand(CommandList cl, Veldrid.Texture source)
    {
        if (source is null)
        {
            return;
        }

        // Ensure the staging texture is the correct size
        if (_stagingTexture is null || _width != source.Width || _height != source.Height)
        {
            _stagingTexture?.Dispose();
            _width = source.Width;
            _height = source.Height;
            _stagingTexture = _graphicsDevice.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
                _width, _height, 1, 1, source.Format, TextureUsage.Staging));
        }

        cl.CopyTexture(source, _stagingTexture);
        _snapshotPending = true;
    }

    /// <summary>Saves the copied frame as a PNG, if a copy was recorded since the last save.</summary>
    /// <param name="path">Where to write. The extension is replaced with <c>.png</c>.</param>
    /// <remarks>
    /// The staging texture keeps the swapchain's format, which is <c>B8_G8_R8_A8</c> on most platforms but not all,
    /// so the channel order is read from the texture rather than assumed; a wrong assumption here produces a
    /// plausible-looking image with red and blue traded, which is the kind of bug a screenshot comparison would blame
    /// on the renderer.
    /// </remarks>
    public void SaveCopiedData(string path)
    {
        if (!_snapshotPending || _stagingTexture is null)
        {
            return;
        }

        try
        {
            MappedResource mapped = _graphicsDevice.Map(_stagingTexture, MapMode.Read);
            try
            {
                int width = (int)_width;
                int height = (int)_height;
                int rowPitch = (int)mapped.RowPitch;
                byte[] raw = new byte[checked(rowPitch * height)];
                Marshal.Copy(mapped.Data, raw, 0, raw.Length);

                bool bgra = _stagingTexture.Format is PixelFormat.B8_G8_R8_A8_UNorm
                    or PixelFormat.B8_G8_R8_A8_UNorm_SRgb;
                byte[] rgba = new byte[checked(width * height * 4)];
                for (int y = 0; y < height; y++)
                {
                    int source = y * rowPitch;
                    int target = y * width * 4;
                    for (int x = 0; x < width; x++, source += 4, target += 4)
                    {
                        rgba[target] = raw[source + (bgra ? 2 : 0)];
                        rgba[target + 1] = raw[source + 1];
                        rgba[target + 2] = raw[source + (bgra ? 0 : 2)];
                        rgba[target + 3] = raw[source + 3];
                    }
                }

                // The staging copy starts at the top row, so nothing needs flipping.
                _ = SnapshotWriter.Save(path, rgba, width, height, rowsBottomUp: false);
            }
            finally
            {
                _graphicsDevice.Unmap(_stagingTexture);
                _snapshotPending = false;
            }
        }
        catch (Exception e)
        {
            Logger.Error($"[Snapshotter] Error saving snapshot: {e.Message}");
        }
    }

    public void Dispose()
    {
        _stagingTexture?.Dispose();
    }
}