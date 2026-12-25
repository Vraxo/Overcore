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
