using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Lighting;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The probe layer's pure half: the spherical-harmonic basis and its normalisation, the tetrahedralisation and
/// the interpolation over it, the bake's two invariants (a constant sky comes back constant, and a floor
/// brightens from below), and the asset round trip. Everything here runs without a window, which is the point:
/// a probe that interpolates to the wrong colour is a maths error, and maths errors are testable in CI.
/// </summary>
public class LightProbeTests
{
    // ------------------------------------------------------------------ spherical harmonics

    [Fact]
    public void Ambient_EvaluatesToTheSameRadianceInEveryDirection()
    {
        Vector3 radiance = new(0.2f, 0.35f, 0.6f);
        SphericalHarmonicsL2 field = SphericalHarmonicsL2.Ambient(radiance);

        foreach (Vector3 normal in Directions().Take(64))
        {
            ShouldBeNear(field.Evaluate(normal), radiance, 1e-4f);
        }
    }

    [Fact]
    public void Directional_IsBrightestTowardTheLightAndDarkBehindIt()
    {
        // A light arriving along +Y: a surface facing up receives more than one facing down, and the two
        // horizontals are equal.
        SphericalHarmonicsL2 field = SphericalHarmonicsL2.Directional(Vector3.One, Vector3.UnitY);

        float up = field.Evaluate(Vector3.UnitY).X;
        float down = field.Evaluate(-Vector3.UnitY).X;
        float side = field.Evaluate(Vector3.UnitX).X;
        float oppositeSide = field.Evaluate(-Vector3.UnitX).X;

        up.Should().BeGreaterThan(side);
        side.Should().BeApproximately(oppositeSide, 1e-5f);
        down.Should().BeLessThan(side);
        down.Should().BeGreaterThanOrEqualTo(0f);
    }

    [Fact]
    public void Accumulate_ReproducesAConstantFieldExactly()
    {
        // A constant radiance integrated over a uniform direction set is the constant: the quadrature is exact
        // for the DC term, which is what lets a probe under an open sky come back with the sky's own value.
        Vector3 ambient = new(0.08f, 0.08f, 0.08f);
        int count = 128;
        float weight = 4f * MathF.PI / count;

        SphericalHarmonicsL2 field = default;
        for (int i = 0; i < count; i++)
        {
            field.Accumulate(ambient, LightProbeBaker.FibonacciDirection(i, count), weight);
        }

        ShouldBeNear(field.Evaluate(Vector3.UnitY), ambient, 1e-3f);
    }

    [Fact]
    public void FibonacciDirections_CoverTheSphereEvenly()
    {
        const int count = 256;
        Vector3 sum = Vector3.Zero;
        for (int i = 0; i < count; i++)
        {
            Vector3 direction = LightProbeBaker.FibonacciDirection(i, count);
            direction.Length().Should().BeApproximately(1f, 1e-4f);
            sum += direction;
        }

        // A spiral that covers the sphere has no net direction: the sum cancels to within a sample's worth.
        sum.Length().Should().BeLessThan(0.5f);
    }

    [Fact]
    public void WeightedSum_BlendsByWeightAndIgnoresZeroWeights()
    {
        SphericalHarmonicsL2 left = SphericalHarmonicsL2.Ambient(Vector3.Zero);
        SphericalHarmonicsL2 right = SphericalHarmonicsL2.Ambient(Vector3.One);
        int[] indices = [0, 1];
        float[] weights = [0.25f, 0.75f];

        SphericalHarmonicsL2 blended = SphericalHarmonicsL2.WeightedSum([left, right], indices, weights);
        ShouldBeNear(blended.Evaluate(Vector3.UnitY), new Vector3(0.75f), 1e-4f);

        SphericalHarmonicsL2.WeightedSum([left, right], [1], [0f]).IsFinite.Should().BeTrue();
        SphericalHarmonicsL2.Lerp(left, right, 0f).Should().Be(left);
        SphericalHarmonicsL2.Lerp(left, right, 1f).Should().Be(right);
    }

    [Fact]
    public void WriteCoefficients_UsesTheShaderOrdering()
    {
        SphericalHarmonicsL2 field = SphericalHarmonicsL2.Ambient(new Vector3(1f, 2f, 3f));
        float[] packed = new float[SphericalHarmonicsL2.CoefficientCount * 3];
        field.WriteCoefficients(packed);

        // Only l=0 is populated by a constant field, and its value is ambient * 2√π.
        packed[0].Should().BeApproximately(2f * MathF.Sqrt(MathF.PI), 1e-4f);
        packed[1].Should().BeApproximately(4f * MathF.Sqrt(MathF.PI), 1e-4f);
        packed[3..].Should().OnlyContain(value => MathF.Abs(value) < 1e-6f);
    }

    // ------------------------------------------------------------------ tetrahedralisation

    [Fact]
    public void Tetrahedralize_AFullCubeUsesEveryCornerAndCoversItsInterior()
    {
        Vector3[] corners = CubeCorners(1f);
        ProbeTetrahedron[] cells = ProbeTetrahedralizer.Tetrahedralize(corners);

        // A cube's Delaunay tetrahedralisation is five or six cells depending on which diagonal wins.
        cells.Should().HaveCountGreaterThanOrEqualTo(5);
        cells.SelectMany(cell => new[] { cell.A, cell.B, cell.C, cell.D }).Distinct()
            .Should().BeEquivalentTo(Enumerable.Range(0, 8));

        LightProbeVolume volume = LightProbeVolume.Build(corners, Enumerable.Repeat(SphericalHarmonicsL2.Zero, 8).ToArray());
        Span<int> indices = stackalloc int[4];
        Span<float> weights = stackalloc float[4];
        volume.TrySample(Vector3.Zero, indices, weights).Should().BeTrue();

        float total = weights[0] + weights[1] + weights[2] + weights[3];
        total.Should().BeApproximately(1f, 1e-4f);
        weights.ToArray().Should().OnlyContain(weight => weight >= -1e-5f);
    }

    [Fact]
    public void Tetrahedralize_AnInteriorProbeBecomesACellCorner()
    {
        // The sign of the circumsphere test decides everything here: a test that treated outside as inside
        // would delete no cell when it should, leave the fourth point outside the mesh, and sample back the
        // wrong field. Four corners plus a point well inside them must produce cells that own the point.
        Vector3[] points =
        [
            new Vector3(0f, 0f, 0f), new Vector3(2f, 0f, 0f), new Vector3(0f, 2f, 0f), new Vector3(0f, 0f, 2f),
            new Vector3(0.3f, 0.3f, 0.3f),
        ];
        ProbeTetrahedron[] cells = ProbeTetrahedralizer.Tetrahedralize(points);

        cells.Should().HaveCountGreaterThanOrEqualTo(4);
        cells.SelectMany(cell => new[] { cell.A, cell.B, cell.C, cell.D }).Distinct().Should().HaveCount(5);

        SphericalHarmonicsL2[] fields = [.. points.Select((_, index) => SphericalHarmonicsL2.Ambient(new Vector3(index, 0f, 0f)))];
        LightProbeVolume volume = LightProbeVolume.Build(points, fields);

        // Standing on a probe is the one place interpolation must be exact for any field: all the weight is
        // that probe's.
        ShouldBeNear(volume.Sample(points[4]).Evaluate(Vector3.UnitY), new Vector3(4f, 0f, 0f), 1e-3f);
        ShouldBeNear(volume.Sample(points[1]).Evaluate(Vector3.UnitY), new Vector3(1f, 0f, 0f), 1e-3f);
    }

    [Fact]
    public void Tetrahedralize_DegenerateCloudsProduceNoCells()
    {
        ProbeTetrahedralizer.Tetrahedralize([]).Should().BeEmpty();
        ProbeTetrahedralizer.Tetrahedralize([Vector3.Zero, Vector3.UnitX, Vector3.UnitY]).Should().BeEmpty();

        // Four coplanar probes: there is no volume to interpolate in. (Written out rather than as Vector3.One:
        // (1,1,1) is not on the z = 0 plane, and that would be an ordinary tetrahedron, not a degenerate one.)
        ProbeTetrahedralizer.Tetrahedralize(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new Vector3(1f, 1f, 0f)]).Should().BeEmpty();
    }

    [Fact]
    public void Sample_ReproducesALinearFieldExactly()
    {
        // Linear interpolation over a tetrahedron is exact for a field that is linear in space, so a probe grid
        // whose DC coefficient varies linearly with height must reconstruct that line at any interior point.
        // This is the property that makes tetrahedral interpolation different from picking the nearest probe.
        List<Vector3> positions = [];
        List<SphericalHarmonicsL2> fields = [];
        for (int x = 0; x <= 2; x++)
        for (int y = 0; y <= 2; y++)
        for (int z = 0; z <= 2; z++)
        {
            Vector3 position = new(x, y, z);
            positions.Add(position);
            fields.Add(SphericalHarmonicsL2.Ambient(new Vector3(0f, position.Y * 0.5f, 0f)));
        }

        LightProbeVolume volume = LightProbeVolume.Build(positions, fields);

        foreach (Vector3 probe in new[]
                 {
                     new Vector3(0.5f, 1.25f, 0.75f),
                     new Vector3(1.1f, 0.4f, 1.6f),
                     new Vector3(1f, 1f, 1f),
                 })
        {
            volume.Evaluate(probe, Vector3.UnitY).Y.Should().BeApproximately(probe.Y * 0.5f, 1e-3f);
        }
    }

    [Fact]
    public void Sample_OutsideTheHullStaysFiniteAndKeepsTheNearestEdge()
    {
        LightProbeVolume volume = LightProbeVolume.Build(CubeCorners(1f),
            Enumerable.Repeat(SphericalHarmonicsL2.Ambient(Vector3.One), 8).ToArray());

        foreach (Vector3 outside in new[] { new Vector3(9f, 9f, 9f), new Vector3(-40f, 2f, 0f), new Vector3(0f, 0f, 30f) })
        {
            SphericalHarmonicsL2 field = volume.Sample(outside);
            field.IsFinite.Should().BeTrue();
            ShouldBeNear(field.Evaluate(Vector3.UnitY), Vector3.One, 1e-3f);
        }
    }

    [Fact]
    public void Sample_WithoutCellsFallsBackToTheNearestProbe()
    {
        // Two probes cannot span a volume, so the answer is the nearer of them — never an interpolation.
        LightProbeVolume volume = LightProbeVolume.Build(
            [Vector3.Zero, new Vector3(10f, 0f, 0f)],
            [SphericalHarmonicsL2.Ambient(Vector3.Zero), SphericalHarmonicsL2.Ambient(Vector3.One)]);

        ShouldBeNear(volume.Sample(new Vector3(9f, 0f, 0f)).Evaluate(Vector3.UnitY), Vector3.One, 1e-4f);
        ShouldBeNear(volume.Sample(new Vector3(1f, 0f, 0f)).Evaluate(Vector3.UnitY), Vector3.Zero, 1e-4f);
        LightProbeVolume.Empty.Sample(Vector3.Zero).Should().Be(SphericalHarmonicsL2.Zero);
    }

    // ------------------------------------------------------------------ the bake

    [Fact]
    public void Bake_UnderAnOpenSkyReproducesTheSky()
    {
        LightProbeBakeSettings settings = new() { DirectionCount = 64, AmbientColor = new Vector3(0.25f) };
        Vector3[] probes = [new Vector3(0f, 5f, 0f), new Vector3(4f, 6f, 2f)];

        IReadOnlyList<SphericalHarmonicsL2> fields =
            LightProbeBaker.Bake(probes, [], [], settings);

        fields.Should().HaveCount(2);
        foreach (SphericalHarmonicsL2 field in fields)
        {
            field.IsFinite.Should().BeTrue();
            field.IsNonNegative.Should().BeTrue();
            ShouldBeNear(field.Evaluate(Vector3.UnitY), new Vector3(0.25f), 0.02f);
            ShouldBeNear(field.Evaluate(-Vector3.UnitY), new Vector3(0.25f), 0.02f);
        }
    }

    [Fact]
    public void Bake_AGroundPlaneBrightensTheProbeFromBelow()
    {
        // A green floor under a white sky: a probe one metre up must see white above and the floor's green
        // bounce below. This is the whole point of the layer — the character walking there picks up the floor.
        Mesh ground = Mesh.CreatePlane(40f);
        LightmapBakeMesh mesh = new("Ground", ground.Vertices, ground.Indices, Matrix4x4.Identity, 0, GreenAlbedo(ground));
        LightProbeBakeSettings settings = new()
        {
            DirectionCount = 256,
            AmbientColor = new Vector3(0.6f, 0.6f, 0.7f),
            IndirectBounceStrength = 0.8f,
        };

        SphericalHarmonicsL2 field = LightProbeBaker.Bake([new Vector3(0f, 1f, 0f)], [mesh], [], settings)[0];

        Vector3 up = field.Evaluate(Vector3.UnitY);
        Vector3 down = field.Evaluate(-Vector3.UnitY);

        up.Y.Should().BeGreaterThan(down.Y);
        // The downward hemisphere is green-tinted: its green channel is the strongest of the three.
        down.Y.Should().BeGreaterThan(down.X);
        down.Y.Should().BeGreaterThan(down.Z);
    }

    [Fact]
    public void Bake_IsDeterministic()
    {
        Mesh ground = Mesh.CreatePlane(20f);
        LightmapBakeMesh mesh = new("Ground", ground.Vertices, ground.Indices, Matrix4x4.Identity, 0, GreenAlbedo(ground));
        LightProbeBakeSettings settings = new() { DirectionCount = 32 };

        IReadOnlyList<SphericalHarmonicsL2> first =
            LightProbeBaker.Bake([new Vector3(1f, 2f, 3f)], [mesh], [], settings);
        IReadOnlyList<SphericalHarmonicsL2> second =
            LightProbeBaker.Bake([new Vector3(1f, 2f, 3f)], [mesh], [], settings);

        first[0].Should().Be(second[0]);
    }

    [Fact]
    public void Bake_RejectsSettingsOutsideTheirRanges()
    {
        Action tooCoarse = () => LightProbeBaker.Bake([Vector3.Zero], [], [], new LightProbeBakeSettings { DirectionCount = 1 });
        Action negativeAmbient = () => LightProbeBaker.Bake([Vector3.Zero], [], [],
            new LightProbeBakeSettings { AmbientColor = new Vector3(-1f) });
        Action noBounceReach = () => LightProbeBaker.Bake([Vector3.Zero], [], [],
            new LightProbeBakeSettings { IndirectBounceDistance = 0f });

        tooCoarse.Should().Throw<ArgumentOutOfRangeException>();
        negativeAmbient.Should().Throw<ArgumentOutOfRangeException>();
        noBounceReach.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ------------------------------------------------------------------ assets and scenes

    [Fact]
    public void Asset_RoundTripsPositionsAndFields()
    {
        string directory = Path.Combine(Path.GetTempPath(), "overcore-probes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Vector3[] positions = [new Vector3(1f, 2f, 3f), new Vector3(-4f, 0.5f, 7f)];
            SphericalHarmonicsL2[] fields =
            [
                SphericalHarmonicsL2.Ambient(new Vector3(0.1f, 0.2f, 0.3f)),
                SphericalHarmonicsL2.Directional(new Vector3(1f, 1f, 1f), Vector3.UnitY),
            ];

            string path = Path.Combine(directory, "Cloud.lightprobes");
            LightProbeAsset.Save(path, positions, fields);
            File.Exists(path).Should().BeTrue();
            File.Exists(path + ".meta").Should().BeTrue();

            LightProbeVolume volume = LightProbeAsset.LoadVolume(path);
            volume.Positions.Should().BeEquivalentTo(positions);
            volume.Coefficients[0].Should().Be(fields[0]);
            volume.Coefficients[1].Should().Be(fields[1]);
            volume.Tetrahedra.Should().BeEmpty("two probes span no volume");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Asset_RefusesAProbeWithoutNineCoefficients()
    {
        string directory = Path.Combine(Path.GetTempPath(), "overcore-probes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "Broken.lightprobes");
            File.WriteAllText(path, """
                Version: 1
                Probes:
                - Position: [0, 0, 0]
                  Coefficients:
                  - [1, 2, 3]
                """);

            Action load = () => LightProbeAsset.LoadVolume(path);
            load.Should().Throw<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SceneBake_WritesAGroupAssetAndLeavesItLoaded()
    {
        string directory = Path.Combine(Path.GetTempPath(), "overcore-probes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            GameObject ground = new("Ground");
            ground.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreatePlane(40f),
                MeshName = string.Empty,
                Material = new Material(null, string.Empty),
            });

            GameObject sun = new("Sun");
            sun.AddComponent(new Light { Type = LightType.Directional, Intensity = 2f, AmbientStrength = 0.5f });

            GameObject probes = new("Probes");
            LightProbeGroup group = probes.AddComponent(new LightProbeGroup());
            group.GenerateGrid(2, 2, 2, new Vector3(4f, 2f, 4f));
            group.Probes.Count.Should().Be(8);

            Scene scene = new("Test.scene", [ground, sun, probes]);

            SceneLightProbeBakeResult result = SceneLightProbeBaker.BakeAndSave(scene, directory);

            result.GroupCount.Should().Be(1);
            result.ProbeCount.Should().Be(8);
            group.BakedProbes.Should().StartWith("Assets/LightProbes/").And.EndWith(".lightprobes");
            File.Exists(Path.Combine(directory, group.BakedProbes.Replace('/', Path.DirectorySeparatorChar)))
                .Should().BeTrue();
            group.Volume.Should().NotBeNull();
            group.Volume!.ProbeCount.Should().Be(8);
            group.Volume!.Tetrahedra.Should().NotBeEmpty();

            // The scene's own ambient (0.5 × 2 × white) is what the probes were baked against.
            group.Volume.Sample(new Vector3(0f, 1f, 0f)).Evaluate(Vector3.UnitY).X
                .Should().BeGreaterThan(0f);

            LightProbes.Groups(scene).Should().ContainSingle();
            LightProbes.TrySample(scene, new Vector3(0f, 1f, 0f), out _).Should().BeTrue();
            LightProbes.HasCoverage(scene).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SceneBakeInMemory_AttachesTheCloudAndWritesNothing()
    {
        // The path a project whose world is built in code takes: the template's island exists only after the
        // scene starts, so its bake cannot go through a file. Nothing may touch the disk on this route.
        string directory = Path.Combine(Path.GetTempPath(), "overcore-probes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            GameObject ground = new("Ground");
            ground.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreatePlane(40f),
                MeshName = string.Empty,
                Material = new Material(null, string.Empty),
            });

            GameObject probes = new("Probes");
            LightProbeGroup group = probes.AddComponent(new LightProbeGroup());
            group.GenerateGrid(2, 2, 2, new Vector3(4f, 2f, 4f));

            Scene scene = new("Test.scene", [ground, probes]);

            SceneLightProbeBakeResult result = SceneLightProbeBaker.BakeInMemory(scene,
                new LightProbeBakeSettings { DirectionCount = 16 });

            result.ProbeCount.Should().Be(8);
            group.Volume.Should().NotBeNull();
            group.BakedProbes.Should().BeEmpty("an in-memory bake names no asset");
            Directory.EnumerateFileSystemEntries(directory).Should().BeEmpty();

            // The sampler answers for the scene it was given, once per frame.
            SceneProbeSampler sampler = new();
            sampler.BeginFrame(scene);
            sampler.HasCoverage.Should().BeTrue();
            sampler.VolumeCount.Should().Be(1);
            // Asked by position, the sampler answers for the position.
            sampler.Sample(null, new Vector3(0f, 1f, 0f)).Should().NotBeNull();
            sampler.Sample(null, new Vector3(400f, 0f, 0f)).Should().BeNull("nothing covers that point");

            // Asked by object it answers once: the second call is the memo, not a second lookup — which is what
            // makes a dozen submeshes one probe evaluation.
            sampler.Sample(probes, new Vector3(0f, 1f, 0f)).Should().NotBeNull();
            sampler.Sample(probes, new Vector3(400f, 0f, 0f)).Should().NotBeNull("the object was already resolved");

            // And the next frame forgets, so a bake that lands mid-session takes effect immediately.
            sampler.BeginFrame(scene);
            sampler.Sample(probes, new Vector3(400f, 0f, 0f)).Should().BeNull("coverage is re-read every frame");

            sampler.BeginFrame(null);
            sampler.HasCoverage.Should().BeFalse();
            sampler.Sample(null, new Vector3(0f, 1f, 0f)).Should().BeNull();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SceneBake_WithoutAProbeGroupSaysSo()
    {
        Scene scene = new("Test.scene", [new GameObject("Empty")]);
        Action bake = () => SceneLightProbeBaker.BakeAndSave(scene, Path.GetTempPath());
        bake.Should().Throw<InvalidOperationException>().WithMessage("*LightProbeGroup*");
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The corners of a cube of half-extent <paramref name="half"/>: the smallest cloud with a volume.</summary>
    private static Vector3[] CubeCorners(float half)
    {
        Vector3[] corners = new Vector3[8];
        int index = 0;
        for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
        for (int z = -1; z <= 1; z += 2)
        {
            corners[index++] = new Vector3(x * half, y * half, z * half);
        }

        return corners;
    }

    /// <summary>Per-component closeness, since a vector has no single tolerance of its own.</summary>
    private static void ShouldBeNear(Vector3 actual, Vector3 expected, float tolerance)
    {
        actual.X.Should().BeApproximately(expected.X, tolerance);
        actual.Y.Should().BeApproximately(expected.Y, tolerance);
        actual.Z.Should().BeApproximately(expected.Z, tolerance);
    }

    private static Vector3[] GreenAlbedo(Mesh mesh) =>
        [.. mesh.Indices.Select(_ => new Vector3(0.2f, 0.8f, 0.2f))];

    /// <summary>A spread of unit normals for the direction-independent assertions.</summary>
    private static IEnumerable<Vector3> Directions()
    {
        for (int i = 0; i < 64; i++)
        {
            yield return LightProbeBaker.FibonacciDirection(i, 64);
        }
    }
}
