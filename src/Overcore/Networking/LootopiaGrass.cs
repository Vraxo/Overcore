using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using Veldrid;

namespace Overcore.Networking;

/// <summary>
/// The island's meadow, after Lootopia's grass: thousands of five-blade tufts, drawn as instances of one
/// shared tuft mesh. Each placement is a scale-and-translate matrix — no turn, because a custom
/// <c>vertex()</c> bends in object space and the grass shader's wind and player-push must stay
/// world-aligned — and each tint is the tuft's drift colour, so the tuft itself carries white vertex
/// colours and its height up the blade in UV0.y. The grass shader reads each tuft's root from
/// <c>v.instanceOrigin</c>, the per-instance translation the instanced stage hands it: the packing the
/// merged-patch path used to do by hand in UV1, per vertex, per patch.
/// </summary>
public static class LootopiaGrass
{
    private const float Spacing = 1.08f;
    private const float Radius = 76f;
    private const int Blades = 5;

    /// <summary>
    /// The shared tuft mesh and one placement + tint per grown tuft, rooted on LootopiaIsland's
    /// height field. Density follows the meadow mask (off the road, trails, yards and snow,
    /// thinned under woodland), height swells in the tall-grass drifts, and tints deepen under
    /// the canopy. The same seed grows the same meadow. <paramref name="blocked"/> says where
    /// nothing grows on top of the island's own masks.
    /// </summary>
    public static (Mesh Tuft, Matrix4x4[] Placements, Vector4[] Tints) Build(int seed, Func<Vector3, bool> blocked)
    {
        ArgumentNullException.ThrowIfNull(blocked);
        Random random = new(seed);
        List<Matrix4x4> placements = [];
        List<Vector4> tints = [];

        for (float gridX = -Radius; gridX <= Radius; gridX += Spacing)
        {
            for (float gridZ = -Radius; gridZ <= Radius; gridZ += Spacing)
            {
                float x = gridX + (random.NextSingle() - 0.5f) * Spacing * 0.92f;
                float z = gridZ + (random.NextSingle() - 0.5f) * Spacing * 0.92f;
                if (MathF.Sqrt((x * x) + (z * z)) > Radius)
                {
                    continue;
                }

                float meadow = LootopiaIsland.MeadowGrassFactor(x, z);
                float woodland = LootopiaIsland.WoodlandFactor(x, z);
                float density = meadow * (1f - (woodland * 0.55f));
                if (density <= 0.01f || random.NextSingle() > density)
                {
                    continue;
                }

                Vector3 root = new(x, LootopiaIsland.HeightAt(x, z) - 0.03f, z);
                if (blocked(root))
                {
                    continue;
                }

                float tall = LootopiaIsland.TallGrassFactor(x, z, meadow);
                float scale = (0.72f + (random.NextSingle() * 0.72f)) * (1f + (tall * 0.55f));
                placements.Add(Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(root));
                Vector3 color = ColorAt(root) * (1f - (woodland * 0.3f));
                tints.Add(new Vector4(color, 1f));
            }
        }

        return (BuildTuft(), [.. placements], [.. tints]);
    }

    /// <summary>One tuft at the origin: tapered blades that lean outwards, each two segments high — five vertices, three triangles.</summary>
    private static Mesh BuildTuft()
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        RgbaFloat white = new(1f, 1f, 1f, 1f);

        for (int blade = 0; blade < Blades; blade++)
        {
            float angle = blade / (float)Blades * MathF.Tau + (blade % 2) * 0.28f;
            Vector3 outward = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
            Vector3 across = new(-outward.Z, 0f, outward.X);
            Vector3 foot = blade == 0 ? Vector3.Zero : outward * 0.14f;
            float width = 0.068f + (blade % 2) * 0.015f;
            float height = 0.42f + (blade % 3) * 0.11f;
            float droop = 0.16f + (blade % 2) * 0.09f;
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
                new(position, normal, white, new Vector2(u, h), Vector2.Zero, Vector4.Zero, Vector4.Zero);
        }

        return new Mesh([.. vertices], [.. indices]);
    }

    /// <summary>Broad drifts from deep through lush to sunlit green.</summary>
    private static Vector3 ColorAt(Vector3 root)
    {
        float tone = 0.5f + 0.25f * MathF.Sin(root.X * 0.11f + root.Z * 0.04f + 3.1f)
            + 0.25f * MathF.Sin(root.Z * 0.13f - root.X * 0.05f + 9.2f);
        return tone < 0.5f
            ? Vector3.Lerp(Linear(0x2D, 0x8A, 0x32), Linear(0x4C, 0xB0, 0x38), tone * 2f)
            : Vector3.Lerp(Linear(0x4C, 0xB0, 0x38), Linear(0x78, 0xC9, 0x3F), (tone - 0.5f) * 2f);
    }

    /// <summary>A tint is linear, and these are written as screen (sRGB) colours.</summary>
    private static Vector3 Linear(int red, int green, int blue)
    {
        static float Channel(int value) => MathF.Pow(value / 255f, 2.2f);
        return new Vector3(Channel(red), Channel(green), Channel(blue));
    }
}
