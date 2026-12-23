using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The shadow caster subset (increment 4/§4.8 of docs/render-pipeline.md): exactly the objects the depth passes
/// draw, decided by the render list builder both backends share — caster role, the camera's layer policy, and
/// one LOD level per group. The frustum deliberately does not apply (an off-screen caster still shadows into
/// the slice; the per-cascade fit the depth passes keep is what bounds it). Pure arithmetic over the scene, so
/// asserted exactly; the GPU depth draw is the boundary no test here proves.
/// </summary>
public class ShadowCasterListTests
{
    private static Material White() => new(null, "White");

    private static GameObject CasterAt(
        string name,
        Vector3 position,
        Material material,
        ShadowCastingMode mode = ShadowCastingMode.On,
        out MeshRenderer renderer)
    {
        var gameObject = new GameObject(name);
        gameObject.Transform.Position = position;
        renderer = new MeshRenderer
        {
            Mesh = Mesh.CreateCube(),
            MeshName = string.Empty,
            Material = material,
            CastShadows = mode
        };
        gameObject.AddComponent(renderer);
        return gameObject;
    }

    /// <summary>A texture with no backend, for the skybox exclusion.</summary>
    private sealed class FakeTexture : ITexture
    {
        public object GetBackendHandle() => new object();
        public void Dispose() { }
    }

    private static Camera EyeAtOrigin()
    {
        var gameObject = new GameObject("Eye");
        Camera camera = gameObject.AddComponent(new Camera());
        camera.FieldOfView = 60f;
        return camera;
    }

    /// <summary>
    /// A group at <paramref name="position"/> with one child object per level mesh, children-first on purpose:
    /// the claim must hold whatever order the scene enumerates in (the LodGroupTests shape).
    /// </summary>
    private static List<GameObject> GroupAt(
        string name,
        Vector3 position,
        Material material,
        Mesh[] levelMeshes,
        out MeshRenderer[] levelRenderers,
        ShadowCastingMode[]? modes = null)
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
            var renderer = new MeshRenderer
            {
                Mesh = levelMeshes[i],
                MeshName = string.Empty,
                Material = material,
                CastShadows = modes is null ? ShadowCastingMode.On : modes[i]
            };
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

    [Fact]
    public void SubsetKeepsCastersAndDropsNonCastersInSceneOrder()
    {
        Material white = White();
        GameObject on = CasterAt("On", Vector3.Zero, white);
        GameObject shadowsOnly = CasterAt("ShadowsOnly", Vector3.Zero, white, ShadowCastingMode.ShadowsOnly);
        GameObject off = CasterAt("Off", Vector3.Zero, white, ShadowCastingMode.Off);
        GameObject disabled = CasterAt("Disabled", Vector3.Zero, white, out MeshRenderer disabledRenderer);
        disabledRenderer.Enabled = false;
        GameObject blended = CasterAt("Blended", Vector3.Zero,
            new Material(null, "White") { AlphaMode = MaterialAlphaMode.Blend });
        GameObject sky = CasterAt("Sky", Vector3.Zero, white);
        sky.AddComponent(new Skybox(new FakeTexture(), "sky"));

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters(
            [on, off, shadowsOnly, disabled, blended, sky], ViewCuller.Everything);

        casters.Select(caster => caster.GameObject.Name).Should().Equal("On", "ShadowsOnly");
        casters.Should().OnlyContain(caster => caster.LodLevel == -1, "none of these came through a group");
    }

    [Fact]
    public void CameraLayerPolicyDropsCastersTheCameraCannotDraw()
    {
        Camera camera = EyeAtOrigin();
        camera.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Default));
        ViewCuller culler = ViewCuller.FromCamera(camera, 1f);

        GameObject visible = CasterAt("Visible", new Vector3(0f, 0f, -3f), White());
        GameObject hidden = CasterAt("Hidden", new Vector3(0f, 0f, -3f), White());
        hidden.Layer = Layers.UI;

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters([visible, hidden], culler);

        casters.Should().ContainSingle().Which.GameObject.Should().BeSameAs(visible,
            "a layer the camera does not draw casts no shadow — the hidden-layer shadow bug, closed at the builder");
    }

    [Fact]
    public void OffScreenCasterStillCastsWhileTheColourListCullsIt()
    {
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        // Behind the eye: the colour frustum rejects it outright, but it stands toward the light side of the
        // slice and can shadow what the camera sees — the cascade fit, not the frustum, is its bound.
        GameObject behind = CasterAt("Behind", new Vector3(0f, 0f, 10f), White());

        RenderList colour = RenderList.BuildOpaqueStatic([behind], culler);
        colour.TotalInstances.Should().Be(0);

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters([behind], culler);
        casters.Should().ContainSingle().Which.GameObject.Should().BeSameAs(behind);
    }

    [Fact]
    public void SkinnedCasterIsInTheSubsetTheColourListExcludes()
    {
        var skeleton = new Skeleton();
        skeleton.AddBone(new GameObject("Bone"), Matrix4x4.Identity);
        GameObject skinned = CasterAt("Skinned", Vector3.Zero, White());
        skinned.AddComponent(new SkinnedMesh(skeleton));

        RenderList colour = RenderList.BuildOpaqueStatic([skinned], ViewCuller.Everything);
        colour.TotalInstances.Should().Be(0, "skinned meshes draw through the skinning stage, not this list");

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters([skinned], ViewCuller.Everything);
        casters.Should().ContainSingle().Which.GameObject.Should().BeSameAs(skinned,
            "the depth passes draw skinned casters through their own program, as they always have");
    }

    // A unit cube's world radius is √3/2 ≈ 0.866; at FOV 60° (tan 30° ≈ 0.577) the relative height is 1.5/depth:
    // depth 2 → 0.75 (level 0), depth 4 → 0.375 (level 1), depth 20 → 0.075 (level 2, below every threshold).

    [Fact]
    public void LodGroupsCastExactlyOneLevelPickedByScreenHeight()
    {
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        Material material = White();
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];

        List<GameObject> objects =
        [
            .. GroupAt("Near", new Vector3(0f, 0f, -2f), material, meshes, out MeshRenderer[] nearLevels),
            .. GroupAt("Mid", new Vector3(0f, 0f, -4f), material, meshes, out MeshRenderer[] midLevels),
            .. GroupAt("Far", new Vector3(0f, 0f, -20f), material, meshes, out MeshRenderer[] farLevels)
        ];

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters(objects, culler);

        casters.Should().HaveCount(3, "nine level renderers, claimed by three groups — one caster each");
        casters.Single(caster => caster.Renderer == nearLevels[0]).LodLevel.Should().Be(0);
        casters.Single(caster => caster.Renderer == nearLevels[0]).ScreenHeight
            .Should().BeApproximately(0.75f, 0.01f);
        casters.Single(caster => caster.Renderer == midLevels[1]).LodLevel.Should().Be(1);
        casters.Single(caster => caster.Renderer == farLevels[2]).LodLevel.Should().Be(2);
        casters.Should().OnlyContain(caster => caster.LodLevel >= 0,
            "claimed levels never cast through the ordinary path");
    }

    [Fact]
    public void ACasterInvalidFinestLevelIsSkippedAndTheAuthoredIndexStillNamesTheDraw()
    {
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        List<GameObject> objects = GroupAt("Near", new Vector3(0f, 0f, -2f), White(), meshes,
            out MeshRenderer[] levels, modes: [ShadowCastingMode.Off, ShadowCastingMode.On, ShadowCastingMode.On]);

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters(objects, culler);

        casters.Should().ContainSingle();
        casters[0].Renderer.Should().BeSameAs(levels[1], "level 0 casts nothing, so it left selection before the pick");
        casters[0].LodLevel.Should().Be(1, "the authored index, not the index among the valid");
    }

    [Fact]
    public void ADisabledGroupReleasesItsClaimAndEveryLevelCastsOrdinarily()
    {
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        List<GameObject> objects = GroupAt("Off", Vector3.Zero, White(), meshes, out _);
        objects[^1].GetComponent<LODGroup>()!.Enabled = false;

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters(objects, ViewCuller.Everything);

        casters.Should().HaveCount(3);
        casters.Should().OnlyContain(caster => caster.LodLevel == -1);
    }

    [Fact]
    public void ShadowsOnlyLevelCastsWhileTheNextLevelDrawsInColour()
    {
        // Each list picks over its own valid levels: ShadowsOnly is invisible to colour (so colour draws the
        // next level) and is exactly what a caster is (so the shadow casts it). One level each, never both.
        ViewCuller culler = ViewCuller.FromCamera(EyeAtOrigin(), 1f);
        Mesh[] meshes = [Mesh.CreateCube(), Mesh.CreateCube(), Mesh.CreateCube()];
        List<GameObject> objects = GroupAt("Near", new Vector3(0f, 0f, -2f), White(), meshes,
            out MeshRenderer[] levels,
            modes: [ShadowCastingMode.ShadowsOnly, ShadowCastingMode.On, ShadowCastingMode.On]);

        RenderList colour = RenderList.BuildOpaqueStatic(objects, culler);
        colour.TotalInstances.Should().Be(1);
        colour.Runs[0].Instances[0].Renderer.Should().BeSameAs(levels[1]);
        colour.Runs[0].Instances[0].LodLevel.Should().Be(1);

        IReadOnlyList<ShadowCasterInstance> casters = RenderList.BuildShadowCasters(objects, culler);
        casters.Should().ContainSingle();
        casters[0].Renderer.Should().BeSameAs(levels[0]);
        casters[0].LodLevel.Should().Be(0);
    }
}
