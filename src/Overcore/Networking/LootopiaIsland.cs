using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// Lootopia's island height field, ported from the browser build's
/// <c>terrainHeight.ts</c>: POI-flat pads, graded trails, the smoothed scenic-road bed,
/// rolling meadow inside, foothills/shore/scenery outside. One analytic surface
/// (<see cref="TerrainProfileAt"/>) is sampled into a 2 m lattice shared by the terrain
/// mesh, placement and the road ribbon — the same sharing the browser build does at 1 m —
/// so everything sits on exactly the surface that renders.
/// </summary>
/// <remarks>
/// The playable bound (<c>LootopiaMovement.IslandBound</c>, 78 m) stays on dry land:
/// <see cref="HeightAt"/> is 0 or above everywhere inside it (the outer shore blend only
/// reaches in by a fraction of a percent at the rim), which the headless movement fallback
/// at y=0 relies on. The height lattice spans <see cref="WorldSize"/> metres; the analytic
/// profile is defined for any XZ and POI/road detail lives inside the central 240 m the
/// terrain splat's control map covers.
/// </remarks>
public static class LootopiaIsland
{
    /// <summary>Edge of the height lattice in metres (the terrain's world size).</summary>
    public const float WorldSize = 512f;

    /// <summary>Samples along one lattice edge: 257 over <see cref="WorldSize"/> is a 2 m lattice.</summary>
    public const int Samples = 257;

    /// <summary>Vertical offset of the lattice: analytic heights run −7.4..≈62, centred in the terrain's range.</summary>
    public const float HeightOffset = -10f;

    /// <summary>Vertical extent the normalized samples span (terrain WorldSize.Y).</summary>
    public const float HeightRange = 80f;

    /// <summary>Mean sea level; the island inside the first storm eye always sits above it.</summary>
    public const float SeaLevel = -2.4f;

    /// <summary>The scenic road's width in metres.</summary>
    public const float RoadWidth = 5.4f;

    /// <summary>Trees and crags are solid out to here in the browser build; dressing spreads a little past the playable bound.</summary>
    public const float SolidRadius = 190f;

    /// <summary>Village centres, in island XZ: (−31,−19), (31,20), (4,−39) Pinewatch, (−34,34), snowy (36,−32).</summary>
    public static readonly Vector2[] PoiCenters =
    [
        new(-31f, -19f), new(31f, 20f), new(4f, -39f), new(-34f, 34f), new(36f, -32f),
    ];

    /// <summary>The snowy Frosty Peaks centre.</summary>
    public static readonly Vector2 SnowCenter = new(36f, -32f);

    /// <summary>Trodden path from the pond shore to the Frosty Peaks cabin.</summary>
    public static readonly Vector2[] SnowPath =
    [
        new(22.6f, -18.2f), new(27.4f, -21.5f), new(32.4f, -25.2f),
        new(35.2f, -28.2f), new(37.4f, -30.6f), new(39.6f, -33.2f),
    ];

    /// <summary>Control points of the closed scenic road loop.</summary>
    private static readonly Vector2[] RoadControlPoints =
    [
        new(0f, -17f), new(16f, -21f), new(21f, -8f), new(14f, 10f), new(14f, 24f),
        new(4f, 34f), new(-15f, 29f), new(-16f, 12f), new(-16f, -6f), new(-12f, -21f),
    ];

    private static readonly float[] TrailBend = [1.5f, -1.7f, 0.7f, 1.9f, 1.6f];

    private static Vector2[]? _roadSamples;
    private static float[]? _roadProfile;
    private static Vector2[][]? _trails;
    private static float[]? _grid;

    /// <summary>The 200-sample closed road centreline.</summary>
    public static Vector2[] RoadSamples => _roadSamples ??= SampleClosedSpline(RoadControlPoints, 200);

    /// <summary>The road centreline at the given sample count (the ribbon samples finer).</summary>
    public static Vector2[] RoadSamplesAt(int segments) =>
        segments == 200 ? RoadSamples : SampleClosedSpline(RoadControlPoints, segments);

    /// <summary>Distance from (x, z) to the road centreline.</summary>
    public static float RoadDistance(float x, float z) => PolylineDistance(x, z, RoadSamples, closed: true);

    /// <summary>Meandering footpaths from the spawn meadow to each POI.</summary>
    public static Vector2[][] TrailPaths => _trails ??= BuildTrails();

    /// <summary>Distance from (x, z) to the nearest POI trail.</summary>
    public static float TrailDistance(float x, float z)
    {
        float best = float.PositiveInfinity;
        foreach (Vector2[] trail in TrailPaths)
        {
            best = Math.Min(best, PolylineDistance(x, z, trail, closed: false));
        }

        return best;
    }

    /// <summary>Trodden courtyard mask (0..1) with an irregular edge around each village (Frosty Peaks excluded).</summary>
    public static float PoiYardFactor(float x, float z)
    {
        float yard = 0f;
        for (int i = 0; i < PoiCenters.Length; i++)
        {
            Vector2 center = PoiCenters[i];
            if (center == SnowCenter)
            {
                continue;
            }

            float d = MathF.Sqrt((x - center.X) * (x - center.X) + (z - center.Y) * (z - center.Y));
            if (d > 17f)
            {
                continue;
            }

            float ragged = (Fbm2D(x * 0.21f + i * 9.1f, z * 0.21f - i * 4.3f, 3) - 0.5f) * 7f;
            yard = Math.Max(yard, 1f - SmoothStep(6.5f, 11.5f, d + ragged));
        }

        return yard;
    }

    /// <summary>Snow biome mask: 1 inside Frosty Peaks, fading to 0 around radius 19.</summary>
    public static float SnowFactor(float x, float z)
    {
        float d = MathF.Sqrt((x - SnowCenter.X) * (x - SnowCenter.X) + (z - SnowCenter.Y) * (z - SnowCenter.Y));
        return 1f - SmoothStep(13f, 21.5f, d);
    }

    /// <summary>Woodland density (0..1): organic groves with open glades, Pinewatch always wooded, spawn kept open.</summary>
    public static float WoodlandFactor(float x, float z)
    {
        float r = MathF.Sqrt(x * x + z * z);
        float grove = SmoothStep(0.47f, 0.64f, Fbm2D(x * 0.031f + 21.4f, z * 0.031f - 8.6f, 3));
        Vector2 pinewatch = PoiCenters[2];
        float d = MathF.Sqrt((x - pinewatch.X) * (x - pinewatch.X) + (z - pinewatch.Y) * (z - pinewatch.Y));
        grove = Math.Max(grove, 1f - SmoothStep(15f, 27f, d));
        grove *= SmoothStep(13f, 24f, r);
        if (r > 84f)
        {
            grove *= SmoothStep(6f, -8f, SeaDistance(x, z));
        }

        return grove;
    }

    /// <summary>
    /// Returns 0 inside cleared POI pads / snow / road core, and 1 in lush open meadow — where grass grows.
    /// </summary>
    public static float MeadowGrassFactor(float x, float z) =>
        MeadowGrassFactorFrom(x, z, RoadDistance(x, z), TrailDistance(x, z));

    /// <summary>Same mask for callers that already know the road/trail distances.</summary>
    public static float MeadowGrassFactorFrom(float x, float z, float road, float trail)
    {
        float factor = 1f - SnowFactor(x, z);
        factor *= SmoothStep(RoadWidth * 0.55f, RoadWidth * 0.86f, road);
        factor *= SmoothStep(0.75f, 2.1f, trail);
        factor *= 1f - PoiYardFactor(x, z);
        return factor;
    }

    /// <summary>Tall-grass drifts and seeding stalks along glade edges (0..1).</summary>
    public static float TallGrassFactor(float x, float z) => TallGrassFactor(x, z, MeadowGrassFactor(x, z));

    /// <summary>Same drift for callers that already know the meadow factor.</summary>
    public static float TallGrassFactor(float x, float z, float meadowFactor)
    {
        float n = Fbm2D(x * 0.062f - 3.3f, z * 0.062f + 27.1f, 3);
        return SmoothStep(0.5f, 0.7f, n) * meadowFactor;
    }

    /// <summary>Fraction of conifers in a grove: they take over the cooler north-east and high ground.</summary>
    public static float ConiferFactor(float x, float z)
    {
        float n = Fbm2D(x * 0.018f - 14.2f, z * 0.018f + 6.9f, 2);
        float cold = SmoothStep(-10f, -46f, z) * 0.55f + SmoothStep(30f, 70f, x) * 0.25f;
        return Math.Clamp(SmoothStep(0.42f, 0.62f, n) * 0.8f + cold, 0f, 1f);
    }

    // --- height field -----------------------------------------------------------

    /// <summary>Signed distance out to sea (negative inland); the sea lies to the south-west.</summary>
    public static float SeaDistance(float x, float z)
    {
        const float seaDirX = -0.52f;
        const float seaDirZ = -0.854f;
        float along = x * seaDirZ - z * seaDirX;
        float shore = 93f + (Fbm2D(along * 0.017f + 3.7f, 1.3f, 3) - 0.5f) * 34f + along * along * 0.0009f;
        return x * seaDirX + z * seaDirZ - shore;
    }

    /// <summary>Country around the central meadows: shore, foothills and far ridgelines.</summary>
    private static float SceneryHeightAt(float x, float z)
    {
        float r = MathF.Sqrt(x * x + z * z);
        float broad = Fbm2D(x * 0.0072f + 13.1f, z * 0.0072f - 5.7f, 4);
        float detail = Fbm2D(x * 0.031f - 2.2f, z * 0.031f + 8.4f, 4);
        float lift = SmoothStep(84f, 290f, r);
        float amp = 6f + 88f * lift * (0.45f + 0.55f * SmoothStep(0.3f, 0.7f, broad));
        float h = 0.8f + amp * MathF.Pow(Math.Max(0f, broad * 0.78f + detail * 0.22f - 0.16f), 1.55f) * 1.7f;

        float crag = SmoothStep(0.6f, 0.76f, Fbm2D(x * 0.045f + 31.7f, z * 0.045f + 2.9f, 3));
        h += crag * (1.5f + 5f * detail) * SmoothStep(84f, 100f, r) * (1f - 0.4f * lift);

        float range = SmoothStep(240f, 640f, r);
        if (range > 0f)
        {
            float n = Fbm2D(x * 0.0031f + 41.2f, z * 0.0031f - 17.6f, 3) * 2f - 1f;
            float crest = 1f - MathF.Sqrt(n * n + 0.012f);
            h += range * (6f + 74f * crest * (0.35f + 0.95f * broad));
        }

        float sea = SeaDistance(x, z);
        float cliff = SmoothStep(0.45f, 0.62f, Fbm2D(x * 0.024f - 8.1f, z * 0.024f + 4.4f, 2));
        float shoreT = SmoothStep(-20f + cliff * 14f, 14f - cliff * 6f, sea);
        h = h * (1f - shoreT) + (SeaLevel - 5f) * shoreT;

        float across = SmoothStep(175f, 300f, sea);
        h += across * (6f + 78f * MathF.Pow(broad, 1.4f));
        return h;
    }

    /// <summary>Natural ground before the road bed is graded into it.</summary>
    private static float NaturalHeightAt(float x, float z)
    {
        float r = MathF.Sqrt(x * x + z * z);
        float poiFlat = 1f;
        float poiNear = float.PositiveInfinity;
        foreach (Vector2 center in PoiCenters)
        {
            float d = MathF.Sqrt((x - center.X) * (x - center.X) + (z - center.Y) * (z - center.Y));
            poiNear = Math.Min(poiNear, d);
            poiFlat = Math.Min(poiFlat, SmoothStep(13f, 25f, d));
        }

        float trail = r < 110f ? TrailDistance(x, z) : 99f;
        float flatness = Math.Min(poiFlat, SmoothStep(1.5f, 5.5f, trail));
        float rolling = 0.9f * (1f - MathF.Cos(x * 0.04f) * MathF.Cos(z * 0.04f))
            + 0.25f * (1f - MathF.Cos((x - z) * 0.09f))
            + 0.12f * (1f - MathF.Cos((x + z) * 0.13f));
        float open = SmoothStep(16f, 32f, poiNear) * SmoothStep(4f, 15f, trail) * SmoothStep(10f, 26f, r);
        float knoll = SmoothStep(0.4f, 0.78f, Fbm2D(x * 0.036f + 5.3f, z * 0.036f + 19.4f, 3));
        float lumps = (Fbm2D(x * 0.17f - 4.1f, z * 0.17f + 7.7f, 3) - 0.35f) * 0.5f;
        float inner = Math.Max(0f, rolling * flatness + open * (knoll * 3.1f + lumps));

        float outer = SmoothStep(77f, 97f, r);
        return outer <= 0f ? inner : inner * (1f - outer) + SceneryHeightAt(x, z) * outer;
    }

    /// <summary>Smoothed elevation of the road centreline, so the carriageway never undulates with the turf.</summary>
    private static float[] RoadProfile => _roadProfile ??= BuildRoadProfile();

    private static float[] BuildRoadProfile()
    {
        Vector2[] samples = RoadSamples;
        float[] heights = new float[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            heights[i] = NaturalHeightAt(samples[i].X, samples[i].Y);
        }

        for (int pass = 0; pass < 14; pass++)
        {
            float[] next = new float[heights.Length];
            for (int i = 0; i < heights.length; i++)
            {
                float left = heights[(i - 1 + heights.Length) % heights.Length];
                float right = heights[(i + 1) % heights.Length];
                next[i] = heights[i] * 0.4f + (left + right) * 0.3f;
            }

            heights = next;
        }

        for (int i = 0; i < samples.Length; i++)
        {
            Vector2 point = samples[i];
            float level = SmoothStep(2.5f, 10f, TrailDistance(point.X, point.Y));
            foreach (Vector2 center in PoiCenters)
            {
                float d = MathF.Sqrt((point.X - center.X) * (point.X - center.X)
                    + (point.Y - center.Y) * (point.Y - center.Y));
                level = Math.Min(level, SmoothStep(13f, 24f, d));
            }

            heights[i] *= level;
        }

        return heights;
    }

    /// <summary>
    /// The analytic surface: the natural ground with the road bed graded into it near the
    /// road's bounding box. <see cref="HeightAt"/> is this surface sampled into the lattice
    /// the mesh is built from; placement uses the lattice so it sits on the rendered mesh.
    /// </summary>
    public static float TerrainProfileAt(float x, float z)
    {
        float natural = NaturalHeightAt(x, z);
        if (Math.Abs(x) > 40f || Math.Abs(z) > 48f)
        {
            return natural;
        }

        Vector2[] samples = RoadSamples;
        float[] heights = RoadProfile;
        float best = float.PositiveInfinity;
        float bed = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            int j = (i + 1) % samples.Length;
            Vector2 a = samples[i];
            float dx = samples[j].X - a.X;
            float dz = samples[j].Y - a.Y;
            float lengthSq = dx * dx + dz * dz;
            float t = lengthSq > 0f
                ? Math.Clamp(((x - a.X) * dx + (z - a.Y) * dz) / lengthSq, 0f, 1f)
                : 0f;
            float d = MathF.Sqrt((x - a.X - dx * t) * (x - a.X - dx * t)
                + (z - a.Y - dz * t) * (z - a.Y - dz * t));
            if (d < best)
            {
                best = d;
                bed = heights[i] * (1f - t) + heights[j] * t;
            }
        }

        float grade = SmoothStep(2.9f, 6.2f, best);
        return bed * (1f - grade) + natural * grade;
    }

    /// <summary>The height lattice, row-major (z × <see cref="Samples"/> + x), built once from the analytic profile.</summary>
    public static float[] HeightGrid => _grid ??= BuildGrid();

    private static float[] BuildGrid()
    {
        float[] grid = new float[Samples * Samples];
        float step = WorldSize / (Samples - 1);
        for (int iz = 0; iz < Samples; iz++)
        {
            float z = -WorldSize * 0.5f + iz * step;
            for (int ix = 0; ix < Samples; ix++)
            {
                float x = -WorldSize * 0.5f + ix * step;
                grid[(iz * Samples) + ix] = TerrainProfileAt(x, z);
            }
        }

        return grid;
    }

    /// <summary>
    /// Exact triangle-linear height of the rendered surface at (x, z), matching the chunk
    /// triangulation (the diagonal runs from (x, z+1) back to (x+1, z)). Outside the lattice
    /// it clamps to the edge, as the mesh does.
    /// </summary>
    public static float HeightAt(float x, float z)
    {
        float[] grid = HeightGrid;
        float step = WorldSize / (Samples - 1);
        float gx = Math.Clamp((x + WorldSize * 0.5f) / step, 0f, Samples - 1.001f);
        float gz = Math.Clamp((z + WorldSize * 0.5f) / step, 0f, Samples - 1.001f);
        int ix = Math.Min((int)MathF.Floor(gx), Samples - 2);
        int iz = Math.Min((int)MathF.Floor(gz), Samples - 2);
        float fx = gx - ix;
        float fz = gz - iz;
        int row = (iz * Samples) + ix;
        float b = grid[row + 1];
        float c = grid[row + Samples];
        return fx + fz <= 1f
            ? (grid[row] * (1f - fx - fz)) + (b * fx) + (c * fz)
            : (b * (1f - fz)) + (c * (1f - fx)) + (grid[row + Samples + 1] * (fx + fz - 1f));
    }

    /// <summary>Unit surface normal at (x, z) by central differences on the lattice surface.</summary>
    public static Vector3 NormalAt(float x, float z)
    {
        const float eps = 0.6f;
        float hl = HeightAt(x - eps, z);
        float hr = HeightAt(x + eps, z);
        float hd = HeightAt(x, z - eps);
        float hu = HeightAt(x, z + eps);
        return Vector3.Normalize(new Vector3(hl - hr, 2f * eps, hd - hu));
    }

    // --- fields the height profile is built from --------------------------------

    private static Vector2[][] BuildTrails()
    {
        Vector2[][] trails = new Vector2[PoiCenters.Length][];
        for (int t = 0; t < PoiCenters.Length; t++)
        {
            Vector2 center = PoiCenters[t];
            float len = MathF.Sqrt((center.X * center.X) + (center.Y * center.Y));
            float nx = -center.Y / len;
            float nz = center.X / len;
            Vector2[] points = new Vector2[15];
            for (int i = 0; i <= 14; i++)
            {
                float u = i / 14f;
                float taper = SmoothStep(0f, 0.25f, u) * (1f - SmoothStep(0.72f, 1f, u));
                float off = MathF.Sin(u * MathF.PI * 2.2f + (t * 0.7f)) * TrailBend[t] * taper;
                points[i] = new Vector2((center.X * u) + (nx * off), (center.Y * u) + (nz * off));
            }

            trails[t] = points;
        }

        return trails;
    }

    // --- math primitives (the browser build's engine/core/math.ts) ---------------

    public static float SmoothStep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary>The browser build's sin-hash value noise seed: <c>frac(sin(x·127.1 + z·311.7)·43758.5453123)</c>.</summary>
    public static float Hash2D(float x, float z)
    {
        double h = Math.Sin((x * 127.1) + (z * 311.7)) * 43758.5453123;
        return (float)(h - Math.Floor(h));
    }

    public static float ValueNoise2D(float x, float z)
    {
        float ix = MathF.Floor(x);
        float iz = MathF.Floor(z);
        float fx = x - ix;
        float fz = z - iz;
        float ux = fx * fx * (3f - (2f * fx));
        float uz = fz * fz * (3f - (2f * fz));
        float a = Hash2D(ix, iz);
        float b = Hash2D(ix + 1f, iz);
        float c = Hash2D(ix, iz + 1f);
        float d = Hash2D(ix + 1f, iz + 1f);
        return a + ((b - a) * ux) + ((c - a) * uz) + ((a - b - c + d) * ux * uz);
    }

    public static float Fbm2D(float x, float z, int octaves = 3)
    {
        float sum = 0f;
        float amp = 0.5f;
        float freq = 1f;
        float norm = 0f;
        for (int i = 0; i < octaves; i++)
        {
            sum += amp * ValueNoise2D(x * freq, z * freq);
            norm += amp;
            amp *= 0.5f;
            freq *= 2.03f;
        }

        return sum / norm;
    }

    private static float SegmentDistance2D(float x, float z, Vector2 a, Vector2 b)
    {
        float dx = b.X - a.X;
        float dz = b.Y - a.Y;
        float lengthSq = (dx * dx) + (dz * dz);
        float t = lengthSq > 0f ? Math.Clamp((((x - a.X) * dx) + ((z - a.Y) * dz)) / lengthSq, 0f, 1f) : 0f;
        float px = x - a.X - (dx * t);
        float pz = z - a.Y - (dz * t);
        return MathF.Sqrt((px * px) + (pz * pz));
    }

    private static float PolylineDistance(float x, float z, Vector2[] points, bool closed)
    {
        float best = float.PositiveInfinity;
        int segments = closed ? points.Length : points.Length - 1;
        for (int i = 0; i < segments; i++)
        {
            Vector2 a = points[i];
            Vector2 b = points[(i + 1) % points.Length];
            best = Math.Min(best, SegmentDistance2D(x, z, a, b));
        }

        return best;
    }

    private static float CatmullRom(float p0, float p1, float p2, float p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * ((2f * p1) + ((-p0 + p2) * t) + (((2f * p0) - (5f * p1) + (4f * p2) - p3) * t2)
            + ((-p0 + (3f * p1) - (3f * p2) + p3) * t3));
    }

    /// <summary>Closed uniform Catmull-Rom loop through <paramref name="points"/>, sampled into <paramref name="segments"/> points.</summary>
    public static Vector2[] SampleClosedSpline(Vector2[] points, int segments)
    {
        int n = points.Length;
        Vector2[] result = new Vector2[segments];
        for (int i = 0; i < segments; i++)
        {
            float u = (i / (float)segments) * n;
            int seg = ((int)MathF.Floor(u)) % n;
            float t = u - MathF.Floor(u);
            Vector2 p0 = points[(seg - 1 + n) % n];
            Vector2 p1 = points[seg];
            Vector2 p2 = points[(seg + 1) % n];
            Vector2 p3 = points[(seg + 2) % n];
            result[i] = new Vector2(
                CatmullRom(p0.X, p1.X, p2.X, p3.X, t),
                CatmullRom(p0.Y, p1.Y, p2.Y, p3.Y, t));
        }

        return result;
    }
}
