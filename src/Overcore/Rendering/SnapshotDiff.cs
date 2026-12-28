using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>
/// How two captures differ: the pixels that moved, how far, and where the worst of them is.
/// </summary>
/// <param name="Width">Pixels across, from the two images both agreed on.</param>
/// <param name="Height">Pixels down.</param>
/// <param name="Differing">Pixels whose worst channel moved by more than the tolerance.</param>
/// <param name="WorstDelta">The largest single-channel change anywhere, in 0–255.</param>
/// <param name="MeanDelta">The mean per-pixel change, in 0–255, over every pixel — a small area of large change averages
/// down, which is why <paramref name="WorstDelta"/> is reported beside it rather than instead of it.</param>
/// <param name="WorstX">Where the worst change is, in pixels from the left.</param>
/// <param name="WorstY">Where the worst change is, in pixels from the top.</param>
public readonly record struct ImageDiff(
    int Width, int Height, int Differing, float WorstDelta, float MeanDelta, int WorstX, int WorstY)
{
    /// <summary>Pixels compared, which is every pixel of both images.</summary>
    public int Pixels => Width * Height;

    /// <summary>The share of pixels that moved, from zero to one.</summary>
    public float Fraction => Pixels == 0 ? 0f : (float)Differing / Pixels;

    /// <summary>Whether the two captures are the same picture within the tolerance they were compared at.</summary>
    public bool Same => Differing == 0;
}

/// <summary>
/// Compares two captures — the half of a reference-image loop that writes the pictures but cannot say whether they
/// changed.
/// </summary>
/// <remarks>
/// <para>
/// Two renders of the same scene at the same camera are never byte-identical: different encoders, different drivers,
/// different orders of arithmetic in a shader. What is worth knowing is whether the difference is quantisation or a
/// light that stopped being drawn, and that is a question about <em>how many pixels moved, and how far</em> — which is
/// what this returns. The tolerance is therefore part of the comparison rather than an afterthought: a delta of one or
/// two is below the noise floor of a two-pass composite.
/// </para>
/// <para>
/// Sizes must match. A capture of a different resolution is a different camera or a resized window, not a regression,
/// and silently rescaling one to compare would invent a number that looks like a measurement.
/// </para>
/// <para>
/// Nothing here runs in CI: the tests feed it pixel buffers, and comparing two captures of a real frame needs a machine
/// that draws. What it gives that machinery is a single number and a single image, which is what a job needs to fail on
/// and what a person needs to look at.
/// </para>
/// </remarks>
public static class SnapshotDiff
{
    /// <summary>The default tolerance: a channel may move this far and still be the same pixel.</summary>
    /// <remarks>
    /// Two, because the captures this compares have been through tone mapping and a dither or two, and drivers differ by
    /// one on the last bit often enough that a zero tolerance reports every frame as changed.
    /// </remarks>
    public const byte DefaultTolerance = 2;

    /// <summary>Compares two RGBA8 buffers pixel by pixel.</summary>
    /// <param name="first">Four bytes per pixel, one row after another, top row first.</param>
    /// <param name="second">The other image, the same size.</param>
    /// <param name="width">Pixels across.</param>
    /// <param name="height">Pixels down.</param>
    /// <param name="tolerance">How far a channel may move and still count as the same; see <see cref="DefaultTolerance"/>.</param>
    /// <exception cref="InvalidDataException">Either buffer is not the size the dimensions describe.</exception>
    public static ImageDiff Compare(
        ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, int width, int height,
        byte tolerance = DefaultTolerance)
    {
        Validate(first, second, width, height);

        int differing = 0;
        long total = 0;
        int worst = 0;
        int worstX = 0;
        int worstY = 0;

        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int at = pixel * 4;
            int pixelWorst = 0;
            for (int channel = 0; channel < 4; channel++)
            {
                // Alpha counts: a capture that lost its transparency is a difference, and the composite is opaque so
                // this costs nothing in the case the captures are usually compared in.
                int delta = Math.Abs(first[at + channel] - second[at + channel]);
                if (delta > pixelWorst)
                {
                    pixelWorst = delta;
                }
            }

            total += pixelWorst;
            if (pixelWorst > tolerance)
            {
                differing++;
            }

            if (pixelWorst > worst)
            {
                worst = pixelWorst;
                worstX = pixel % width;
                worstY = pixel / width;
            }
        }

        return new ImageDiff(width, height, differing, worst, (float)total / (width * height), worstX, worstY);
    }

    /// <summary>
    /// Compares two PNG captures from disk — the two files a person is looking at side by side.
    /// </summary>
    /// <param name="firstPath">One capture.</param>
    /// <param name="secondPath">The other.</param>
    /// <param name="tolerance">How far a channel may move and still count as the same.</param>
    /// <exception cref="FileNotFoundException">Either file could not be read as an image.</exception>
    /// <exception cref="InvalidDataException">The two captures are not the same size.</exception>
    public static ImageDiff CompareFiles(string firstPath, string secondPath, byte tolerance = DefaultTolerance)
    {
        ImageData first = Read(firstPath);
        ImageData second = Read(secondPath);

        if (first.Width != second.Width || first.Height != second.Height)
        {
            throw new InvalidDataException(
                $"'{firstPath}' is {first.Width}×{first.Height} and '{secondPath}' is {second.Width}×{second.Height}. " +
                "Two captures of different sizes are different cameras, not a regression.");
        }

        return Compare(first.Data, second.Data, first.Width, first.Height, tolerance);
    }

    /// <summary>
    /// Paints the difference: unchanged pixels as a dim grey of the first capture, changed ones in red, scaled by how
    /// far they moved.
    /// </summary>
    /// <param name="first">The reference capture.</param>
    /// <param name="second">The capture being compared.</param>
    /// <param name="width">Pixels across.</param>
    /// <param name="height">Pixels down.</param>
    /// <param name="tolerance">How far a channel may move and still count as the same.</param>
    /// <returns>An RGBA8 image the size of the inputs, ready for <see cref="SnapshotWriter"/>.</returns>
    /// <remarks>
    /// The dim half exists so the picture still says which part of the scene moved — a diff that is red on black says
    /// a pixel changed somewhere, which is not a review.
    /// </remarks>
    public static byte[] Highlight(
        ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, int width, int height,
        byte tolerance = DefaultTolerance)
    {
        Validate(first, second, width, height);
        byte[] output = new byte[width * height * 4];

        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int at = pixel * 4;
            int worst = 0;
            for (int channel = 0; channel < 3; channel++)
            {
                worst = Math.Max(worst, Math.Abs(first[at + channel] - second[at + channel]));
            }

            if (worst > tolerance)
            {
                // Red, brighter the further it moved, so a lighting change reads differently from a stray pixel.
                float strength = Math.Clamp(worst / 64f, 0.25f, 1f);
                output[at] = 255;
                output[at + 1] = (byte)(40f * (1f - strength));
                output[at + 2] = (byte)(40f * (1f - strength));
            }
            else
            {
                // A quarter of the reference's luminance, so the shape of the frame survives the comparison.
                byte grey = (byte)(((first[at] + first[at + 1] + first[at + 2]) / 12));
                output[at] = grey;
                output[at + 1] = grey;
                output[at + 2] = grey;
            }

            output[at + 3] = 255;
        }

        return output;
    }

    /// <summary>One line for a log: how many pixels moved, how far the worst of them did, and where.</summary>
    /// <param name="diff">What the comparison found.</param>
    public static string Describe(in ImageDiff diff) => diff.Same
        ? $"{diff.Width}×{diff.Height} identical within tolerance"
        : $"{diff.Differing} of {diff.Pixels} pixels differ ({diff.Fraction:P1}), worst {diff.WorstDelta:F0} at " +
          $"{diff.WorstX},{diff.WorstY}; mean {diff.MeanDelta:F2}";

    private static void Validate(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);

        int expected = checked(width * height * 4);
        if (first.Length != expected || second.Length != expected)
        {
            throw new InvalidDataException(
                $"A {width}×{height} comparison needs two {expected}-byte images; these are {first.Length} and " +
                $"{second.Length}.");
        }
    }

    private static ImageData Read(string path)
    {
        ImageData? image = ImageLoader.LoadFromFile(path, flipVertical: false);
        if (image is null || image.Value.Data is null)
        {
            throw new FileNotFoundException($"'{path}' is not an image this engine can read.", path);
        }

        return image.Value;
    }
}
