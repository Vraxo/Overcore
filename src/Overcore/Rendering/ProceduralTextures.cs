using Overcore.Core;
using System.IO.Compression;
using System.Numerics;

namespace Overcore.Rendering;

/// <summary>
/// The parameters a procedurally generated surface is built from: two colours, a noise frequency, a roughness range
/// and the metallic value. Enough to describe grass, rock, wood, sand or snow without a texture file.
/// </summary>
/// <param name="BaseColor">The shadowed colour, linear (the space <see cref="Material.BaseColorFactor"/> is in).</param>
/// <param name="AccentColor">The lit colour the noise mixes towards, linear.</param>
/// <param name="Cells">
/// The lattice frequency of the first octave: how many noise cells cross the tile. It must be a power of two, and
/// <c>Cells * 2^(Octaves-1)</c> must divide the tile size, or the lattice wrap stops lining up and the tile shows a
/// seam.
/// </param>
/// <param name="Octaves">How many doublings of frequency are summed. Each is half the amplitude of the last.</param>
/// <param name="RoughnessMin">The roughness at the low end of the height field.</param>
/// <param name="RoughnessMax">The roughness at the high end.</param>
/// <param name="Metallic">The metallic value written to the whole tile.</param>
/// <param name="NormalStrength">How much relief the derived normal map shows. 1 is a median surface.</param>
/// <param name="Speckle">How much fine grain modulates the albedo. 0 is smooth.</param>
public readonly record struct SurfaceRecipe(
    Vector3 BaseColor,
    Vector3 AccentColor,
    int Cells,
    int Octaves,
    float RoughnessMin,
    float RoughnessMax,
    float Metallic,
    float NormalStrength,
    float Speckle)
{
    /// <summary>Mown meadow: two greens with a dry speckle, smooth, and rough the way grass is.</summary>
    public static SurfaceRecipe Grass { get; } = new(
        new Vector3(0.09f, 0.20f, 0.06f), new Vector3(0.24f, 0.42f, 0.14f),
        Cells: 8, Octaves: 5, RoughnessMin: 0.72f, RoughnessMax: 0.96f,
        Metallic: 0f, NormalStrength: 2.2f, Speckle: 0.45f);

    /// <summary>Broken stone: grey with a warm cast, high relief, and the least roughness variation of the set.</summary>
    public static SurfaceRecipe Rock { get; } = new(
        new Vector3(0.20f, 0.19f, 0.17f), new Vector3(0.46f, 0.44f, 0.40f),
        Cells: 4, Octaves: 6, RoughnessMin: 0.62f, RoughnessMax: 0.88f,
        Metallic: 0f, NormalStrength: 3.4f, Speckle: 0.25f);

    /// <summary>Bark and planks: a stretched grain, warm, matte.</summary>
    public static SurfaceRecipe Wood { get; } = new(
        new Vector3(0.16f, 0.09f, 0.04f), new Vector3(0.38f, 0.24f, 0.12f),
        Cells: 4, Octaves: 5, RoughnessMin: 0.70f, RoughnessMax: 0.90f,
        Metallic: 0f, NormalStrength: 1.8f, Speckle: 0.20f);

    /// <summary>Foliage: dark, dense, and rough enough that it reads as a mass rather than a surface.</summary>
    public static SurfaceRecipe Foliage { get; } = new(
        new Vector3(0.05f, 0.16f, 0.05f), new Vector3(0.16f, 0.34f, 0.10f),
        Cells: 8, Octaves: 4, RoughnessMin: 0.78f, RoughnessMax: 0.98f,
        Metallic: 0f, NormalStrength: 3.0f, Speckle: 0.60f);

    /// <summary>Snow: near-white, smooth, with a blue shadow tint.</summary>
    public static SurfaceRecipe Snow { get; } = new(
        new Vector3(0.68f, 0.74f, 0.84f), new Vector3(0.94f, 0.96f, 0.99f),
        Cells: 4, Octaves: 4, RoughnessMin: 0.35f, RoughnessMax: 0.70f,
        Metallic: 0f, NormalStrength: 1.0f, Speckle: 0.10f);
}

/// <summary>
/// One generated surface: an sRGB albedo, a tangent-space normal and a packed ORM map (occlusion in R, roughness in
/// G, metallic in B — the glTF packing, which is what the built-in stages read), each already PNG-encoded.
/// </summary>
/// <remarks>
/// The three PNGs exist as bytes rather than as pixels because that is the form a <see cref="Material"/> takes them
/// in: <see cref="Material.TextureData"/> is decoded once, on the frame the material is first drawn, by the same
/// loader that reads a file from disk. A generated texture therefore costs nothing to ship and nothing when unused.
/// </remarks>
public sealed class SurfaceTextureSet
{
    internal SurfaceTextureSet(int size, byte[] albedo, byte[] normal, byte[] orm)
    {
        Size = size;
        Albedo = albedo;
        Normal = normal;
        Orm = orm;
    }

    /// <summary>The tile's edge in pixels.</summary>
    public int Size { get; }

    /// <summary>The albedo PNG, sRGB-encoded.</summary>
    public byte[] Albedo { get; }

    /// <summary>The tangent-space normal PNG, linear data.</summary>
    public byte[] Normal { get; }

    /// <summary>The packed ORM PNG, linear data: occlusion in R, roughness in G, metallic in B.</summary>
    public byte[] Orm { get; }

    /// <summary>Every encoded byte this set holds, for a caller that wants to know what it cost.</summary>
    public int EncodedBytes => Albedo.Length + Normal.Length + Orm.Length;

    /// <summary>
    /// A material carrying this set at <paramref name="tiling"/>: the two maps that share the ORM packing are bound
    /// to the same bytes, and the scalar factors are set to 1 so the texture is what decides.
    /// </summary>
    public Material ToMaterial(Vector2 tiling, float normalScale = 1f) => new(null, string.Empty)
    {
        TextureData = Albedo,
        TextureTiling = tiling,
        NormalTextureData = Normal,
        NormalTextureTiling = tiling,
        NormalScale = normalScale,
        OcclusionTextureData = Orm,
        OcclusionTextureTiling = tiling,
        OcclusionStrength = 1f,
        MetallicRoughnessTextureData = Orm,
        MetallicRoughnessTextureTiling = tiling,
        MetallicFactor = 1f,
        RoughnessFactor = 1f,
    };
}

/// <summary>
/// Generates a tileable PBR surface from parameters: value noise on a wrapping lattice, summed over octaves, into an
/// albedo, a normal derived from the same height field, and a packed ORM map.
/// </summary>
/// <remarks>
/// <para>
/// Deterministic and tileable are the two properties that matter. Deterministic because a template builds its world
/// at start and two runs must look the same — there is no seed read from the clock anywhere here. Tileable because a
/// 256-pixel tile is stretched over a hundred metres: every octave's lattice wraps at its own frequency, so the
/// left edge continues into the right and the seam is not there to find.
/// </para>
/// <para>
/// The normal is derived rather than authored: central differences of the height field with wrapped neighbours, at a
/// step of one texel. That is why <see cref="SurfaceRecipe.NormalStrength"/> is a taste constant and not a physical
/// one — the height is unitless, so the slope scale is too.
/// </para>
/// <para>
/// Generation costs a few milliseconds per tile at 256², which is why the template generates its set once at start
/// rather than shipping files; see <c>docs/procedural-textures.md</c>.
/// </para>
/// </remarks>
public static class ProceduralTextures
{
    /// <summary>The tile size a template should start with: 256² is four pixels per centimetre over a 4 m stretch.</summary>
    public const int DefaultSize = 256;

    /// <summary>
    /// Builds a surface from <paramref name="recipe"/>.
    /// </summary>
    /// <param name="recipe">The colours and noise parameters.</param>
    /// <param name="size">The tile edge in pixels. Must be positive and a multiple of <c>Cells * 2^(Octaves-1)</c>.</param>
    /// <param name="seed">The noise seed. The same seed and recipe always produce the same bytes.</param>
    /// <param name="compression">The deflate effort per map; Fastest by default, because this is decoded once.</param>
    /// <exception cref="ArgumentOutOfRangeException">The size cannot hold the recipe's frequencies.</exception>
    public static SurfaceTextureSet Build(
        SurfaceRecipe recipe,
        int size = DefaultSize,
        int seed = 1,
        CompressionLevel compression = CompressionLevel.Fastest)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(recipe.Cells);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(recipe.Octaves);

        // The highest octave has to fit the tile on an integer lattice or the wrap stops lining up.
        int highest = recipe.Cells << (recipe.Octaves - 1);
        if (size % highest != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size,
                $"A {size}-pixel tile cannot hold {recipe.Octaves} octaves from {recipe.Cells} cells: the highest " +
                $"frequency is {highest} and must divide the tile.");
        }

        float[] height = new float[size * size];
        FillFbm(height, size, recipe, seed);

        // Summed octaves of value noise do not reach 0 or 1 — the average of eight lattice corners is never that
        // extreme — so the field is stretched to the full range before it is read. Without this a recipe's
        // roughness limits and colour pair would both be sampled from the middle third of their span.
        Stretch(height);
        float[] grain = new float[size * size];
        FillFbm(grain, size, recipe with { Cells = highest, Octaves = 1, NormalStrength = 0f }, seed + 7919);

        byte[] albedo = BuildAlbedo(size, recipe, height, grain);
        byte[] normal = BuildNormal(size, recipe, height);
        byte[] orm = BuildOrm(size, recipe, height);

        return new SurfaceTextureSet(
            size,
            PngWriter.EncodeRgba8(albedo, size, size, compression: compression),
            PngWriter.EncodeRgba8(normal, size, size, compression: compression),
            PngWriter.EncodeRgba8(orm, size, size, compression: compression));
    }

    /// <summary>
    /// Sums <see cref="SurfaceRecipe.Octaves"/> doublings of tileable value noise into <paramref name="field"/>,
    /// normalised to <c>[0, 1]</c>.
    /// </summary>
    private static void FillFbm(float[] field, int size, SurfaceRecipe recipe, int seed)
    {
        Array.Clear(field);
        float amplitude = 1f;
        float total = 0f;
        int cells = recipe.Cells;

        for (int octave = 0; octave < recipe.Octaves; octave++)
        {
            AddOctave(field, size, cells, seed + (octave * 101), amplitude);
            total += amplitude;
            amplitude *= 0.5f;
            cells *= 2;
        }

        for (int i = 0; i < field.Length; i++)
        {
            field[i] /= total;
        }
    }

    /// <summary>Rescales a field to span exactly <c>[0, 1]</c>, leaving a constant field at zero.</summary>
    private static void Stretch(float[] field)
    {
        float min = float.MaxValue;
        float max = float.MinValue;
        foreach (float value in field)
        {
            min = MathF.Min(min, value);
            max = MathF.Max(max, value);
        }

        float span = max - min;
        if (span <= 1e-6f)
        {
            Array.Clear(field);
            return;
        }

        float inverse = 1f / span;
        for (int i = 0; i < field.Length; i++)
        {
            field[i] = (field[i] - min) * inverse;
        }
    }

    /// <summary>Adds one octave of bilinearly interpolated, wrapping lattice noise.</summary>
    private static void AddOctave(float[] field, int size, int cells, int seed, float amplitude)
    {
        float scale = cells / (float)size;
        for (int y = 0; y < size; y++)
        {
            float fy = y * scale;
            int y0 = (int)fy;
            float ty = Smooth(fy - y0);
            int y1 = (y0 + 1) % cells;

            for (int x = 0; x < size; x++)
            {
                float fx = x * scale;
                int x0 = (int)fx;
                float tx = Smooth(fx - x0);
                int x1 = (x0 + 1) % cells;

                float top = Lerp(Hash(x0, y0, seed), Hash(x1, y0, seed), tx);
                float bottom = Lerp(Hash(x0, y1, seed), Hash(x1, y1, seed), tx);
                field[(y * size) + x] += Lerp(top, bottom, ty) * amplitude;
            }
        }
    }

    private static byte[] BuildAlbedo(int size, SurfaceRecipe recipe, float[] height, float[] grain)
    {
        byte[] rgba = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            float mix = Smoothstep(0.30f, 0.75f, height[i]);
            Vector3 colour = Vector3.Lerp(recipe.BaseColor, recipe.AccentColor, mix);

            // Grain multiplies rather than tints, so a speckle reads as a lighter or darker patch of the same
            // material instead of a different one.
            float speckle = 1f + ((grain[i] - 0.5f) * 2f * recipe.Speckle);
            colour *= MathF.Max(speckle, 0f);

            rgba[i * 4] = ToSrgb(colour.X);
            rgba[(i * 4) + 1] = ToSrgb(colour.Y);
            rgba[(i * 4) + 2] = ToSrgb(colour.Z);
            rgba[(i * 4) + 3] = 255;
        }

        return rgba;
    }

    private static byte[] BuildNormal(int size, SurfaceRecipe recipe, float[] height)
    {
        byte[] rgba = new byte[size * size * 4];
        // The height field is unitless, so the slope needs a scale before it reads as relief; 32 is the factor that
        // makes a strength of 1 a median surface at the default size and frequency.
        float strength = recipe.NormalStrength * 32f;

        for (int y = 0; y < size; y++)
        {
            int up = ((y - 1 + size) % size) * size;
            int down = ((y + 1) % size) * size;
            for (int x = 0; x < size; x++)
            {
                int left = (x - 1 + size) % size;
                int right = (x + 1) % size;

                float dx = (height[(y * size) + right] - height[(y * size) + left]) * strength;
                float dy = (height[down + x] - height[up + x]) * strength;
                Vector3 normal = Vector3.Normalize(new Vector3(-dx, -dy, 1f));

                int offset = ((y * size) + x) * 4;
                rgba[offset] = ToByte((normal.X * 0.5f) + 0.5f);
                rgba[offset + 1] = ToByte((normal.Y * 0.5f) + 0.5f);
                rgba[offset + 2] = ToByte((normal.Z * 0.5f) + 0.5f);
                rgba[offset + 3] = 255;
            }
        }

        return rgba;
    }

    private static byte[] BuildOrm(int size, SurfaceRecipe recipe, float[] height)
    {
        byte[] rgba = new byte[size * size * 4];
        byte metallic = ToByte(recipe.Metallic);
        for (int i = 0; i < size * size; i++)
        {
            // Low ground is a crease and high ground is a crest, which is the whole of the occlusion a height field
            // can honestly claim: it is not a ray trace, and it is not pretending to be one.
            float occlusion = 0.55f + (0.45f * height[i]);
            float roughness = Lerp(recipe.RoughnessMin, recipe.RoughnessMax, height[i]);

            rgba[i * 4] = ToByte(occlusion);
            rgba[(i * 4) + 1] = ToByte(roughness);
            rgba[(i * 4) + 2] = metallic;
            rgba[(i * 4) + 3] = 255;
        }

        return rgba;
    }

    /// <summary>An integer hash to <c>[0, 1)</c>: the noise lattice, and the reason a seed is reproducible.</summary>
    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint hash = (uint)((x * 374761393) + (y * 668265263) + (seed * 2246822519));
            hash = (hash ^ (hash >> 13)) * 1274126177u;
            hash ^= hash >> 16;
            return (hash & 0xffffff) / 16777216f;
        }
    }

    private static float Smooth(float t) => t * t * (3f - (2f * t));

    private static float Smoothstep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);

    /// <summary>
    /// A linear colour channel as the sRGB byte an albedo map carries, because the engine binds base colour as
    /// <see cref="TextureColorSpace.Srgb"/> and the hardware decodes it back — so the round trip has to be the one
    /// the material factors are authored in.
    /// </summary>
    private static byte ToSrgb(float linear)
    {
        float clamped = Math.Clamp(linear, 0f, 1f);
        float encoded = clamped <= 0.0031308f
            ? clamped * 12.92f
            : (1.055f * MathF.Pow(clamped, 1f / 2.4f)) - 0.055f;
        return ToByte(encoded);
    }
}
