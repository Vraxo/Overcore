using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Increment 7 of docs/render-pipeline.md (§4.7): the coarse CPU occlusion grid and its integration with
/// the render-list builder. The grid's contract is conservatism — hidden bounds cull, everything else
/// (partly covered, behind, containing the eye, barely farther) never does — and the builder test pins the
/// increment's gate in miniature: with a grid, the far side of the POI submits nothing from behind the
/// near building; without one, everything frustum-culling kept still submits.
/// </summary>
public class OcclusionGridTests
{
    // Eye at the origin looking down -Z, 90° tangents of 1: projection-space arithmetic stays readable.
    private static OcclusionGrid Grid() => new(Matrix4x4.Identity, 1f, 1f);

    private static BoundingBox Box(float x0, float y0, float z0, float x1, float y1, float z1) =>
        new() { Min = new Vector3(x0, y0, z0), Max = new Vector3(x1, y1, z1) };

    private static Material White() => new(null, "White");

    private static GameObject Building(string name, Vector3 position, float scale, Mesh mesh, Material material)
    {
        var gameObject = new GameObject(name);
        gameObject.Transform.Position = position;
        gameObject.Transform.Scale = new Vector3(scale);
        gameObject.AddComponent(new MeshRenderer { Mesh = mesh, MeshName = string.Empty, Material = material });
        return gameObject;
    }

    private static Camera EyeAtOrigin(out GameObject eyeObject)
    {
        eyeObject = new GameObject("Eye");
        return eyeObject.AddComponent(new Camera());
    }

    // ---------------------------------------------------------------- the grid

    [Fact]
    public void NothingStamped_NothingOccluded()
    {
        Grid().IsOccluded(Box(-1f, -1f, -10f, 1f, 1f, -8f)).Should().BeFalse();
    }

    [Fact]
    public void NearerBounds_OccludeFartherBoundsBehindThem()
    {
        OcclusionGrid grid = Grid();
        BoundingBox near = Box(-3f, -3f, -9f, 3f, 3f, -7f);
        BoundingBox far = Box(-1f, -1f, -20f, 1f, 1f, -18f);

        grid.Stamp(near);

        grid.IsOccluded(far).Should().BeTrue();
    }

    [Fact]
    public void TheOccluderItself_IsNeverOccludedByItsOwnStamp()
    {
        OcclusionGrid grid = Grid();
        BoundingBox near = Box(-2f, -2f, -10f, 2f, 2f, -8f);

        grid.Stamp(near);

        grid.IsOccluded(near).Should().BeFalse();
    }

    [Fact]
    public void SideBySideBounds_DoNotOcclude()
    {
        OcclusionGrid grid = Grid();
        grid.Stamp(Box(-4f, -2f, -10f, -1f, 2f, -8f));

        grid.IsOccluded(Box(1f, -1f, -20f, 4f, 1f, -18f)).Should().BeFalse();
    }

    [Fact]
    public void PartlyCoveredBounds_StayVisible()
    {
        OcclusionGrid grid = Grid();
        // Covers only the left half of the far bounds' footprint.
        grid.Stamp(Box(-4f, -2f, -10f, 0f, 2f, -8f));

        grid.IsOccluded(Box(-1f, -1f, -20f, 1f, 1f, -18f)).Should().BeFalse();
    }

    [Fact]
    public void BoundsContainingTheEye_NeitherStampNorOcclude()
    {
        OcclusionGrid grid = Grid();
        BoundingBox aroundEye = Box(-1f, -1f, -1f, 1f, 1f, 1f);

        grid.Stamp(aroundEye);
        grid.IsOccluded(Box(-1f, -1f, -20f, 1f, 1f, -18f)).Should().BeFalse("an occluder containing the eye stamps nothing");

        grid.Stamp(Box(-5f, -5f, -9f, 5f, 5f, -7f));
        grid.IsOccluded(aroundEye).Should().BeFalse("bounds containing the eye are never judged occluded");
    }

    [Fact]
    public void BoundsBehindTheEye_AreNeverOccludedAndNeverStamp()
    {
        OcclusionGrid grid = Grid();
        grid.Stamp(Box(-5f, -5f, 6f, 5f, 5f, 9f));

        grid.IsOccluded(Box(-2f, -2f, -20f, 2f, 2f, -18f)).Should().BeFalse("a stamp from behind the eye covers no cell");
        grid.IsOccluded(Box(-1f, -1f, 5f, 1f, 1f, 8f)).Should().BeFalse();
    }

    [Fact]
    public void Margin_KeepsBarelyNearerOccludersFromCulling()
    {
        BoundingBox target = Box(-0.5f, -0.5f, -10.5f, 0.5f, 0.5f, -10f);

        // Front face 0.5 m ahead of the target's closest point. Stamps sample corner-ray entry
        // distances (up to ~9.73 m at the footprint's edge cells), so the same stamp clears the
        // zero-margin threshold (10 m) but not the default margin's (9.5 m).
        OcclusionGrid barelyNear = Grid();
        barelyNear.Stamp(Box(-2f, -2f, -9.9f, 2f, 2f, -9.5f));
        barelyNear.IsOccluded(target).Should().BeFalse("the default margin protects it");
        barelyNear.IsOccluded(target, margin: 0f).Should().BeTrue("without the margin the same stamp does cull");

        // Front face a full metre ahead: outside the margin, culled.
        OcclusionGrid clearlyNear = Grid();
        clearlyNear.Stamp(Box(-2f, -2f, -9.6f, 2f, 2f, -9f));
        clearlyNear.IsOccluded(target).Should().BeTrue();
    }

    [Fact]
    public void FromCamera_BuildsTheGridAroundTheCamerasEye()
    {
        Camera camera = EyeAtOrigin(out _);
        camera.FieldOfView = 90f;

        OcclusionGrid grid = OcclusionGrid.FromCamera(camera, aspect: 1f);

        grid.Eye.Should().Be(Vector3.Zero);
        grid.Stamp(Box(-2f, -2f, -10f, 2f, 2f, -8f));
        grid.IsOccluded(Box(-1f, -1f, -20f, 1f, 1f, -18f)).Should().BeTrue();
    }

    [Fact]
    public void ANewCamera_DoesNotOptIntoOcclusionCulling()
    {
        new Camera().OcclusionCulling.Should().BeFalse();
    }

    // ---------------------------------------------------------------- the builder (the gate, in miniature)

    [Fact]
    public void Builder_WithoutAGrid_SubmitsEverythingFrustumCullingKept()
    {
        Mesh mesh = Mesh.CreateCube();
        Material material = White();
        GameObject near = Building("Near", new Vector3(0f, 0f, -10f), 4f, mesh, material);
        GameObject far = Building("Far", new Vector3(0f, 0f, -24f), 2f, mesh, material);
        Camera camera = EyeAtOrigin(out _);

        RenderList list = RenderList.BuildOpaqueStatic([near, far], ViewCuller.FromCamera(camera, 1f));

        list.TotalInstances.Should().Be(2);
    }

    [Fact]
    public void Builder_WithAGrid_SubmitsOnlyTheNearBuilding()
    {
        Mesh mesh = Mesh.CreateCube();
        Material material = White();
        GameObject near = Building("Near", new Vector3(0f, 0f, -10f), 4f, mesh, material);
        GameObject far = Building("Far", new Vector3(0f, 0f, -24f), 2f, mesh, material);
        Camera camera = EyeAtOrigin(out _);
        OcclusionGrid grid = OcclusionGrid.FromCamera(camera, 1f);

        RenderList list = RenderList.BuildOpaqueStatic([near, far], ViewCuller.FromCamera(camera, 1f), occlusion: grid);

        list.TotalInstances.Should().Be(1, "the far building is fully behind the near one");
        list.Runs[0].Instances[0].WorldCenter.Z.Should().BeApproximately(-10f, 0.01f);
    }

    [Fact]
    public void Builder_WithAGrid_KeepsSideBySideBuildings()
    {
        Mesh mesh = Mesh.CreateCube();
        Material material = White();
        GameObject near = Building("Near", new Vector3(0f, 0f, -10f), 4f, mesh, material);
        GameObject far = Building("Far", new Vector3(9f, 0f, -24f), 2f, mesh, material);
        Camera camera = EyeAtOrigin(out _);
        OcclusionGrid grid = OcclusionGrid.FromCamera(camera, 1f);

        RenderList list = RenderList.BuildOpaqueStatic([near, far], ViewCuller.FromCamera(camera, 1f), occlusion: grid);

        list.TotalInstances.Should().Be(2);
    }
}
