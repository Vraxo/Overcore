using AwesomeAssertions;
using Overcore.Components;
using Overcore.Rendering;
using System.Numerics;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The chart unwrap: charts split where the geometry creases, rings unrolled exactly, everything packed into the atlas
/// with a gutter and nothing overlapping.
/// </summary>
/// <remarks>
/// The numbers that matter are geometric and independent of any GPU: a flat grid must flatten with no stretch, a
/// cylinder must unroll with no stretch and the right aspect ratio, a cube must split into six charts, and every
/// coordinate must land inside [0, 1] with a positive UV area in every triangle. A bake of a bad unwrap is not a
/// crash — it is a lightmap that looks like noise — so these are the checks that would otherwise be an eye.
/// </remarks>
public class LightmapChartUnwrapTests
{
    [Fact]
    public void AFlatGridIsOneChartWithNoStretch()
    {
        Mesh plane = Grid(4, 4, 2f, 2f);

        bool unwrapped = LightmapChartUnwrap.TryUnwrap(plane, resolution: 128, padding: 2,
            out Vector2[] coordinates, out LightmapUnwrapReport report);

        unwrapped.Should().BeTrue();
        coordinates.Length.Should().Be(plane.Indices.Length);
        report.Charts.Should().Be(1);
        report.CylindricalCharts.Should().Be(0, "a flat chart is projected, not unrolled");
        report.MaxStretch.Should().BeApproximately(1f, 0.02f);
        report.MaxCompression.Should().BeApproximately(1f, 0.02f);
        AssertAtlasUvs(coordinates);
        AssertEveryTriangleHasArea(coordinates);
    }

    [Fact]
    public void ACylinderUnrollsIntoOneChartOfTheRightAspect()
    {
        const float radius = 1.5f;
        const float height = 3f;
        Mesh cylinder = Cylinder(24, radius, height);

        bool unwrapped = LightmapChartUnwrap.TryUnwrap(cylinder, resolution: 256, padding: 2,
            out Vector2[] coordinates, out LightmapUnwrapReport report);

        unwrapped.Should().BeTrue();
        report.Charts.Should().Be(1, "the side of a cylinder is one developable chart");
        report.CylindricalCharts.Should().Be(1);

        // Unrolled, a cylinder side is a rectangle: circumference across, height down. An unwrap that read atan2 per
        // vertex instead of integrating along the edges would fold it over itself and get a very different number.
        (float width, float heightOfChart) = Bounds(coordinates);
        (width / heightOfChart).Should().BeApproximately(MathF.Tau * radius / height, 0.15f);
        report.MaxStretch.Should().BeLessThan(1.1f);
        AssertAtlasUvs(coordinates);
        AssertEveryTriangleHasArea(coordinates);
    }

    [Fact]
    public void ACubeSplitsIntoOneChartPerFace()
    {
        Mesh cube = Cube(1f);

        bool unwrapped = LightmapChartUnwrap.TryUnwrap(cube, resolution: 128, padding: 2,
            out Vector2[] coordinates, out LightmapUnwrapReport report);

        unwrapped.Should().BeTrue();
        report.Charts.Should().Be(6, "six faces at right angles to each other are six charts");
        report.CylindricalCharts.Should().Be(0);
        AssertAtlasUvs(coordinates);
        AssertEveryTriangleHasArea(coordinates);
    }

    [Fact]
    public void ChartsDoNotOverlap()
    {
        // Four separate boxes: each must get its own part of the atlas, which is what the shelf packing is for.
        Mesh boxes = Combine(Cube(1f), Cube(1f, new Vector3(3f, 0f, 0f)), Cube(1f, new Vector3(0f, 0f, 3f)),
            Cube(1f, new Vector3(3f, 0f, 3f)));

        bool unwrapped = LightmapChartUnwrap.TryUnwrap(boxes, resolution: 256, padding: 2,
            out Vector2[] coordinates, out LightmapUnwrapReport report);

        unwrapped.Should().BeTrue();
        report.Charts.Should().Be(24);

        // Total UV area cannot exceed the atlas, and with 24 charts packed it should be a good part of it rather than
        // a few cells: a packing bug shows up as a number near zero.
        float totalUvArea = 0f;
        for (int i = 0; i + 2 < coordinates.Length; i += 3)
        {
            totalUvArea += TriangleArea(coordinates[i], coordinates[i + 1], coordinates[i + 2]);
        }

        totalUvArea.Should().BeGreaterThan(0.1f).And.BeLessThanOrEqualTo(1f);
    }

    [Fact]
    public void AHelicalRampIsSplitUntilNothingOverlaps()
    {
        // Two turns of a shallow ribbon: every triangle faces about +Y, so a whole-bucket projection puts turn two
        // directly on top of turn one — the classic silent overlap, and the one a bake cannot survive.
        Mesh helix = Helix(turns: 2f, radius: 2f, width: 0.4f, risePerTurn: 0.35f, segments: 64);

        bool unwrapped = LightmapChartUnwrap.TryUnwrap(helix, resolution: 256, padding: 2,
            out Vector2[] coordinates, out LightmapUnwrapReport report);

        unwrapped.Should().BeTrue();
        report.Charts.Should().BeGreaterThan(1, "one chart per turn, because a turn covers the one below it");
        AssertAtlasUvs(coordinates);
        AssertEveryTriangleHasArea(coordinates);
        AssertNoTriangleOverlaps(coordinates);
    }

    [Fact]
    public void NoTwoTrianglesOverlapInTheAtlas()
    {
        // A closed curved surface goes down the projection path for all six normal buckets: the property that must
        // hold is simply that no two triangles in the finished atlas share area.
        Mesh sphere = Sphere(segments: 16, rings: 8, radius: 1f);

        LightmapChartUnwrap.TryUnwrap(sphere, resolution: 256, padding: 2, out Vector2[] coordinates,
            out LightmapUnwrapReport report).Should().BeTrue();

        report.Charts.Should().BeGreaterThan(1);
        AssertAtlasUvs(coordinates);
        AssertEveryTriangleHasArea(coordinates);
        AssertNoTriangleOverlaps(coordinates);
    }

    [Fact]
    public void AnEmptyOrDegenerateMeshIsRefused()
    {
        LightmapChartUnwrap.TryUnwrap(new Mesh([], []), 64, 2, out _, out _).Should().BeFalse();

        // Three collinear points: a triangle with no area cannot be charted, and refusing is the honest answer.
        Vertex[] vertices =
        [
            new(new Vector3(0f, 0f, 0f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new Vector3(1f, 0f, 0f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new Vector3(2f, 0f, 0f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
        ];
        LightmapChartUnwrap.TryUnwrap(new Mesh(vertices, [0u, 1u, 2u]), 64, 2, out _, out _).Should().BeFalse();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static void AssertAtlasUvs(Vector2[] coordinates)
    {
        foreach (Vector2 uv in coordinates)
        {
            float.IsFinite(uv.X).Should().BeTrue();
            uv.X.Should().BeInRange(0f, 1f);
            uv.Y.Should().BeInRange(0f, 1f);
        }
    }

    private static void AssertEveryTriangleHasArea(Vector2[] coordinates)
    {
        for (int i = 0; i + 2 < coordinates.Length; i += 3)
        {
            TriangleArea(coordinates[i], coordinates[i + 1], coordinates[i + 2])
                .Should().BeGreaterThan(1e-9f, $"triangle {i / 3} collapsed in the atlas");
        }
    }

    /// <summary>No two triangles share area — a separating-axis test on every pair, which is cheap at these sizes.</summary>
    private static void AssertNoTriangleOverlaps(Vector2[] coordinates)
    {
        int triangles = coordinates.Length / 3;
        for (int first = 0; first < triangles; first++)
        {
            for (int second = first + 1; second < triangles; second++)
            {
                bool overlapping = SeparatedAxisFails(
                    [coordinates[first * 3], coordinates[first * 3 + 1], coordinates[first * 3 + 2]],
                    [coordinates[second * 3], coordinates[second * 3 + 1], coordinates[second * 3 + 2]]);
                overlapping.Should().BeFalse($"triangle {first} and triangle {second} share atlas area");
            }
        }
    }

    /// <summary>True when no edge normal of either triangle separates them — that is, when they overlap in area.</summary>
    private static bool SeparatedAxisFails(Vector2[] first, Vector2[] second)
    {
        for (int shape = 0; shape < 2; shape++)
        {
            Vector2[] polygon = shape == 0 ? first : second;
            for (int i = 0; i < 3; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % 3];
                Vector2 axis = new(b.Y - a.Y, a.X - b.X);
                if (axis.LengthSquared() <= 1e-20f)
                {
                    continue;
                }

                (float minA, float maxA) = Span(first, axis);
                (float minB, float maxB) = Span(second, axis);
                if (minA >= maxB - 1e-6f || minB >= maxA - 1e-6f)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static (float Min, float Max) Span(Vector2[] corners, Vector2 axis)
    {
        float first = Vector2.Dot(corners[0], axis);
        float second = Vector2.Dot(corners[1], axis);
        float third = Vector2.Dot(corners[2], axis);
        return (MathF.Min(first, MathF.Min(second, third)), MathF.Max(first, MathF.Max(second, third)));
    }

    private static float TriangleArea(Vector2 a, Vector2 b, Vector2 c) =>
        MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) * 0.5f;

    private static (float Width, float Height) Bounds(Vector2[] coordinates)
    {
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;
        foreach (Vector2 uv in coordinates)
        {
            minX = MathF.Min(minX, uv.X);
            minY = MathF.Min(minY, uv.Y);
            maxX = MathF.Max(maxX, uv.X);
            maxY = MathF.Max(maxY, uv.Y);
        }

        return (maxX - minX, maxY - minY);
    }

    private static Vertex MakeVertex(Vector3 position, Vector3 normal) =>
        new(position, normal, RgbaFloat.White, Vector2.Zero);

    /// <summary>A grid of quads on the XZ plane, normal +Y, vertices shared between quads.</summary>
    private static Mesh Grid(int columns, int rows, float width, float depth)
    {
        List<Vertex> vertices = [];
        for (int row = 0; row <= rows; row++)
        {
            for (int column = 0; column <= columns; column++)
            {
                vertices.Add(MakeVertex(
                    new Vector3(width * column / columns, 0f, depth * row / rows),
                    Vector3.UnitY));
            }
        }

        List<uint> indices = [];
        int stride = columns + 1;
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                uint origin = (uint)(row * stride + column);
                uint below = origin + (uint)stride;
                indices.AddRange([origin, below, origin + 1u]);
                indices.AddRange([origin + 1u, below, below + 1u]);
            }
        }

        return new Mesh([.. vertices], [.. indices]);
    }

    /// <summary>
    /// The side of a cylinder about +Y, with the seam duplicated the way a lathe generates it: two vertices at the same
    /// position, which is exactly the case the welding has to recognise.
    /// </summary>
    private static Mesh Cylinder(int segments, float radius, float height)
    {
        List<Vertex> vertices = [];
        for (int ring = 0; ring < 2; ring++)
        {
            float y = ring == 0 ? 0f : height;
            for (int segment = 0; segment <= segments; segment++)
            {
                float angle = MathF.Tau * segment / segments;
                Vector3 normal = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
                vertices.Add(MakeVertex(new Vector3(normal.X * radius, y, normal.Z * radius), normal));
            }
        }

        List<uint> indices = [];
        int stride = segments + 1;
        for (int segment = 0; segment < segments; segment++)
        {
            uint bottom = (uint)segment;
            uint top = (uint)(stride + segment);
            indices.AddRange([bottom, top, bottom + 1u]);
            indices.AddRange([bottom + 1u, top, top + 1u]);
        }

        return new Mesh([.. vertices], [.. indices]);
    }

    /// <summary>Six unshared quads: a box the way a modeller ships one, with a hard edge at every join.</summary>
    private static Mesh Cube(float size, Vector3? offset = null)
    {
        Vector3 origin = offset ?? Vector3.Zero;
        List<Vertex> vertices = [];
        List<uint> indices = [];
        (Vector3 Normal, Vector3 Right, Vector3 Up)[] faces =
        [
            (Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (-Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
            (-Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
            (Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
            (-Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
        ];

        foreach ((Vector3 normal, Vector3 right, Vector3 up) in faces)
        {
            uint start = (uint)vertices.Count;
            Vector3 center = origin + normal * (size * 0.5f);
            Vector3 a = center - right * (size * 0.5f) - up * (size * 0.5f);
            Vector3 b = center + right * (size * 0.5f) - up * (size * 0.5f);
            Vector3 c = center + right * (size * 0.5f) + up * (size * 0.5f);
            Vector3 d = center - right * (size * 0.5f) + up * (size * 0.5f);
            vertices.Add(MakeVertex(a, normal));
            vertices.Add(MakeVertex(b, normal));
            vertices.Add(MakeVertex(c, normal));
            vertices.Add(MakeVertex(d, normal));
            indices.AddRange([start, start + 1u, start + 2u, start, start + 2u, start + 3u]);
        }

        return new Mesh([.. vertices], [.. indices]);
    }

    /// <summary>
    /// A shallow ribbon swept along a helix: two turns, both facing about +Y, one connected surface. Projected onto the
    /// XZ plane, the second turn lands on the first.
    /// </summary>
    private static Mesh Helix(float turns, float radius, float width, float risePerTurn, int segments)
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        int steps = (int)(segments * turns);
        for (int step = 0; step <= steps; step++)
        {
            float angle = MathF.Tau * turns * step / steps;
            float y = risePerTurn * turns * step / steps;
            Vector3 radial = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
            Vector3 center = new(radial.X * radius, y, radial.Z * radius);
            Vector3 normal = Vector3.Normalize(new Vector3(-0.15f * radial.X, 1f, -0.15f * radial.Z));
            vertices.Add(MakeVertex(center - radial * (width * 0.5f), normal));
            vertices.Add(MakeVertex(center + radial * (width * 0.5f), normal));
        }

        for (int step = 0; step < steps; step++)
        {
            uint near = (uint)(step * 2);
            uint far = near + 2u;
            indices.AddRange([near, near + 1u, far]);
            indices.AddRange([near + 1u, far + 1u, far]);
        }

        return new Mesh([.. vertices], [.. indices]);
    }

    /// <summary>
    /// A UV sphere: closed, curved, and so not a ring and not flat — the projection path at its hardest. The poles are
    /// single vertices rather than a collapsed ring, because a ring of coincident vertices would make zero-area
    /// triangles that no unwrap can chart and no test should ask for.
    /// </summary>
    private static Mesh Sphere(int segments, int rings, float radius)
    {
        List<Vertex> vertices = [MakeVertex(new Vector3(0f, radius, 0f), Vector3.UnitY)];
        for (int ring = 1; ring < rings; ring++)
        {
            float polar = MathF.PI * ring / rings;
            for (int segment = 0; segment < segments; segment++)
            {
                float azimuth = MathF.Tau * segment / segments;
                Vector3 normal = new(
                    MathF.Sin(polar) * MathF.Cos(azimuth),
                    MathF.Cos(polar),
                    MathF.Sin(polar) * MathF.Sin(azimuth));
                vertices.Add(MakeVertex(normal * radius, normal));
            }
        }

        uint southPole = (uint)vertices.Count;
        vertices.Add(MakeVertex(new Vector3(0f, -radius, 0f), -Vector3.UnitY));

        List<uint> indices = [];
        // North cap: the pole to the first ring.
        for (int segment = 0; segment < segments; segment++)
        {
            uint current = 1u + (uint)segment;
            uint next = 1u + (uint)((segment + 1) % segments);
            indices.AddRange([0u, next, current]);
        }

        // Bands between rings.
        for (int ring = 0; ring < rings - 2; ring++)
        {
            uint upper = 1u + (uint)(ring * segments);
            uint lower = upper + (uint)segments;
            for (int segment = 0; segment < segments; segment++)
            {
                uint a = upper + (uint)segment;
                uint b = upper + (uint)((segment + 1) % segments);
                uint c = lower + (uint)segment;
                uint d = lower + (uint)((segment + 1) % segments);
                indices.AddRange([a, d, c]);
                indices.AddRange([a, b, d]);
            }
        }

        // South cap: the last ring to the pole.
        uint lastRing = 1u + (uint)((rings - 2) * segments);
        for (int segment = 0; segment < segments; segment++)
        {
            uint current = lastRing + (uint)segment;
            uint next = lastRing + (uint)((segment + 1) % segments);
            indices.AddRange([current, next, southPole]);
        }

        return new Mesh([.. vertices], [.. indices]);
    }

    private static Mesh Combine(params Mesh[] meshes)
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        foreach (Mesh mesh in meshes)
        {
            uint offset = (uint)vertices.Count;
            vertices.AddRange(mesh.Vertices);
            foreach (uint index in mesh.Indices)
            {
                indices.Add(index + offset);
            }
        }

        return new Mesh([.. vertices], [.. indices]);
    }
}
