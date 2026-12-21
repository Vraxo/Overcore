using AwesomeAssertions;
using Overcore.Components;
using Overcore.Rendering;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Billboard quads and camera-facing ribbons: geometry, pivot maths, facing, and the
/// engine's winding convention (geometric normals oppose vertex normals).
/// </summary>
public class BillboardAndBeamTests
{
    private static SpriteMetadata Sprite() => new(
        "hero", 256, 256, new SpritePixelRect(32, 64, 64, 32), new Vector2(32, 16), 100f, Vector4.Zero);

    [Fact]
    public void BuildQuad_SizesByPixelsPerUnitAndAnchorsThePivot()
    {
        Mesh mesh = BillboardSprite.BuildQuad(Sprite());

        // 64x32 px at 100 px/unit = 0.64 x 0.32; pivot (32,16) from the rect's top-left.
        mesh.Vertices[0].Position.Should().Be(new Vector3(-0.32f, -0.16f, 0f));
        mesh.Vertices[1].Position.Should().Be(new Vector3(0.32f, -0.16f, 0f));
        mesh.Vertices[2].Position.Should().Be(new Vector3(0.32f, 0.16f, 0f));
        mesh.Vertices[3].Position.Should().Be(new Vector3(-0.32f, 0.16f, 0f));

        // UVs span the rect: u 32/256..96/256, v (GL, from bottom) 1-96/256 .. 1-64/256.
        mesh.Vertices[0].TexCoord.Should().Be(new Vector2(0.125f, 0.625f));
        mesh.Vertices[2].TexCoord.Should().Be(new Vector2(0.375f, 0.75f));
        mesh.Vertices.Should().OnlyContain(v => v.Normal == Vector3.UnitZ);
    }

    [Fact]
    public void BuildQuad_FlipsMirrorTheUVs()
    {
        Mesh flipped = BillboardSprite.BuildQuad(Sprite(), flipX: true, flipY: true);

        flipped.Vertices[0].TexCoord.Should().Be(new Vector2(0.375f, 0.75f));
        flipped.Vertices[2].TexCoord.Should().Be(new Vector2(0.125f, 0.625f));
    }

    [Fact]
    public void BuildQuad_GeometricNormalsOpposeVertexNormals()
    {
        Mesh mesh = BillboardSprite.BuildQuad(Sprite());

        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            Vector3 a = mesh.Vertices[mesh.Indices[t]].Position;
            Vector3 b = mesh.Vertices[mesh.Indices[t + 1]].Position;
            Vector3 c = mesh.Vertices[mesh.Indices[t + 2]].Position;
            Vector3 geometric = Vector3.Cross(b - a, c - a);
            Vector3.Dot(geometric, mesh.Vertices[mesh.Indices[t]].Normal).Should().BeLessThan(0f);
        }
    }

    [Fact]
    public void Facing_SphericalFacesTheCameraExactly()
    {
        Quaternion facing = BillboardSprite.Facing(Vector3.Zero, new Vector3(0f, 0f, 5f), Vector3.UnitY, BillboardMode.Spherical);

        MathF.Abs(facing.X).Should().BeApproximately(0f, 1e-6f);
        MathF.Abs(facing.Y).Should().BeApproximately(0f, 1e-6f);
        MathF.Abs(facing.Z).Should().BeApproximately(0f, 1e-6f);
        MathF.Abs(facing.W).Should().BeApproximately(1f, 1e-6f);
    }

    [Fact]
    public void Facing_CylindricalIgnoresCameraHeightButSphericalDoesNot()
    {
        Vector3 camera = new(5f, 10f, 0f);

        Vector3 cylindricalForward = Vector3.Transform(Vector3.UnitZ,
            BillboardSprite.Facing(Vector3.Zero, camera, Vector3.UnitY, BillboardMode.Cylindrical));
        cylindricalForward.Y.Should().BeApproximately(0f, 1e-6f);
        cylindricalForward.X.Should().BePositive();

        Vector3 sphericalForward = Vector3.Transform(Vector3.UnitZ,
            BillboardSprite.Facing(Vector3.Zero, camera, Vector3.UnitY, BillboardMode.Spherical));
        sphericalForward.Y.Should().BePositive();
    }

    [Fact]
    public void Facing_DegenerateCasesFallBackToIdentity()
    {
        BillboardSprite.Facing(Vector3.One, Vector3.One, Vector3.UnitY, BillboardMode.Spherical)
            .Should().Be(Quaternion.Identity);
        BillboardSprite.Facing(Vector3.Zero, new Vector3(0f, 5f, 0f), Vector3.UnitY, BillboardMode.Spherical)
            .Should().Be(Quaternion.Identity);
    }

    [Fact]
    public void BuildRibbon_OffsetsPerpendicularToThePathTowardTheCamera()
    {
        Vector3[] points = [Vector3.Zero, new Vector3(0f, 0f, 10f)];
        Mesh mesh = LineBeam.BuildRibbon(points, 0.1f, new Vector3(10f, 0f, 5f), Vector4.One);

        mesh.Vertices.Should().HaveCount(4);
        // Beam along +Z, camera at +X: the ribbon's width runs along Y.
        mesh.Vertices[0].Position.Should().Be(new Vector3(0f, -0.05f, 0f));
        mesh.Vertices[1].Position.Should().Be(new Vector3(0f, 0.05f, 0f));
        mesh.Vertices[2].Position.Y.Should().BeApproximately(-0.05f, 1e-6f);
        mesh.Vertices[3].Position.Z.Should().Be(10f);

        // UV.x is metres along the beam; normals face the camera half-space.
        mesh.Vertices[0].TexCoord.X.Should().Be(0f);
        mesh.Vertices[2].TexCoord.X.Should().Be(10f);
        mesh.Vertices[0].Normal.X.Should().BePositive();
    }

    [Fact]
    public void BuildRibbon_GeometricNormalsOpposeVertexNormals()
    {
        Vector3[] points = [Vector3.Zero, new Vector3(1f, 2f, 0f), new Vector3(3f, 2f, 4f)];
        Mesh mesh = LineBeam.BuildRibbon(points, 0.2f, new Vector3(5f, 5f, 5f), Vector4.One);

        mesh.Indices.Should().HaveCount(12);
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            Vector3 a = mesh.Vertices[mesh.Indices[t]].Position;
            Vector3 b = mesh.Vertices[mesh.Indices[t + 1]].Position;
            Vector3 c = mesh.Vertices[mesh.Indices[t + 2]].Position;
            Vector3 geometric = Vector3.Cross(b - a, c - a);
            Vector3.Dot(geometric, mesh.Vertices[mesh.Indices[t]].Normal).Should().BeLessThan(0f);
        }
    }

    [Fact]
    public void BuildRibbon_WithFewerThanTwoPointsIsEmpty()
    {
        LineBeam.BuildRibbon([Vector3.Zero], 0.1f, Vector3.One, Vector4.One).Vertices.Should().BeEmpty();
        LineBeam.BuildRibbon([], 0.1f, Vector3.One, Vector4.One).Vertices.Should().BeEmpty();
    }

    [Fact]
    public void Catalog_OffersSpriteRendererAndLineBeam()
    {
        ComponentCatalog.Find("Sprite Renderer")!.ComponentType.Should().Be(typeof(SpriteRenderer));
        ComponentCatalog.Find("Line Beam")!.ComponentType.Should().Be(typeof(LineBeam));
    }
}
