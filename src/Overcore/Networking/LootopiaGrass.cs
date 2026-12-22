using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using Veldrid;

namespace Overcore.Networking;

/// <summary>
/// The island's meadow, after Lootopia's grass: thousands of five-blade tufts, merged into one mesh per patch of
/// ground so each patch is culled and drawn on its own. An instanced renderer would pass each tuft's origin per
/// instance; here every vertex carries it in UV1, with its height up the blade, 0 to 1, in UV0.y and the tuft's colour
/// in the vertex colour. <c>Shaders/grass.glsl</c> in the Lootopia template does the rest.
/// </summary>
public static class LootopiaGrass
{
    private const float PatchSize = 22f;
    private const float Spacing = 1.08f;
    private const float Radius = 76f;
    private const int Blades = 5;

    /// <summary>
    /// One mesh per patch that has grass, in island coordinates with the ground at height zero. The same seed grows
    /// the same meadow. <paramref name="blocked"/> says where nothing grows.
    /// </summary>
    public static IReadOnlyList<Mesh> Build(int seed, Func<Vector3, bool> blocked)
    {
        ArgumentNullException.ThrowIfNull(blocked);
        Random random = new(seed);
        SortedDictionary<(int X, int Z), (List<Vertex> Vertices, List<uint> Indices)> patches = [];

        for (float gridX = -Radius; gridX <= Radius; gridX += Spacing)
        {
            for (float gridZ = -Radius; gridZ <= Radius; gridZ += Spacing)
            {
                Vector3 root = new(
                    gridX + (random.NextSingle() - 0.5f) * Spacing * 0.92f,
                    0f,
                    gridZ + (random.NextSingle() - 0.5f) * Spacing * 0.92f);
                float scale = 0.72f + random.NextSingle() * 0.72f;
                float turn = random.NextSingle() * MathF.Tau;
                if (root.Length() > Radius || blocked(root))
                {
                    continue;
                }

                (int, int) key = ((int)MathF.Floor(root.X / PatchSize), (int)MathF.Floor(root.Z / PatchSize));
                if (!patches.TryGetValue(key, out var patch))
                {
                    patches[key] = patch = (new List<Vertex>(), new List<uint>());
                }

                AddTuft(patch.Vertices, patch.Indices, root, scale, turn, ColorAt(root));
            }
        }

        return [.. patches.Values.Select(patch => new Mesh([.. patch.Vertices], [.. patch.Indices]))];
    }

    /// <summary>Tapered blades that lean outwards, each two segments high: five vertices and three triangles.</summary>
    private static void AddTuft(
        List<Vertex> vertices,
        List<uint> indices,
        Vector3 root,
        float scale,
        float turn,
        RgbaFloat color)
    {
        Vector2 origin = new(root.X, root.Z);
        for (int blade = 0; blade < Blades; blade++)
        {
            float angle = turn + blade / (float)Blades * MathF.Tau + (blade % 2) * 0.28f;
            Vector3 outward = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
            Vector3 across = new(-outward.Z, 0f, outward.X);
            Vector3 foot = root + outward * (blade == 0 ? 0f : 0.14f * scale);
            float width = (0.068f + (blade % 2) * 0.015f) * scale;
            float height = (0.42f + (blade % 3) * 0.11f) * scale;
            float droop = (0.16f + (blade % 2) * 0.09f) * scale;
            Vector3 normal = Vector3.Normalize(outward * 0.35f + Vector3.UnitY * 0.92f);
            uint first = (uint)vertices.Count;

            Vector3 middle = foot + outward * (droop * 0.25f) + Vector3.UnitY * (height * 0.54f);
            Vector3 tip = foot + outward * droop + Vector3.UnitY * (height * 0.9f);
            vertices.Add(Point(foot - across * width, 0f, 0f));
            vertices.Add(Point(foot + across * width, 1f, 0f));
            vertices.Add(Point(middle - across * (width * 0.6f), 0f, 0.5f));
            vertices.Add(Point(middle + across * (width * 0.6f), 1f, 0.5f));
            vertices.Add(Point(tip, 0.5f, 1f));

            indices.AddRange([first, first + 1, first + 2, first + 1, first + 3, first + 2, first + 2, first + 3, first + 4]);

            Vertex Point(Vector3 position, float u, float h) =>
                new(position, normal, color, new Vector2(u, h), origin, Vector4.Zero, Vector4.Zero);
        }
    }

    /// <summary>Broad drifts from deep through lush to sunlit green.</summary>
    private static RgbaFloat ColorAt(Vector3 root)
    {
        float tone = 0.5f + 0.25f * MathF.Sin(root.X * 0.11f + root.Z * 0.04f + 3.1f)
            + 0.25f * MathF.Sin(root.Z * 0.13f - root.X * 0.05f + 9.2f);
        Vector3 color = tone < 0.5f
            ? Vector3.Lerp(Linear(0x2D, 0x8A, 0x32), Linear(0x4C, 0xB0, 0x38), tone * 2f)
            : Vector3.Lerp(Linear(0x4C, 0xB0, 0x38), Linear(0x78, 0xC9, 0x3F), (tone - 0.5f) * 2f);
        return new RgbaFloat(color.X, color.Y, color.Z, 1f);
    }

    /// <summary>A vertex colour is linear, and these are written as screen (sRGB) colours.</summary>
    private static Vector3 Linear(int red, int green, int blue)
    {
        static float Channel(int value) => MathF.Pow(value / 255f, 2.2f);
        return new Vector3(Channel(red), Channel(green), Channel(blue));
    }
}
