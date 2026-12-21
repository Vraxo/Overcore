using AwesomeAssertions;
using Overcore.Components;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The analytic primitives (sphere, cylinder, cone, capsule, quad) beside the cube and plane:
/// dimensions, closed-solid volume with the engine's winding sign, unit normals, sane UVs, and
/// indices that stay inside the vertex buffer. The winding expectation is calibrated on the
/// cube, whose signed volume is −1 — every closed primitive must agree with it, because the
/// pipeline's front-face convention is the cube's.
/// </summary>
public class PrimitiveMeshTests
{
    [Fact]
    public void Cube_SignedVolumeIsNegativeOne_TheConventionAnchor()
    {
        SignedVolume(Mesh.CreateCube()).Should().BeApproximately(-1f, 1e-5f);
    }

    [Fact]
    public void Sphere_HasTheRightBoundsAndVolume()
    {
        Mesh sphere = Mesh.CreateSphere(radius: 0.5f);

        sphere.AABB.Min.X.Should().BeApproximately(-0.5f, 1e-6f);
        sphere.AABB.Min.Y.Should().BeApproximately(-0.5f, 1e-6f);
        sphere.AABB.Min.Z.Should().BeApproximately(-0.5f, 1e-6f);
        sphere.AABB.Max.X.Should().BeApproximately(0.5f, 1e-6f);
        sphere.AABB.Max.Y.Should().BeApproximately(0.5f, 1e-6f);
        sphere.AABB.Max.Z.Should().BeApproximately(0.5f, 1e-6f);

        // Inscribed polyhedron: a little under the analytic 4/3·π·r³, same (negative) sign.
        float analytic = 4f / 3f * MathF.PI * 0.125f;
        SignedVolume(sphere).Should().BeNegative().And.BeGreaterThan(-analytic);
        SignedVolume(sphere).Should().BeLessThan(-analytic * 0.8f);
    }

    [Fact]
    public void Cylinder_HasUnityDimensionsAndVolume()
    {
        Mesh cylinder = Mesh.CreateCylinder();

        cylinder.AABB.Min.X.Should().BeApproximately(-0.5f, 1e-6f);
        cylinder.AABB.Min.Y.Should().Be(-1f);
        cylinder.AABB.Min.Z.Should().BeApproximately(-0.5f, 1e-6f);
        cylinder.AABB.Max.X.Should().BeApproximately(0.5f, 1e-6f);
        cylinder.AABB.Max.Y.Should().Be(1f);
        cylinder.AABB.Max.Z.Should().BeApproximately(0.5f, 1e-6f);

        float analytic = MathF.PI * 0.25f * 2f;
        SignedVolume(cylinder).Should().BeLessThan(-analytic * 0.9f);
        SignedVolume(cylinder).Should().BeGreaterThan(-analytic);
    }

    [Fact]
    public void Cone_TapersToAnApexAtTopHeight()
    {
        Mesh cone = Mesh.CreateCone(radius: 0.75f, height: 2f);

        cone.AABB.Min.Y.Should().BeApproximately(-1f, 1e-6f);
        cone.AABB.Max.Y.Should().BeApproximately(1f, 1e-6f);
        cone.AABB.Max.X.Should().BeApproximately(0.75f, 1e-6f);

        float analytic = MathF.PI * 0.5625f * 2f / 3f;
        SignedVolume(cone).Should().BeLessThan(-analytic * 0.85f);
        SignedVolume(cone).Should().BeGreaterThan(-analytic);
    }

    [Fact]
    public void Capsule_BoundsSpanCylinderPlusBothCaps()
    {
        Mesh capsule = Mesh.CreateCapsule(radius: 0.5f, cylinderHeight: 1f);

        capsule.AABB.Min.X.Should().BeApproximately(-0.5f, 1e-6f);
        capsule.AABB.Min.Y.Should().BeApproximately(-1f, 1e-6f);
        capsule.AABB.Min.Z.Should().BeApproximately(-0.5f, 1e-6f);
        capsule.AABB.Max.X.Should().BeApproximately(0.5f, 1e-6f);
        capsule.AABB.Max.Y.Should().BeApproximately(1f, 1e-6f);
        capsule.AABB.Max.Z.Should().BeApproximately(0.5f, 1e-6f);

        // Cylinder section plus one full sphere of caps, slightly inscribed.
        float analytic = (MathF.PI * 0.25f * 1f) + (4f / 3f * MathF.PI * 0.125f);
        SignedVolume(capsule).Should().BeLessThan(-analytic * 0.85f);
        SignedVolume(capsule).Should().BeGreaterThan(-analytic);
    }

    [Fact]
    public void Quad_IsAFlatUnitSquareFacingPlusZ()
    {
        Mesh quad = Mesh.CreateQuad();

        quad.AABB.Min.Should().Be(new Vector3(-0.5f, -0.5f, 0f));
        quad.AABB.Max.Should().Be(new Vector3(0.5f, 0.5f, 0f));
        quad.Vertices.Should().OnlyContain(vertex => vertex.Normal == new Vector3(0, 0, 1));
        quad.Vertices.Select(vertex => vertex.TexCoord).Should().BeEquivalentTo(
            [new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1)]);
    }

    [Fact]
    public void Primitives_HaveUnitNormalsSaneUvsAndValidIndices()
    {
        Mesh[] primitives =
        [
            Mesh.CreateCube(),
            Mesh.CreateSphere(),
            Mesh.CreateCylinder(),
            Mesh.CreateCone(),
            Mesh.CreateCapsule(),
            Mesh.CreateQuad(),
        ];

        foreach (Mesh mesh in primitives)
        {
            mesh.Vertices.Should().OnlyContain(vertex =>
                MathF.Abs(vertex.Normal.Length() - 1f) < 1e-5f
                && vertex.TexCoord.X >= 0f && vertex.TexCoord.X <= 1f
                && vertex.TexCoord.Y >= 0f && vertex.TexCoord.Y <= 1f
                && float.IsFinite(vertex.Position.X)
                && float.IsFinite(vertex.Position.Y)
                && float.IsFinite(vertex.Position.Z));
            mesh.Indices.Should().OnlyContain(index => index < (uint)mesh.Vertices.Length);
            mesh.Indices.Length.Should().BeGreaterThan(0);
        }
    }

    [Fact]
    public void Primitives_GeometricNormalsOpposeVertexNormals_LikeTheCube()
    {
        Mesh[] primitives =
        [
            Mesh.CreateSphere(),
            Mesh.CreateCylinder(),
            Mesh.CreateCone(),
            Mesh.CreateCapsule(),
            Mesh.CreateQuad(),
        ];

        foreach (Mesh mesh in primitives)
        {
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                Vertex a = mesh.Vertices[mesh.Indices[i]];
                Vertex b = mesh.Vertices[mesh.Indices[i + 1]];
                Vertex c = mesh.Vertices[mesh.Indices[i + 2]];
                Vector3 geometric = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                if (geometric.LengthSquared() < 1e-12f)
                {
                    continue; // Pole/rim degenerates carry no surface.
                }

                Vector3.Dot(geometric, a.Normal).Should().BeLessThan(0f);
            }
        }
    }

    [Fact]
    public void Factories_RejectDegenerateParameters()
    {
        Action sphere = () => Mesh.CreateSphere(radius: 0f);
        sphere.Should().Throw<ArgumentOutOfRangeException>();
        Action cylinder = () => Mesh.CreateCylinder(height: -1f);
        cylinder.Should().Throw<ArgumentOutOfRangeException>();
        Action fewSegments = () => Mesh.CreateSphere(radialSegments: 2);
        fewSegments.Should().Throw<ArgumentOutOfRangeException>();
        Action quad = () => Mesh.CreateQuad(size: 0f);
        quad.Should().Throw<ArgumentOutOfRangeException>();
        Action capsule = () => Mesh.CreateCapsule(cylinderHeight: -0.5f);
        capsule.Should().Throw<ArgumentOutOfRangeException>();
    }


    [Fact]
    public void Torus_BoundsSpanMajorPlusMinor()
    {
        Mesh torus = Mesh.CreateTorus(majorRadius: 2f, minorRadius: 0.5f, tubularSegments: 32, radialSegments: 12);

        torus.AABB.Max.X.Should().BeApproximately(2.5f, 1e-4f);
        torus.AABB.Min.X.Should().BeApproximately(-2.5f, 1e-4f);
        torus.AABB.Max.Z.Should().BeApproximately(2.5f, 1e-4f);
        torus.AABB.Min.Z.Should().BeApproximately(-2.5f, 1e-4f);
        torus.AABB.Max.Y.Should().BeApproximately(0.5f, 1e-4f);
        torus.AABB.Min.Y.Should().BeApproximately(-0.5f, 1e-4f);

        // Watertight tube: signed volume magnitude matches the analytic 2*pi^2*R*r^2.
        float analytic = 2f * MathF.PI * MathF.PI * 2f * 0.25f;
        SignedVolume(torus).Should().BeApproximately(-analytic, analytic * 0.10f);
    }

    [Fact]
    public void Torus_RejectsBadParameters()
    {
        Action badMinor = () => Mesh.CreateTorus(minorRadius: 0f);
        badMinor.Should().Throw<ArgumentOutOfRangeException>();
        Action badMajor = () => Mesh.CreateTorus(majorRadius: -1f);
        badMajor.Should().Throw<ArgumentOutOfRangeException>();
        Action badTubular = () => Mesh.CreateTorus(tubularSegments: 2);
        badTubular.Should().Throw<ArgumentOutOfRangeException>();
        Action badRadial = () => Mesh.CreateTorus(radialSegments: 2);
        badRadial.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>Signed volume by the divergence theorem over the indexed triangles.</summary>
    private static float SignedVolume(Mesh mesh)
    {
        float volume = 0f;
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            Vector3 a = mesh.Vertices[mesh.Indices[i]].Position;
            Vector3 b = mesh.Vertices[mesh.Indices[i + 1]].Position;
            Vector3 c = mesh.Vertices[mesh.Indices[i + 2]].Position;
            volume += Vector3.Dot(a, Vector3.Cross(b, c)) / 6f;
        }

        return volume;
    }
}
