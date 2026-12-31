using Overcore.Attributes;
using Overcore.Core;
using StbImageSharp;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A sky with no cubemap asset: an analytic five-stop gradient, a sun glow and disc, and a drifting
/// cumulus-and-cirrus deck — Lootopia's <c>sky.ts</c> rebuilt as a scene component both backends draw
/// procedurally. When <see cref="CloudTextureName"/> names a texture (the template ships Lootopia's
/// raymarched panorama), the fragment shader samples it exactly as the browser build does; without
/// one it fbm-sculpts the same deck from noise. Either way <see cref="Sample"/> is the CPU mirror of
/// the shader sky, and <see cref="BakeFaces"/> renders it into the six faces the image-based lighting
/// bake consumes — so ambient light and reflections match what is on screen, clouds included, with
/// the sun disc excluded because the directional light supplies it.
/// </summary>
/// <remarks>
/// Colours are linear HDR values in the space the skybox pass writes. The defaults are Lootopia's
/// Chapter-4 palette: saturated blue overhead easing into a pale horizon, sun from
/// <c>(−32, 52, 25)</c> normalised. The first enabled <see cref="ProceduralSky"/> in the scene wins;
/// an authored <see cref="Skybox"/> cubemap wins over it.
/// </remarks>
public class ProceduralSky : Component
{
    /// <summary>The colour overhead. Lootopia's zenith stop.</summary>
    [ColorUsage]
    public Vector3 Zenith { get; set; } = new(0.020f, 0.105f, 0.400f);

    /// <summary>Upper-sky stop, between zenith and horizon.</summary>
    [ColorUsage]
    public Vector3 Upper { get; set; } = new(0.048f, 0.215f, 0.620f);

    /// <summary>Middle-sky stop, the broad band above the horizon.</summary>
    [ColorUsage]
    public Vector3 Middle { get; set; } = new(0.145f, 0.410f, 0.790f);

    /// <summary>Horizon haze; distant terrain fogs into exactly this tone, so it should match the scene fog colour.</summary>
    [ColorUsage]
    public Vector3 Haze { get; set; } = Srgb(0x9C, 0xC4, 0xE4);

    /// <summary>Direction <em>towards</em> the sun, normalised when sampled. Lootopia's is (−32, 52, 25).</summary>
    public Vector3 SunDirection { get; set; } = Vector3.Normalize(new Vector3(-32f, 52f, 25f));

    /// <summary>Warm tint carried by the sun glow around the disc.</summary>
    [ColorUsage]
    public Vector3 SunTint { get; set; } = new(1.0f, 0.82f, 0.56f);

    /// <summary>Ground bounce below the horizon (seen only past the terrain's edge, and by the environment bake).</summary>
    [ColorUsage]
    public Vector3 Ground { get; set; } = new(0.175f, 0.170f, 0.075f);

    /// <summary>
    /// Cumulus coverage, 0 (clear) to 1 (decked). With <see cref="CloudTextureName"/> it scales the
    /// panorama's alpha; without one it moves the fbm threshold.
    /// </summary>
    [Range(0f, 1f, 0.01f)]
    public float CloudCoverage { get; set; } = 0.65f;

    /// <summary>Optional raymarched cloud panorama asset (a <c>u,v</c> azimuth/elevation texture). Empty means procedural fbm clouds.</summary>
    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string CloudTextureName { get; set; } = string.Empty;

    /// <summary>
    /// Strength of the captured sky as ambient light: baked into the faces, so 1.12 is Lootopia's
    /// island environment intensity.
    /// </summary>
    [Range(0f, 4f, 0.01f)]
    public float AmbientIntensity { get; set; } = 1.12f;

    private ImageResult[]? _faces;
    private int _facesHash;

    /// <summary>
    /// The sky in a direction at a moment: the exact function the skybox fragment shader evaluates
    /// (with fbm clouds standing in for the panorama when this CPU mirror is asked). With
    /// <paramref name="environmentCapture"/> the sun disc is dropped and the result desaturated the
    /// way Lootopia's PMREM capture is, because skylight reaching the ground is less saturated than
    /// the dome itself.
    /// </summary>
    public Vector3 Sample(Vector3 direction, float time, bool environmentCapture = false)
    {
        direction = Vector3.Normalize(direction);
        Vector3 sunDir = Vector3.Normalize(SunDirection);
        float h = MathF.Max(direction.Y, 0f);
        float sunAmt = MathF.Max(Vector3.Dot(direction, sunDir), 0f);

        Vector3 sky = Vector3.Lerp(Haze, Middle, Smoothstep(0f, 0.17f, h));
        sky = Vector3.Lerp(sky, Upper, Smoothstep(0.10f, 0.42f, h));
        sky = Vector3.Lerp(sky, Zenith, Smoothstep(0.36f, 0.95f, h));

        float glow = MathF.Exp(-h * 5.5f);
        sky += SunTint * ((MathF.Pow(sunAmt, 6f) * 0.10f * (0.35f + glow)) + (MathF.Pow(sunAmt, 60f) * 0.32f));
        float disc = environmentCapture ? 0f : Smoothstep(0.99925f, 0.99965f, sunAmt);

        if (direction.Y > -0.02f)
        {
            sky = ApplyCloudsCpu(sky, direction, sunAmt, time);
            disc *= 1f - CloudAlphaCpu(direction, time);
        }

        sky += new Vector3(1.0f, 0.93f, 0.78f) * disc * 9.0f;

        // Ground bounce for the environment capture; hidden behind terrain in the main view.
        Vector3 ground = Vector3.Lerp(Haze * 0.72f, Ground, Smoothstep(0f, 0.22f, -direction.Y));
        sky = direction.Y < 0f ? ground : sky;

        if (environmentCapture)
        {
            float luma = (sky.X * 0.2126f) + (sky.Y * 0.7152f) + (sky.Z * 0.0722f);
            sky = Vector3.Lerp(sky, new Vector3(luma) * new Vector3(1.05f, 1.0f, 0.94f), 0.38f);
            sky *= AmbientIntensity;
        }

        return sky;
    }

    /// <summary>
    /// The six sRGB faces (Right, Left, Top, Bottom, Front, Back — <see cref="EnvironmentMapBaker"/>'s
    /// order) of this sky at environment-capture settings, cached until a parameter changes. This is
    /// what the renderers hand the IBL bake when a scene has a procedural sky instead of a cubemap.
    /// </summary>
    public ImageResult[] BakeFaces(int size = 64)
    {
        int hash = ParamHash(size);
        if (_faces is not null && _facesHash == hash)
        {
            return _faces;
        }

        var faces = new ImageResult[6];
        for (int face = 0; face < 6; face++)
        {
            byte[] data = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                float t = (((y + 0.5f) / size) * 2f) - 1f;
                for (int x = 0; x < size; x++)
                {
                    float s = (((x + 0.5f) / size) * 2f) - 1f;
                    Vector3 direction = FaceDirection(face, s, t);
                    Vector3 color = Sample(direction, 0f, environmentCapture: true);
                    int offset = ((y * size) + x) * 4;
                    data[offset] = ToSrgbByte(color.X);
                    data[offset + 1] = ToSrgbByte(color.Y);
                    data[offset + 2] = ToSrgbByte(color.Z);
                    data[offset + 3] = 255;
                }
            }

            faces[face] = new ImageResult
            {
                Data = data,
                Width = size,
                Height = size,
                SourceComp = ColorComponents.RedGreenBlueAlpha,
                Comp = ColorComponents.RedGreenBlueAlpha,
            };
        }

        _faces = faces;
        _facesHash = hash;
        return faces;
    }

    /// <summary>
    /// The resource-manager cache name for this sky's baked faces: it changes exactly when a
    /// parameter does, so a retuned sky rebakes instead of serving the old cubemap.
    /// </summary>
    public string CacheName => $"procedural-sky:{ParamHash(64):X8}";

    private int ParamHash(int size)
    {
        unchecked
        {
            int hash = size * 31;
            hash = (hash * 31) + Zenith.GetHashCode();
            hash = (hash * 31) + Upper.GetHashCode();
            hash = (hash * 31) + Middle.GetHashCode();
            hash = (hash * 31) + Haze.GetHashCode();
            hash = (hash * 31) + SunDirection.GetHashCode();
            hash = (hash * 31) + SunTint.GetHashCode();
            hash = (hash * 31) + Ground.GetHashCode();
            hash = (hash * 31) + CloudCoverage.GetHashCode();
            hash = (hash * 31) + AmbientIntensity.GetHashCode();
            return hash;
        }
    }

    // The fbm deck, CPU side. Mirrors the shader's no-texture branch: the panorama supplies the
    // volumes when bound, live noise frays their edges; here the noise is the volumes.
    private Vector3 ApplyCloudsCpu(Vector3 sky, Vector3 direction, float sunAmt, float time)
    {
        float alpha = CloudAlphaCpu(direction, time, out float density, out Vector2 q);
        if (alpha <= 0.001f)
        {
            return sky;
        }

        float cirrus = Smoothstep(0.55f, 0.82f, WFbm((q * 0.9f) + new Vector2(31f, 7f))) * 0.42f
            * Smoothstep(0f, 0.10f, direction.Y);
        Vector3 cirrusCol = Vector3.Lerp(new Vector3(0.72f, 0.80f, 0.92f), new Vector3(1.0f, 0.94f, 0.84f), MathF.Pow(sunAmt, 3f));
        sky = Vector3.Lerp(sky, cirrusCol, Math.Clamp(cirrus, 0f, 1f));

        // Baked-style shading: density reads as transmittance, brightness as relief.
        Vector3 lit = new Vector3(1.22f, 1.10f, 0.92f) * (0.10f + (density * 1.25f));
        Vector3 cloud = (lit * 0.92f) + (new Vector3(0.150f, 0.215f, 0.345f) * 0.62f);
        cloud += new Vector3(1.3f, 1.05f, 0.70f) * MathF.Pow(sunAmt, 9f) * (1f - alpha) * 0.75f;
        sky = Vector3.Lerp(sky, cloud, alpha * (0.55f + (0.45f * Smoothstep(0f, 0.10f, direction.Y))));
        return sky;
    }

    private float CloudAlphaCpu(Vector3 direction, float time) => CloudAlphaCpu(direction, time, out _, out _);

    private float CloudAlphaCpu(Vector3 direction, float time, out float density, out Vector2 q)
    {
        q = new Vector2(direction.X, direction.Z) / (direction.Y + 0.16f) + new Vector2(time * 0.0004f, time * 0.0004f);
        float detail = WFbm(q * 7.0f) - 0.5f;
        float fine = WFbm((q * 23.0f) + new Vector2(5f, 5f)) - 0.5f;
        float billow = (detail * 0.72f) + (fine * 0.42f);
        density = WFbm((q * 1.9f) + new Vector2(billow * 2.2f, -billow * 2.2f));
        float threshold = 1.02f - (CloudCoverage * 0.62f);
        float alpha = Smoothstep(threshold, threshold + 0.34f, density + (billow * 0.18f));
        density = Math.Clamp(density, 0f, 1f);
        return Math.Clamp(alpha, 0f, 1f) * Smoothstep(-0.02f, 0.06f, direction.Y);
    }

    // Lootopia's wHash/wNoise/wFbm (surface/materials.ts GLSL_NOISE), reproduced in float so the CPU
    // capture and the GPU branch sculpt the same deck.
    internal static float WHash(Vector2 p)
    {
        Vector3 p3 = new(p.X * 0.1031f, p.Y * 0.1031f, p.X * 0.1031f);
        p3 = new Vector3(p3.X - MathF.Floor(p3.X), p3.Y - MathF.Floor(p3.Y), p3.Z - MathF.Floor(p3.Z));
        float dot = (p3.X * (p3.Y + 33.33f)) + (p3.Y * (p3.Z + 33.33f)) + (p3.Z * (p3.X + 33.33f));
        p3 += new Vector3(dot, dot, dot);
        float v = (p3.X + p3.Y) * p3.Z;
        return v - MathF.Floor(v);
    }

    internal static float WNoise(Vector2 p)
    {
        Vector2 i = new(MathF.Floor(p.X), MathF.Floor(p.Y));
        Vector2 f = p - i;
        f = f * f * (new Vector2(3f, 3f) - (2f * f));
        float a = WHash(i);
        float b = WHash(i + new Vector2(1f, 0f));
        float c = WHash(i + new Vector2(0f, 1f));
        float d = WHash(i + new Vector2(1f, 1f));
        return a + ((b - a) * f.X) + ((c - a) * f.Y) + ((a - b - c + d) * f.X * f.Y);
    }

    internal static float WFbm(Vector2 p) =>
        (WNoise(p) * 0.55f) + (WNoise((p * 2.13f) + new Vector2(17.1f, 17.1f)) * 0.29f)
        + (WNoise((p * 4.31f) - new Vector2(9.7f, 9.7f)) * 0.16f);

    private static float Smoothstep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static Vector3 FaceDirection(int face, float s, float t) => Vector3.Normalize(face switch
    {
        0 => new Vector3(1, -t, -s),
        1 => new Vector3(-1, -t, s),
        2 => new Vector3(s, 1, t),
        3 => new Vector3(s, -1, -t),
        4 => new Vector3(s, -t, 1),
        _ => new Vector3(-s, -t, -1),
    });

    private static Vector3 Srgb(int r, int g, int b) => new(ToLinear(r), ToLinear(g), ToLinear(b));

    private static float ToLinear(int value)
    {
        float c = value / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private static byte ToSrgbByte(float linear)
    {
        float c = Math.Clamp(linear, 0f, 1f);
        float encoded = c <= 0.0031308f ? c * 12.92f : (1.055f * MathF.Pow(c, 1f / 2.4f)) - 0.055f;
        return (byte)Math.Round(encoded * 255f);
    }
}
