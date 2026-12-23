using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Forward+ assignment (increment 3 of docs/render-pipeline.md): pure tile arithmetic pinned exactly — the grid,
/// the candidate range that must never miss a tile the plane test accepts, depth-range gating from geometry
/// spheres, mask and budget decisions, light-table packing, and the basis derivation receivers will use. The GPU
/// loop that consumes all this is increment 3b's; nothing here proves a draw, by design (§10 draws the same line).
/// </summary>
public class ForwardPlusTests
{
    private static ForwardPlus.CameraBasis Camera() => new(
        Vector3.Zero,
        Vector3.UnitX,
        Vector3.UnitY,
        new Vector3(0f, 0f, -1f),
        MathF.Tan(MathF.PI / 6f),
        320f / 180f,
        0.1f,
        100f);

    private static ForwardPlus.TileAssignment Assign(
        ForwardPlus.CameraBasis camera,
        ForwardPlus.TileLight[] lights,
        ForwardPlus.TileGeometrySphere[] geometry,
        LayerMask cameraMask = default,
        int budget = ForwardPlus.DefaultLightBudget)
    {
        // LayerMask default is the zero mask; the tests mean "everything" unless they say otherwise.
        LayerMask mask = cameraMask.Value == 0 ? LayerMask.Everything : cameraMask;
        return ForwardPlus.Assign(camera, 320, 180, mask, lights, geometry, budget);
    }

    private static int Tile(ForwardPlus.TileAssignment assignment, int col, int row) => row * assignment.Cols + col;

    // ---------------------------------------------------------------- grid + candidate range

    [Fact]
    public void GridDimensionsRoundUpToWholeTiles()
    {
        ForwardPlus.GridDimensions(1920, 1080).Should().Be((120, 68));
        ForwardPlus.GridDimensions(320, 180).Should().Be((20, 12));
        ForwardPlus.GridDimensions(16, 16).Should().Be((1, 1));
        ForwardPlus.GridDimensions(0, 0).Should().Be((1, 1));
    }

    [Fact]
    public void CandidateRangeNeverMissesATileThePlaneTestAccepts()
    {
        ForwardPlus.CameraBasis camera = Camera();
        (int cols, int rows) = ForwardPlus.GridDimensions(320, 180);
        (Vector3 Center, float Radius)[] spheres =
        [
            (new Vector3(0f, 0f, -10f), 2f),
            (new Vector3(8f, 3f, -10f), 2f),
            (new Vector3(0f, 0f, -1f), 3f),
            (new Vector3(0f, 0f, -50f), 60f),
            (new Vector3(-20f, -8f, -15f), 4f)
        ];

        foreach ((Vector3 center, float radius) in spheres)
        {
            (int minCol, int minRow, int maxCol, int maxRow) =
                ForwardPlus.CandidateTileRange(camera, cols, rows, center, radius);

            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    if (!ForwardPlus.SphereOverlapsTile(camera, cols, rows, col, row, center, radius))
                    {
                        continue;
                    }

                    col.Should().BeGreaterThanOrEqualTo(minCol, "the candidate range is a superset of the plane test");
                    col.Should().BeLessThanOrEqualTo(maxCol);
                    row.Should().BeGreaterThanOrEqualTo(minRow);
                    row.Should().BeLessThanOrEqualTo(maxRow);
                }
            }
        }
    }

    [Fact]
    public void ASphereWhollyBehindTheEyeHasNoCandidateTiles()
    {
        ForwardPlus.CameraBasis camera = Camera();
        (int cols, int rows) = ForwardPlus.GridDimensions(320, 180);

        (int minCol, int minRow, int maxCol, int maxRow) =
            ForwardPlus.CandidateTileRange(camera, cols, rows, new Vector3(0f, 0f, 5f), 1f);

        minCol.Should().BeGreaterThan(maxCol, "empty is encoded Min > Max");
    }

    // ---------------------------------------------------------------- assignment

    [Fact]
    public void AFrontLightLandsOnTheCentreTilesAndNowhereNearTheCorners()
    {
        ForwardPlus.TileLight[] lights =
        [
            new(new Vector3(0f, 0f, -10f), 2f, 1f, LayerMask.Everything)
        ];
        ForwardPlus.TileGeometrySphere[] geometry =
        [
            new(new Vector3(0f, 0f, -10f), 4f)
        ];

        ForwardPlus.TileAssignment assignment = Assign(Camera(), lights, geometry);

        assignment.TileLights(Tile(assignment, 10, 6)).ToArray().Should().Contain(0);
        foreach ((int col, int row) in new[] { (0, 0), (19, 0), (0, 11), (19, 11) })
        {
            assignment.TileLights(Tile(assignment, col, row)).ToArray().Should().NotContain(0);
        }
    }

    [Fact]
    public void DepthRangesKeepALateralLightBehindTheGeometryOutOfTheTile()
    {
        // Geometry only at depth ~10; light A lives there, light B is on the same bearing but 15 m behind it.
        // The wedge test alone would assign both to the centre tile — the depth range is what refuses B.
        ForwardPlus.TileLight[] lights =
        [
            new(new Vector3(0f, 0f, -10f), 1f, 1f, LayerMask.Everything),
            new(new Vector3(0f, 0f, -25f), 2f, 1f, LayerMask.Everything)
        ];
        ForwardPlus.TileGeometrySphere[] geometry =
        [
            new(new Vector3(0f, 0f, -10f), 2f)
        ];

        ForwardPlus.TileAssignment assignment = Assign(Camera(), lights, geometry);

        int centre = Tile(assignment, 10, 6);
        assignment.TileDepthRanges[centre].X.Should().BeApproximately(8f, 0.01f);
        assignment.TileDepthRanges[centre].Y.Should().BeApproximately(12f, 0.01f);
        assignment.TileLights(centre).ToArray().Should().Contain(0);
        assignment.TileLights(centre).ToArray().Should().NotContain(1);

        for (int tile = 0; tile < assignment.Cols * assignment.Rows; tile++)
        {
            assignment.TileLights(tile).ToArray().Should().NotContain(1,
                "B's depth range meets no tile's geometry range anywhere");
        }
    }

    [Fact]
    public void AMaskedOutLightIsNowhereAndAMatchingMaskLetsItIn()
    {
        ForwardPlus.TileLight[] lights =
        [
            new(new Vector3(0f, 0f, -10f), 2f, 1f, (LayerMask)2)
        ];
        ForwardPlus.TileGeometrySphere[] geometry =
        [
            new(new Vector3(0f, 0f, -10f), 4f)
        ];

        ForwardPlus.TileAssignment excluded = Assign(Camera(), lights, geometry, cameraMask: (LayerMask)1);
        excluded.SurvivingLights.Should().BeEmpty();
        excluded.TotalAssignments.Should().Be(0);

        ForwardPlus.TileAssignment included = Assign(Camera(), lights, geometry, cameraMask: LayerMask.Everything);
        included.SurvivingLights.Should().Equal(0);
        included.TotalAssignments.Should().BeGreaterThan(0);
    }

    [Fact]
    public void NoGeometryMeansNoAssignmentsButSurvivorsStillReport()
    {
        ForwardPlus.TileLight[] lights =
        [
            new(new Vector3(0f, 0f, -10f), 2f, 1f, LayerMask.Everything)
        ];

        ForwardPlus.TileAssignment assignment = Assign(Camera(), lights, []);

        assignment.SurvivingLights.Should().Equal(0);
        assignment.TotalAssignments.Should().Be(0);
        assignment.TileDepthRanges[0].X.Should().Be(float.PositiveInfinity, "the empty-tile sentinel");
        assignment.TileDepthRanges[0].Y.Should().Be(float.NegativeInfinity);
    }

    // ---------------------------------------------------------------- budget

    private static ForwardPlus.TileLight[] BudgetLights() =>
    [
        new(new Vector3(0f, 0f, -10f), 0.5f, 100f, LayerMask.Everything), // 0: bright, tiny coverage
        new(new Vector3(0f, 0f, -3f), 2.9f, 0.1f, LayerMask.Everything),  // 1: covers effectively everything
        new(new Vector3(0f, 0f, -10f), 2f, 5f, LayerMask.Everything),     // 2: mid coverage, dimmer than 3
        new(new Vector3(0f, 0f, -10f), 2f, 9f, LayerMask.Everything),     // 3: mid coverage, brighter than 2
        new(new Vector3(5f, 5f, -30f), 0.5f, 1f, LayerMask.Everything)    // 4: negligible
    ];

    [Fact]
    public void BudgetKeepsCoverageFirstThenIntensityThenIndex()
    {
        ForwardPlus.CameraBasis camera = Camera();

        ForwardPlus.SelectWithinBudget(BudgetLights(), camera, 3)
            .Should().Equal(1, 2, 3);

        ForwardPlus.SelectWithinBudget(BudgetLights(), camera, 5)
            .Should().Equal(0, 1, 2, 3, 4); // at or above the candidate count everything survives
    }

    [Fact]
    public void AssignCountsWhatTheBudgetDropped()
    {
        ForwardPlus.TileGeometrySphere[] geometry =
        [
            new(new Vector3(0f, 0f, -10f), 6f)
        ];

        ForwardPlus.TileAssignment assignment = Assign(Camera(), BudgetLights(), geometry, budget: 3);

        assignment.SurvivingLights.Should().Equal(1, 2, 3);
        assignment.DroppedByBudget.Should().Be(2, "counted for the caller's log — §4.3 drops nothing silently");
    }

    // ---------------------------------------------------------------- packing

    private static Light LightAt(
        LightType type, Vector3 position, Vector3 color, float intensity, float range,
        float innerCone = 12.5f, float outerCone = 17.5f, bool contributeToLightmap = true)
    {
        var gameObject = new GameObject("Light");
        gameObject.Transform.Position = position;
        return gameObject.AddComponent(new Light
        {
            Type = type,
            Color = color,
            Intensity = intensity,
            Range = range,
            InnerConeAngle = innerCone,
            OuterConeAngle = outerCone,
            ContributeToLightmap = contributeToLightmap
        });
    }

    [Fact]
    public void PackingWritesPositionColourAndTheShadowAndTypeLanes()
    {
        Light point = LightAt(LightType.Point, new Vector3(1f, 2f, 3f), new Vector3(0.2f, 0.4f, 0.6f), 2.5f, 12f);
        Light spot = LightAt(
            LightType.Spot, new Vector3(0f, 0f, -5f), Vector3.One, 3f, 50f,
            innerCone: 30f, outerCone: 45f, contributeToLightmap: false);

        Vector4[] rows = ForwardPlus.PackLights([point, spot], [2, ForwardPlus.NoShadowSlot], encodeBakeFlags: true);

        rows.Should().HaveCount(8);
        rows[0].Should().Be(new Vector4(1f, 2f, 3f, 12f));
        rows[1].Should().Be(new Vector4(0.2f, 0.4f, 0.6f, -2.5f),
            "the bake sign convention: contributing lights pack negative intensity");
        rows[2].Should().Be(Vector4.Zero);
        rows[3].Should().Be(new Vector4(0f, 2f, 0f, 0f), "shadow slot 2, point type 0");

        rows[4].Should().Be(new Vector4(0f, 0f, -5f, 50f));
        rows[5].Should().Be(new Vector4(1f, 1f, 1f, 3f), "no bake flip when the light does not contribute");
        rows[6].X.Should().BeApproximately(0f, 1e-6f);
        rows[6].Y.Should().BeApproximately(0f, 1e-6f);
        rows[6].Z.Should().BeApproximately(-1f, 1e-6f, "identity rotation looks down -Z");
        rows[6].W.Should().BeApproximately(MathF.Cos(45f * MathF.PI / 180f), 1e-6f);
        rows[7].X.Should().BeApproximately(MathF.Cos(30f * MathF.PI / 180f), 1e-6f);
        rows[7].Y.Should().Be(ForwardPlus.NoShadowSlot);
        rows[7].Z.Should().Be(1f, "spot type lane");
    }

    [Fact]
    public void PackingRejectsADirectionalLightInsteadOfPackingItWrong()
    {
        Light directional = LightAt(LightType.Directional, Vector3.Zero, Vector3.One, 1f, 50f);

        Action pack = () => ForwardPlus.PackLights([directional], [ForwardPlus.NoShadowSlot], encodeBakeFlags: false);

        pack.Should().Throw<InvalidOperationException>();
    }

    // ---------------------------------------------------------------- basis derivation

    [Fact]
    public void BasisFromViewProjectionIsTheCameraThatBuiltTheMatrices()
    {
        var gameObject = new GameObject("Eye");
        gameObject.Transform.Position = new Vector3(1f, 2f, 3f);
        Camera camera = gameObject.AddComponent(new Camera());
        camera.FieldOfView = 60f;

        ForwardPlus.CameraBasis basis = ForwardPlus.FromViewProjection(
            camera.GetViewMatrix(), camera.GetProjectionMatrix(16f / 9f), camera.NearClipPlane, camera.FarClipPlane);

        // Component-wise: AwesomeAssertions has no Vector3 assertions, so a whole-vector Should()
        // binds to the object overload and BeApproximately does not exist there.
        basis.Eye.X.Should().BeApproximately(1f, 1e-4f);
        basis.Eye.Y.Should().BeApproximately(2f, 1e-4f);
        basis.Eye.Z.Should().BeApproximately(3f, 1e-4f);
        basis.Forward.X.Should().BeApproximately(0f, 1e-4f);
        basis.Forward.Y.Should().BeApproximately(0f, 1e-4f);
        basis.Forward.Z.Should().BeApproximately(-1f, 1e-4f);
        basis.Right.X.Should().BeApproximately(1f, 1e-4f);
        basis.Right.Y.Should().BeApproximately(0f, 1e-4f);
        basis.Right.Z.Should().BeApproximately(0f, 1e-4f);
        basis.Up.X.Should().BeApproximately(0f, 1e-4f);
        basis.Up.Y.Should().BeApproximately(1f, 1e-4f);
        basis.Up.Z.Should().BeApproximately(0f, 1e-4f);
        basis.TanHalfVerticalFov.Should().BeApproximately(MathF.Tan(MathF.PI / 6f), 1e-5f);
        basis.Aspect.Should().BeApproximately(16f / 9f, 1e-5f);
    }

    [Fact]
    public void ClipPlanesMatchTheProjectionTheyWereReadFrom()
    {
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.25f, 400f);

        (float near, float far) = ForwardPlus.ClipPlanes(projection);

        near.Should().BeApproximately(0.25f, 1e-4f);
        far.Should().BeApproximately(400f, 0.1f);
    }

    [Fact]
    public void MaxAxisScaleTakesTheWidestAxis()
    {
        ForwardPlus.MaxAxisScale(Matrix4x4.CreateScale(2f, 3f, 4f)).Should().BeApproximately(4f, 1e-6f);
    }

    [Fact]
    public void BuildTiledLightsMasksAndPacksFromRealLights()
    {
        var camera = new ForwardPlus.CameraBasis(
            Vector3.Zero, Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ, 0.5f, 1f, 0.1f, 100f);
        Light near = LampAt(new Vector3(0f, 0f, -5f));
        near.CullingMask = (LayerMask)1;
        Light maskedOut = LampAt(new Vector3(0f, 0f, -5f));
        maskedOut.CullingMask = (LayerMask)2;
        var geometry = new[] { new ForwardPlus.TileGeometrySphere(new Vector3(0f, 0f, -5f), 1f) };

        (ForwardPlus.TileAssignment assignment, Vector4[] packed) = ForwardPlus.BuildTiledLights(
            camera, 320, 240, (LayerMask)1, [near, maskedOut], geometry,
            new Overcore.Rendering.Shadows.ShadowFrame(), encodeBakeFlags: true);

        assignment.SurvivingLights.Should().BeEquivalentTo([0]);
        packed.Should().HaveCount(ForwardPlus.RowsPerLight);
        packed[0].Z.Should().BeApproximately(-5f, 1e-6f);
        packed[0].W.Should().BeApproximately(near.Range, 1e-6f);
    }

    [Fact]
    public void GeometrySpheresCarryTheInstancesWorldCentres()
    {
        var gameObject = new GameObject("Box");
        gameObject.Transform.Position = new Vector3(2f, 0f, 0f);
        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCube(),
            MeshName = string.Empty,
            Materials = [new Material(null, "White")],
        });
        RenderList list = RenderList.BuildOpaqueStatic([gameObject], ViewCuller.Everything);

        List<ForwardPlus.TileGeometrySphere> spheres = ForwardPlus.GeometrySpheres(list);

        spheres.Should().HaveCount(1);
        spheres[0].Center.X.Should().BeApproximately(2f, 1e-4f);
        spheres[0].Center.Y.Should().BeApproximately(0f, 1e-4f);
        spheres[0].Center.Z.Should().BeApproximately(0f, 1e-4f);
        spheres[0].Radius.Should().BeApproximately(MathF.Sqrt(3f) * 0.5f, 1e-4f);
    }

    private static Light LampAt(Vector3 position)
    {
        var gameObject = new GameObject("Lamp");
        gameObject.Transform.Position = position;
        return gameObject.AddComponent(new Light { Type = LightType.Point, Range = 30f, Intensity = 2f });
    }
}
