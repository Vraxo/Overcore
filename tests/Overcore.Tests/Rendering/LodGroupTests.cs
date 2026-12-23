using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// LOD selection (increment 2 of docs/render-pipeline.md): the pure threshold ladder — boundary inclusive, below
/// every threshold the coarsest level — and the builder's claim: an enabled group's renderers submit only through
/// the group, one level per frame, picked by screen height. Geometry is chosen with wide margins around the
/// thresholds; the exact-boundary case is pinned on the pure selector, where the inputs are the numbers themselves.
/// The GPU draw of a selected level is the part no test here proves — the level renderer's mesh and material are
/// ordinary, and increment 1's executors already draw them.
/// </summary>
public class LodGroupTests
{
    private static Material White() => new(null, "White");

    private static MeshRenderer DummyRenderer() =>
        new() { Mesh = Mesh.CreateCube(), MeshName = string.Empty, Material = White() };

    private static LODLevel[] Levels(params float[] thresholds) =>
        thresholds.Select(threshold => new LODLevel(threshold, DummyRenderer())).ToArray();

    // ---------------------------------------------------------------- the pure ladder

    [Fact]
    public void SelectionStepsAtThresholdsBoundaryInclusive()
    {
        LODLevel[] levels = Levels(0.5f, 0.25f, 0.1f);

        LODGroup.SelectLevelIndex(0.9f, levels).Should().Be(0);
        LODGroup.SelectLevelIndex(0.5f, levels).Should().Be(0, "exactly at the threshold the finer level still draws");
        LODGroup.SelectLevelIndex(0.4999f, levels).Should().Be(1);
        LODGroup.SelectLevelIndex(0.25f, levels).Should().Be(1);
        LODGroup.SelectLevelIndex(0.2499f, levels).Should().Be(2);
        LODGroup.SelectLevelIndex(0.1f, levels).Should().Be(2);
        LODGroup.SelectLevelIndex(0.05f, levels).Should().Be(2, "below every threshold the coarsest level draws");
        LODGroup.SelectLevelIndex(0f, levels).Should().Be(2);
    }

    [Fact]
    public void NoCameraHeightSelectsTheFinestLevelAndAnEmptyLadderSelectsNothing()
    {
        LODGroup.SelectLevelIndex(float.PositiveInfinity, Levels(0.5f, 0.25f)).Should().Be(0);
        LODGroup.SelectLevelIndex(0.5f, []).Should().Be(-1);
    }

    [Fact]
    public void SlotsWithoutRenderersDropOutOfTheLadder()
    {
        var group = new LODGroup
        {
            Level0Renderer = DummyRenderer(),
            Level2Renderer = DummyRenderer(),
            Level2ScreenHeight = 0.1f
        };

        group.Levels.Should().HaveCount(2);
        group.Levels[0].ScreenHeight.Should().Be(0.5f, "the authored default");
        group.Levels[1].ScreenHeight.Should().Be(0.1f);
        group.SelectLevel(0.3f).Should().Be(1);
    }

    // ---------------------------------------------------------------- the builder

    private static Camera EyeAtOrigin()
    {
        var gameObject = new GameObject("Eye");
        Camera camera = gameObject.AddComponent(new Camera());
        camera.FieldOfView = 60f;
        return camera;
    }

    /// <summary>
    /// A group at <paramref name="position"/> with one child object per level mesh, every child at the group's own
    /// transform (the authored shape: the group parents its levels). Objects come back children-first on purpose:
    /// the claim must hold whatever order the scene enumerates in.
    /// </summary>
    private static List<GameObject> GroupAt(
        string name, Vector3 position, Material material, Mesh[] levelMeshes, out MeshRenderer[] levelRenderers)
    {
        var groupObject = new GameObject(name);
        groupObject.Transform.Position = position;
        groupObject.AddComponent(new LODGroup
        {
            Level0ScreenHeight = 0.5f,
            Level1ScreenHeight = 0.25f,
            Level2ScreenHeight = 0.1f
        });

        var objects = new List<GameObject>();
        levelRenderers = new MeshRenderer[levelMeshes.Length];
        LODGroup group = groupObject.GetComponent<LODGroup>()!;
        for (int i = 0; i < levelMeshes.Length; i++)
        {
            var levelObject = new GameObject(name + ".L" + i);
            levelObject.Transform.Position = position;
            var renderer = new MeshRenderer { Mesh = levelMeshes[i], MeshName = string.Empty, Material = material };
            levelObject.AddComponent(renderer);
            levelRenderers[i] = renderer;
            objects.Add(levelObject);
        }

        group.Level0Renderer = levelRenderers[0];
        if (levelRenderers.Length > 1) group.Level1Renderer = levelRenderers[1];
        if (levelRenderers.Length > 2) group.Level2Renderer = levelRenderers[2];

        objects.Add(groupObject);
        return objects;
    }

    // A unit cube's world radius is √3/2 ≈ 0.866; at FOV 60° (tan 30° ≈ 0.577) the relative height is 1.5/depth:
    // depth 2 → 0.75 (level 0), depth 4 → 0.375 (level 1), depth 20 → 0.075 (level 2, below every threshold).

    [Fact]
    public void ThreeGroupsAtThreeDepthsStepThroughThreeLevels()
    {
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        Material material = White();
        Mesh[] nearMeshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        Mesh[] midMeshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        Mesh[] farMeshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];

        List<GameObject> objects =
        [
            .. GroupAt("Near", new Vector3(0f, 0f, -2f), material, nearMeshes, out MeshRenderer[] nearLevels),
            .. GroupAt("Mid", new Vector3(0f, 0f, -4f), material, midMeshes, out MeshRenderer[] midLevels),
            .. GroupAt("Far", new Vector3(0f, 0f, -20f), material, farMeshes, out MeshRenderer[] farLevels)
        ];

        RenderList list = RenderList.BuildOpaqueStatic(objects, culler);

        list.TotalInstances.Should().Be(3, "nine level renderers, claimed by three groups — one submission each");
        List<RenderInstance> instances = list.Runs.SelectMany(run => run.Instances).ToList();

        RenderInstance near = instances.Single(instance => instance.Renderer == nearLevels[0]);
        near.LodLevel.Should().Be(0);
        near.ScreenHeight.Should().BeApproximately(0.75f, 0.01f);

        RenderInstance mid = instances.Single(instance => instance.Renderer == midLevels[1]);
        mid.LodLevel.Should().Be(1);
        mid.ScreenHeight.Should().BeApproximately(0.375f, 0.01f);

        RenderInstance far = instances.Single(instance => instance.Renderer == farLevels[2]);
        far.LodLevel.Should().Be(2);
        far.ScreenHeight.Should().BeApproximately(0.075f, 0.01f);

        instances.Should().OnlyContain(instance => instance.LodLevel >= 0,
            "claimed levels never submit through the ordinary path");
    }

    [Fact]
    public void WithoutACameraTheFinestLevelDrawsAtInfiniteScreenHeight()
    {
        Material material = White();
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        List<GameObject> objects = GroupAt("Far", new Vector3(0f, 0f, -20f), material, meshes, out MeshRenderer[] levels);

        RenderList list = RenderList.BuildOpaqueStatic(objects, ViewCuller.Everything);

        list.TotalInstances.Should().Be(1);
        RenderInstance instance = list.Runs[0].Instances[0];
        instance.Renderer.Should().BeSameAs(levels[0]);
        instance.LodLevel.Should().Be(0);
        float.IsPositiveInfinity(instance.ScreenHeight).Should().BeTrue();
    }

    [Fact]
    public void AnInvalidFinestLevelIsSkippedAndTheAuthoredIndexStillNamesTheDraw()
    {
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        Material material = White();
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        List<GameObject> objects = GroupAt("Near", new Vector3(0f, 0f, -2f), material, meshes, out MeshRenderer[] levels);
        levels[0].Mesh = null!;

        RenderList list = RenderList.BuildOpaqueStatic(objects, culler);

        list.TotalInstances.Should().Be(1);
        RenderInstance instance = list.Runs[0].Instances[0];
        instance.Renderer.Should().BeSameAs(levels[1], "level 0 excluded itself before selection");
        instance.LodLevel.Should().Be(1, "the authored index, not the index among the valid");
    }

    [Fact]
    public void ADisabledGroupReleasesItsClaimAndEveryRendererSubmitsOrdinarily()
    {
        Material material = White();
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        List<GameObject> objects = GroupAt("Off", Vector3.Zero, material, meshes, out _);
        objects[^1].GetComponent<LODGroup>()!.Enabled = false;

        RenderList list = RenderList.BuildOpaqueStatic(objects, ViewCuller.Everything);

        list.TotalInstances.Should().Be(3);
        list.Runs.SelectMany(run => run.Instances).Should().OnlyContain(instance => instance.LodLevel == -1);
    }

    [Fact]
    public void TwoGroupsSelectingTheSameLevelMeshAndMaterialInstanceTogether()
    {
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        Material material = White();
        Mesh[] sharedMeshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];

        List<GameObject> objects =
        [
            .. GroupAt("A", new Vector3(-1f, 0f, -2f), material, sharedMeshes, out _),
            .. GroupAt("B", new Vector3(1f, 0f, -2f), material, sharedMeshes, out _)
        ];

        RenderList list = RenderList.BuildOpaqueStatic(objects, culler);

        list.Runs.Should().HaveCount(1);
        list.Runs[0].IsInstanced.Should().BeTrue();
        list.Runs[0].Instances.Should().OnlyContain(instance => instance.LodLevel == 0);
    }
}
