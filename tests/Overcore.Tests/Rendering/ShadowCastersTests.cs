using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Which objects the depth pass draws, and from which side of their faces. Every rule here is one that looks obviously
/// right inside a draw loop and is wrong in one of six ways, so each is pinned without a GPU.
/// </summary>
public class ShadowCastersTests
{
    private static GameObject Renderer(string name = "caster", ShadowCastingMode mode = ShadowCastingMode.On)
    {
        GameObject gameObject = new(name);

        // Vertex is a struct of positional fields, so it is built through its constructor rather than an initializer.
        Mesh mesh = new(
            [
                new Vertex(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, default, default)
            ],
            [0u, 1u, 2u]);

        gameObject.AddComponent(new MeshRenderer
        {
            Mesh = mesh,
            MeshName = "triangle",
            CastShadows = mode
        });

        return gameObject;
    }

    // ---------------------------------------------------------------- what casts

    [Fact]
    public void AnOrdinaryRendererCastsAndIsVisible()
    {
        ShadowCasters.RoleOf(Renderer()).Should().Be(CasterRole.CasterAndVisible);
    }

    [Fact]
    public void FullyBlendedMaterialsCastNoShadow()
    {
        GameObject gameObject = Renderer();
        gameObject.GetComponent<MeshRenderer>()!.Material = new Material(null, "White")
        {
            AlphaMode = MaterialAlphaMode.Blend
        };

        ShadowCasters.IsCaster(gameObject).Should().BeFalse();
        ShadowCasters.RoleOf(gameObject).Should().Be(CasterRole.NotACaster);
    }

    [Fact]
    public void ARendererWithOpaqueAndBlendedSlotsStillCastsItsOpaqueSlots()
    {
        GameObject gameObject = Renderer();
        MeshRenderer renderer = gameObject.GetComponent<MeshRenderer>()!;
        renderer.Mesh = new Mesh(
            [
                new Vertex(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, default, default),
                new Vertex(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, default, default)
            ],
            [0u, 1u, 2u, 3u, 4u, 5u],
            [new MeshSubmesh(0, 3, 0), new MeshSubmesh(3, 3, 1)]);
        renderer.Material = new Material(null, "White") { AlphaMode = MaterialAlphaMode.Blend };
        renderer.Materials =
        [
            renderer.Material,
            new Material(null, "White") { AlphaMode = MaterialAlphaMode.Opaque }
        ];

        ShadowCasters.IsCaster(gameObject).Should().BeTrue();
    }

    [Fact]
    public void ADisabledRendererCastsNothing()
    {
        GameObject gameObject = Renderer();
        gameObject.GetComponent<MeshRenderer>()!.Enabled = false;

        ShadowCasters.IsCaster(gameObject).Should().BeFalse();
    }

    [Fact]
    public void AnObjectWithNoRendererCastsNothing()
    {
        ShadowCasters.IsCaster(new GameObject("empty")).Should().BeFalse();
    }

    [Fact]
    public void OffCastsNothingAndStaysVisible()
    {
        GameObject gameObject = Renderer(mode: ShadowCastingMode.Off);

        ShadowCasters.IsCaster(gameObject).Should().BeFalse();
        ShadowCasters.IsVisible(gameObject).Should().BeTrue();
    }

    [Fact]
    public void ShadowsOnlyCastsWithoutBeingDrawn()
    {
        // The mode's entire purpose: an object that occludes but is not itself seen. Getting this backwards is a
        // ghost object in the colour pass with no shadow under it.
        GameObject gameObject = Renderer(mode: ShadowCastingMode.ShadowsOnly);

        ShadowCasters.IsCaster(gameObject).Should().BeTrue();
        ShadowCasters.IsVisible(gameObject).Should().BeFalse();
        ShadowCasters.RoleOf(gameObject).Should().Be(CasterRole.Caster);
    }

    [Fact]
    public void ShadowsOnlySuppressesColorEvenWhenBlendedMaterialsDoNotCast()
    {
        GameObject gameObject = Renderer(mode: ShadowCastingMode.ShadowsOnly);
        gameObject.GetComponent<MeshRenderer>()!.Material = new Material(null, "White")
        {
            AlphaMode = MaterialAlphaMode.Blend
        };

        ShadowCasters.IsCaster(gameObject).Should().BeFalse();
        ShadowCasters.IsVisible(gameObject).Should().BeFalse();
    }

    [Fact]
    public void TheSkyboxIsNeverACaster()
    {
        // The sky is a source of light, not an occluder. A depth map holding the sky is a depth map in which nothing
        // outside the sky's silhouette exists — and a scene drawn entirely in shade.
        GameObject gameObject = Renderer("sky");
        gameObject.AddComponent(new Skybox(new FakeTexture(), "sky"));

        ShadowCasters.IsCaster(gameObject).Should().BeFalse();
        ShadowCasters.RoleOf(gameObject).Should().Be(CasterRole.NotACaster);
    }

    /// <summary>A texture with no backend, which is all the caster rules ever ask of one.</summary>
    private sealed class FakeTexture : ITexture
    {
        public object GetBackendHandle() => new object();

        public void Dispose() { }
    }

    // ---------------------------------------------------------------- the hierarchy

    [Fact]
    public void AChildOfAnInactiveObjectCastsNothing()
    {
        // SetActive is not inherited into a child's own flag: the child's ActiveSelf stays true while nothing on it
        // is drawn. A pass that checks ActiveSelf is a pass that draws shadows for a hidden subtree.
        GameObject parent = Renderer("parent");
        GameObject child = Renderer("child");
        child.Transform.Parent = parent.Transform;
        parent.SetActive(false);

        child.ActiveSelf.Should().BeTrue();
        child.ActiveInHierarchy.Should().BeFalse();
        ShadowCasters.IsCaster(child).Should().BeFalse();
    }

    [Fact]
    public void ReactivatingTheParentBringsTheChildsShadowBack()
    {
        GameObject parent = Renderer("parent");
        GameObject child = Renderer("child");
        child.Transform.Parent = parent.Transform;

        parent.SetActive(false);
        ShadowCasters.IsCaster(child).Should().BeFalse();

        parent.SetActive(true);
        ShadowCasters.IsCaster(child).Should().BeTrue();
    }

    // ---------------------------------------------------------------- which faces

    [Fact]
    public void AnOrdinaryCasterCullsItsFrontFaces()
    {
        // Front-face culling moves the recorded depth behind the surface, which is the change that buys the receiver
        // the most freedom in its bias.
        ShadowCasters.CullsFrontFaces(Renderer()).Should().BeTrue();
    }

    [Fact]
    public void ATwoSidedCasterCullsNothing()
    {
        // A foliage card has no back face to cull to, and culling one removes the shadow entirely from one side.
        ShadowCasters.CullsFrontFaces(Renderer(mode: ShadowCastingMode.TwoSided)).Should().BeFalse();
    }

    // ---------------------------------------------------------------- the list

    [Fact]
    public void CollectKeepsSceneOrderAndDropsTheNonCasters()
    {
        GameObject first = Renderer("first");
        GameObject second = Renderer("second", ShadowCastingMode.ShadowsOnly);
        GameObject hidden = Renderer("off", ShadowCastingMode.Off);

        List<GameObject> casters = [.. ShadowCasters.Collect([first, hidden, second])];

        casters.Should().Equal(first, second);
    }

    [Fact]
    public void ALightCastsNoShadowFromALayerItsMaskDoesNotList()
    {
        // Unity's rule, and the one that makes "the sun on the world only" mean something: the mask decides what the
        // light SEES, so a layer it does not see casts nothing into its depth map — while the colour pass still draws
        // the object, lit by whatever else reaches it.
        GameObject gameObject = Renderer("player");
        gameObject.Layer = Layers.Default;
        GameObject lightObject = new("sun");
        Light allLayers = lightObject.AddComponent(new Light { Type = LightType.Directional });

        ShadowCasters.IsVisibleToLight(gameObject, allLayers).Should().BeTrue();

        allLayers.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Water));
        ShadowCasters.IsVisibleToLight(gameObject, allLayers).Should().BeFalse();

        // No light is no mask: the question "does this light see it" asked about no light keeps the caster, so a
        // frame built without a directional light (local lights only) does not lose every caster to a null check.
        ShadowCasters.IsVisibleToLight(gameObject, null).Should().BeTrue();
    }

    [Fact]
    public void ACullerOnTheFrameDropsCastersTheCameraCannotSee()
    {
        // The bug this exists for: the colour pass honours the camera's mask and the depth pass never learns about it,
        // so a hidden layer's shadow is left on the floor — visible to nobody, cast by nothing.
        GameObject cameraObject = new("camera");
        Camera camera = cameraObject.AddComponent(new Camera());

        // The mask is what makes layer 5 invisible; a default camera draws all 32 layers, and this test would pass
        // vacuously (or fail confusingly) if it forgot to set one.
        camera.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Default));
        GameObject lightObject = new("sun");
        lightObject.AddComponent(new Light { Type = LightType.Directional, Shadows = ShadowType.Hard });

        ViewCuller culler = ViewCuller.FromCamera(camera, 16f / 9f);
        ShadowFrame frame = ShadowFrame.Build([cameraObject, lightObject], camera, 16f / 9f, viewCuller: culler);

        GameObject visible = Renderer("visible");
        visible.Transform.Position = new System.Numerics.Vector3(0f, 0f, -3f);
        GameObject hidden = Renderer("hidden");
        hidden.Layer = Layers.UI;
        hidden.Transform.Position = new System.Numerics.Vector3(0f, 0f, -3f);

        frame.Culler.Should().BeSameAs(culler);

        ShadowCasters.IsVisibleToCascade(visible, 0, frame, frame.Culler).Should().BeTrue();
        ShadowCasters.IsVisibleToCascade(hidden, 0, frame, frame.Culler).Should().BeFalse("the camera does not draw layer 5");

        // Without the culler the same caster is kept, which is what makes the parameter a strict addition.
        ShadowCasters.IsVisibleToCascade(hidden, 0, frame, culler: null).Should().BeTrue();
    }

    [Fact]
    public void ACasterNearerThanASliceIsStillDrawnForTheShadowItDropsIntoIt()
    {
        // Camera and sun both look straight down from 12 up. The floor is in the second cascade and a box above it is
        // only in the first, but the box's shadow falls on that floor.
        System.Numerics.Quaternion down = System.Numerics.Quaternion.CreateFromAxisAngle(
            System.Numerics.Vector3.UnitX,
            -MathF.PI / 2f);
        GameObject cameraObject = new("camera");
        cameraObject.Transform.Position = new System.Numerics.Vector3(0f, 12f, 0f);
        cameraObject.Transform.Rotation = down;
        Camera camera = cameraObject.AddComponent(new Camera());
        GameObject lightObject = new("sun");
        lightObject.Transform.Rotation = down;
        lightObject.AddComponent(new Light { Type = LightType.Directional, Shadows = ShadowType.Hard });
        ShadowFrame frame = ShadowFrame.Build([cameraObject, lightObject], camera, 16f / 9f);
        GameObject box = Renderer("box");

        box.Transform.Position = new System.Numerics.Vector3(0f, 3f, 0f);
        ShadowCasters.IsVisibleToCascade(box, 1, frame).Should().BeTrue();

        box.Transform.Position = new System.Numerics.Vector3(0f, -25f, 0f);
        ShadowCasters.IsVisibleToCascade(box, 1, frame).Should().BeFalse("it is under everything the slice holds");
    }

    [Fact]
    public void CascadeCullingKeepsOverlappingBoundsAndRejectsDistantBounds()
    {
        GameObject cameraObject = new("camera");
        Camera camera = cameraObject.AddComponent(new Camera());
        GameObject lightObject = new("sun");
        lightObject.AddComponent(new Light { Type = LightType.Directional, Shadows = ShadowType.Hard });
        ShadowFrame frame = ShadowFrame.Build([cameraObject, lightObject], camera, 16f / 9f);

        GameObject visible = Renderer("visible");
        visible.Transform.Position = new System.Numerics.Vector3(0f, 0f, -3f);
        GameObject outside = Renderer("outside");
        outside.Transform.Position = new System.Numerics.Vector3(1000f, 0f, -3f);

        ShadowCasters.IsVisibleToCascade(visible, 0, frame).Should().BeTrue();
        ShadowCasters.IsVisibleToCascade(outside, 0, frame).Should().BeFalse();
        ShadowCasters.IsVisibleToCascade(outside, -1, frame).Should().BeTrue();
    }

    [Fact]
    public void CollectOfNothingIsNothing()
    {
        ShadowCasters.Collect(null).Should().BeEmpty();
        ShadowCasters.Collect([]).Should().BeEmpty();
    }
}
