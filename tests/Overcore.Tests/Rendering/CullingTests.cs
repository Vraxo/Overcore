using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using System.Numerics;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The culling layer: the frustum's six planes, the box and sphere tests against them, and the layer policy that
/// decides what a camera draws before any of that runs.
/// </summary>
/// <remarks>
/// Everything here is arithmetic over vectors and floats, so it is asserted exactly — the draw is the only part of
/// the layer a green run does not prove, and it is not the part that gets a shape visibly wrong. The tests are
/// written to fail on the two mistakes this kind of code actually makes: a sign flip (an object behind the eye kept,
/// an object in front of it dropped) and a non-conservative test (a box the frustum cuts through rejected).
/// </remarks>
public class CullingTests
{
    private const float FieldOfView = 60f * (MathF.PI / 180f);
    private const float Aspect = 16f / 9f;

    /// <summary>A camera at the origin looking down world -Z, the engine's convention.</summary>
    private static (Camera Camera, GameObject GameObject) CameraAt(Vector3? position = null, Quaternion? rotation = null)
    {
        GameObject gameObject = new("Eye");
        gameObject.Transform.Position = position ?? Vector3.Zero;
        gameObject.Transform.Rotation = rotation ?? Quaternion.Identity;

        return (gameObject.AddComponent(new Camera()), gameObject);
    }

    private static Frustum FrustumOf(Camera camera) => Frustum.FromCamera(camera, Aspect);

    // ---------------------------------------------------------------- plane extraction

    [Fact]
    public void AFrustumHasSixPlanesAndTheyAllPointOutOfTheView()
    {
        (Camera camera, GameObject eye) = CameraAt();

        Frustum frustum = FrustumOf(camera);
        eye.Transform.Position.Should().Be(frustum.Eye);
        frustum.Forward.Should().Be(-Vector3.UnitZ);
        frustum.Up.Should().Be(Vector3.UnitY);

        frustum.Planes.Should().HaveCount(6);

        // Every plane faces out of the view, so a point in the middle of it is behind all six: every signed distance
        // is negative. A sign flip anywhere in the extraction shows up here first.
        frustum.Planes.Should().OnlyContain(plane => plane.SignedDistance(new Vector3(0f, 0f, -5f)) < 0f);

        // The eye is the one point that is NOT behind the near plane: .NET's projection maps depth 0 to the near
        // plane, and the eye sits in front of that, so exactly the near plane reports the eye as outside. Asserting
        // the eye "inside the frustum" is the plausible-sounding mistake this test exists to prevent.
        frustum.Planes.Count(plane => plane.SignedDistance(frustum.Eye) > 0f).Should().Be(1);
        frustum.Contains(frustum.Eye).Should().BeFalse("the eye is in front of its own near plane");
    }

    [Fact]
    public void TheViewIsInFrontOfTheEyeAndBehindItIsNot()
    {
        (Camera camera, _) = CameraAt();

        Frustum frustum = FrustumOf(camera);

        frustum.Contains(new Vector3(0f, 0f, -5f)).Should().BeTrue();
        frustum.Contains(new Vector3(0f, 0f, 10f)).Should().BeFalse("the camera looks down -Z, so +Z is behind it");
    }

    [Fact]
    public void APointInsideTheViewIsContainedAndOneOffToTheSideIsNot()
    {
        (Camera camera, _) = CameraAt();

        Frustum frustum = FrustumOf(camera);

        frustum.Contains(new Vector3(0f, 0f, -5f)).Should().BeTrue();
        frustum.Contains(new Vector3(1000f, 0f, -5f)).Should().BeFalse("a thousand metres to the side is outside");
    }

    [Fact]
    public void APointPastTheFarPlaneIsNotContained()
    {
        (Camera camera, _) = CameraAt();
        camera.FarClipPlane = 20f;

        Frustum frustum = FrustumOf(camera);

        frustum.Contains(new Vector3(0f, 0f, -10f)).Should().BeTrue();
        frustum.Contains(new Vector3(0f, 0f, -30f)).Should().BeFalse("past far clip");
    }

    [Fact]
    public void TheFrustumMovesWithTheCamera()
    {
        (Camera camera, GameObject gameObject) = CameraAt();
        Frustum before = FrustumOf(camera);

        gameObject.Transform.Position = new Vector3(0f, 0f, -100f);
        Frustum after = FrustumOf(camera);

        // The point that was inside is now behind the moved eye; the one 100 m further down -Z is inside it.
        after.Contains(new Vector3(0f, 0f, -105f)).Should().BeTrue();
        after.Contains(new Vector3(0f, 0f, -5f)).Should().BeFalse();
        before.Eye.Should().NotBe(after.Eye);
    }

    [Fact]
    public void ARotatedCameraSeesAlongItsOwnForwardAxis()
    {
        // The verification that matters for a moved and turned camera: "in front" is the camera's -Z in world space,
        // not the world's. This camera stands at (3, 4, 5) and looks at the origin, so the origin is 7.07 m ahead and
        // the point 0.7 m in front of that is still ahead, while the eye itself is behind its own near plane.
        Vector3 eye = new(3f, 4f, 5f);

        // The camera looks along its own -Z, so the rotation that points it at the origin is the one whose -Z axis is
        // normalize(origin - eye). RotationY(yaw) * RotationX(pitch) applied to -Z lands there; the angles are written
        // down rather than derived so a wrong sign shows up as the wrong vector instead of as a plausible one.
        Vector3 forward = Vector3.Normalize(-eye);
        Quaternion lookAtOrigin = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-forward.X, -forward.Z))
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.Asin(forward.Y));

        (Camera camera, GameObject gameObject) = CameraAt(eye, lookAtOrigin);
        Frustum frustum = FrustumOf(camera);

        gameObject.Transform.Position.Should().Be(eye);
        frustum.Eye.Should().Be(eye);
        // Component by component: the quaternion round-trip is exact to float, not to the bit, and an exact vector
        // comparison would fail on the last place of the square root.
        Vector3 expectedForward = Vector3.Normalize(-eye);
        frustum.Forward.X.Should().BeApproximately(expectedForward.X, 0.0001f);
        frustum.Forward.Y.Should().BeApproximately(expectedForward.Y, 0.0001f);
        frustum.Forward.Z.Should().BeApproximately(expectedForward.Z, 0.0001f);

        frustum.Contains(Vector3.Zero).Should().BeTrue("the camera looks at the origin");
        frustum.Contains(new Vector3(2.7f, 3.6f, 4.5f)).Should().BeTrue("0.7 m in front of the eye, still ahead");
        frustum.Contains(eye).Should().BeFalse("the eye is in front of its own near plane");
        frustum.Contains(new Vector3(-3f, -4f, -5f)).Should().BeTrue("14.1 m from the eye, far inside the 1000 m far plane");
        frustum.Contains(new Vector3(-423f, -564f, -705f)).Should().BeFalse("exactly 1000 m past the origin, beyond the far plane");
    }

    // ---------------------------------------------------------------- box and sphere tests

    [Fact]
    public void ABoxInFrontOfTheEyeIsDrawnAndOneBehindItIsNot()
    {
        (Camera camera, _) = CameraAt();
        Frustum frustum = FrustumOf(camera);

        frustum.IntersectsBox(new Vector3(-1f, -1f, -6f), new Vector3(1f, 1f, -4f)).Should().BeTrue();
        frustum.IntersectsBox(new Vector3(-1f, -1f, 4f), new Vector3(1f, 1f, 6f)).Should().BeFalse();
    }

    [Fact]
    public void ABoxStraddlingTheNearPlaneIsKept()
    {
        // The conservative case: half the box is behind the eye and half is in front. A culling test that rejected it
        // would pop geometry out of the frame whenever the camera walked into it, which is the classic walk-through.
        (Camera camera, _) = CameraAt();
        Frustum frustum = FrustumOf(camera);

        frustum.IntersectsBox(new Vector3(-1f, -1f, -1f), new Vector3(1f, 1f, 1f)).Should().BeTrue();
    }

    [Fact]
    public void ABoxEnclosingTheEyeIsKept()
    {
        (Camera camera, _) = CameraAt();
        Frustum frustum = FrustumOf(camera);

        frustum.IntersectsBox(new Vector3(-50f), new Vector3(50f)).Should().BeTrue();
    }

    [Fact]
    public void ABoxFullyToTheRightOfTheViewIsRejected()
    {
        (Camera camera, _) = CameraAt();
        Frustum frustum = FrustumOf(camera);

        // Far enough right that even the box's left face is past the right plane at that depth.
        frustum.IntersectsBox(new Vector3(100f, -1f, -6f), new Vector3(102f, 1f, -4f)).Should().BeFalse();
    }

    [Fact]
    public void TheBoxTestAgreesWithTheCornerTestNearTheBoundary()
    {
        // The plane test is the fast approximation; the corner test is the definition. Walking boxes across the right
        // plane of the view and asserting the two never disagree on whether *any* corner is visible is what proves the
        // negative-vertex test did not trade the answer for the speed. A box with a corner inside the frustum must be
        // kept; a box the plane test drops must have no corner inside.
        (Camera camera, _) = CameraAt();
        Frustum frustum = FrustumOf(camera);

        for (float x = -20f; x <= 20f; x += 0.25f)
        {
            Vector3 min = new(x, -0.5f, -11f);
            Vector3 max = new(x + 1f, 0.5f, -10f);

            bool anyCornerInside = frustum.Contains(min)
                || frustum.Contains(new Vector3(max.X, min.Y, min.Z))
                || frustum.Contains(new Vector3(min.X, max.Y, min.Z))
                || frustum.Contains(new Vector3(max.X, max.Y, min.Z))
                || frustum.Contains(new Vector3(min.X, min.Y, max.Z))
                || frustum.Contains(new Vector3(max.X, min.Y, max.Z))
                || frustum.Contains(new Vector3(min.X, max.Y, max.Z))
                || frustum.Contains(max);

            bool boxKept = frustum.IntersectsBox(min, max);

            if (anyCornerInside)
            {
                boxKept.Should().BeTrue($"a box at x={x} has a corner in view");
            }

            // The other direction: a box the test drops must have no corner in view. That is what "conservative"
            // means, and it is the property a false-positive-tolerant test cannot lie about.
            if (!boxKept)
            {
                anyCornerInside.Should().BeFalse($"a box at x={x} the test dropped has no corner in view");
            }
        }
    }

    [Fact]
    public void ASphereIsTestedAgainstTheSamePlanes()
    {
        (Camera camera, _) = CameraAt();
        Frustum frustum = FrustumOf(camera);

        frustum.IntersectsSphere(new Vector3(0f, 0f, -5f), 1f).Should().BeTrue();
        frustum.IntersectsSphere(new Vector3(0f, 0f, 5f), 1f).Should().BeFalse();
        frustum.IntersectsSphere(new Vector3(0f, 0f, 5f), 10f).Should().BeTrue("a radius of ten reaches the view");
    }

    [Fact]
    public void TheSpaceBetweenTheEyeAndTheNearPlaneIsOutsideTheView()
    {
        // The near plane is where the projection matrix's 0..1 depth range begins, which for .NET's matrices is
        // z = +near, not -near. Reading it as OpenGL's cube clip puts the plane on the wrong side of the eye, and the
        // strip between the eye and the near plane reads as visible to every culler while no rasteriser draws it.
        (Camera camera, _) = CameraAt();
        camera.NearClipPlane = 1f;
        Frustum frustum = FrustumOf(camera);

        frustum.Contains(new Vector3(0f, 0f, -0.5f)).Should().BeFalse("closer than the near plane");
        frustum.Contains(new Vector3(0f, 0f, 5f)).Should().BeFalse("the same distance behind the eye");
        frustum.Contains(new Vector3(0f, 0f, -2f)).Should().BeTrue("past the near plane");
    }

    [Fact]
    public void ABoxEntirelyInsideTheNearPlaneIsRejected()
    {
        (Camera camera, _) = CameraAt();
        camera.NearClipPlane = 2f;
        Frustum frustum = FrustumOf(camera);

        frustum.IntersectsBox(new Vector3(-0.5f, -0.5f, -1.5f), new Vector3(0.5f, 0.5f, -0.5f))
            .Should().BeFalse("the whole box is between the eye and the near plane");
    }

    [Fact]
    public void APointExactlyOnAPlaneCountsAsInside()
    {
        // The tests are conservative by a hair: a vertex exactly on the near plane is in the view, not out of it.
        (Camera camera, _) = CameraAt();
        camera.NearClipPlane = 1f;
        Frustum frustum = FrustumOf(camera);

        frustum.Contains(new Vector3(0f, 0f, -1f)).Should().BeTrue();
    }

    // ---------------------------------------------------------------- the camera's mask

    [Fact]
    public void ANewCameraDrawsEveryLayer()
    {
        Camera camera = new();

        camera.CullingMask.Should().Be(LayerMask.Everything);
        for (int layer = 0; layer < Layers.Count; layer++)
        {
            camera.DrawsLayer(layer).Should().BeTrue($"layer {layer} is drawn by default");
        }
    }

    [Fact]
    public void AMaskCullsTheLayersItDoesNotContain()
    {
        (Camera camera, _) = CameraAt();
        camera.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.UI));

        camera.DrawsLayer(Layers.UI).Should().BeTrue();
        camera.DrawsLayer(Layers.Default).Should().BeFalse("the mask names one layer");
        LayerCullDistances.FromCamera(camera).IsOnVisibleLayer(new GameObject("G") { Layer = Layers.Default })
            .Should().BeFalse();
    }

    [Fact]
    public void ANothingMaskDrawsNothing()
    {
        (Camera camera, _) = CameraAt();
        camera.CullingMask = LayerMask.Nothing;

        LayerCullDistances.FromCamera(camera).IsOnVisibleLayer(new GameObject("G")).Should().BeFalse();
    }

    // ---------------------------------------------------------------- per-layer distances

    [Fact]
    public void ANewCameraHasNoPerLayerDistances()
    {
        Camera camera = new();

        // The field is null — nothing was written — but the culler is handed a dense 32-zero array, because "no
        // distance" and "a zero distance" mean the same thing to a culler (use the far plane) and a caller should
        // never have to branch on which one it got.
        camera.LayerCullDistances.Should().BeNull();
        camera.GetLayerCullDistances().Should().HaveCount(Layers.Count).And.OnlyContain(distance => distance == 0f);
        camera.LayerCullSpherical.Should().BeFalse();
    }

    [Fact]
    public void AWrittenDistanceListIsNormalisedToTheLayerCount()
    {
        Camera camera = new() { LayerCullDistances = [15f, 0f, 0f] };

        float[] distances = camera.GetLayerCullDistances();

        distances.Should().HaveCount(Layers.Count, "one entry per layer, padded and truncated");
        distances[0].Should().Be(15f);
        distances[1].Should().Be(0f);
    }

    [Fact]
    public void ANegativeDistanceIsHeldAtZeroAndANonNumberBecomesZero()
    {
        Camera camera = new() { LayerCullDistances = [-5f, float.NaN] };

        float[] distances = camera.GetLayerCullDistances();

        distances[0].Should().Be(0f);
        distances[1].Should().Be(0f, "a NaN distance would cull the layer by accident");
    }

    [Fact]
    public void ALayerWithNoDistanceFallsBackToTheFarPlane()
    {
        (Camera camera, _) = CameraAt();
        camera.FarClipPlane = 100f;
        LayerCullDistances layers = LayerCullDistances.FromCamera(camera);

        layers.Keeps(Layers.Default, Vector3.Zero, -Vector3.UnitZ,
            new Vector3(-1f, -1f, -90f), new Vector3(1f, 1f, -80f), 100f).Should().BeTrue();
        layers.Keeps(Layers.Default, Vector3.Zero, -Vector3.UnitZ,
            new Vector3(-1f, -1f, -190f), new Vector3(1f, 1f, -180f), 100f).Should().BeFalse();
    }

    [Fact]
    public void ALayerDistanceCullsThatLayerAndOnlyThatLayer()
    {
        (Camera camera, _) = CameraAt();
        camera.LayerCullDistances = new float[Layers.Count];
        camera.LayerCullDistances[10] = 15f;
        LayerCullDistances layers = LayerCullDistances.FromCamera(camera);

        Vector3 min = new(-1f, -1f, -30f);
        Vector3 max = new(1f, 1f, -20f);

        layers.Keeps(10, Vector3.Zero, -Vector3.UnitZ, min, max, camera.FarClipPlane).Should().BeFalse();
        layers.Keeps(0, Vector3.Zero, -Vector3.UnitZ, min, max, camera.FarClipPlane).Should().BeTrue();
    }

    [Fact]
    public void WritingAnEntryAfterAssigningTheArrayIsTheUnityIdiom()
    {
        // `camera.layerCullDistances[10] = 15f` is how every Unity example sets this, and it only works if the setter
        // rehomes the array rather than copying on read. This test exists because the first cut of the property copied
        // on assignment and this exact line silently did nothing.
        Camera camera = new();
        camera.LayerCullDistances = new float[Layers.Count];
        camera.LayerCullDistances[10] = 15f;

        camera.LayerCullDistances[10].Should().Be(15f);
        LayerCullDistances.FromCamera(camera).DistanceOf(10).Should().Be(15f);
    }

    [Fact]
    public void AFramesPolicyDoesNotFollowLaterEditsToTheCamera()
    {
        // The other half: a frame in flight keeps the distances it was built with. A script that shrinks a layer's
        // budget mid-frame must not change what is already being drawn.
        Camera camera = new();
        camera.LayerCullDistances = new float[Layers.Count];
        camera.LayerCullDistances[0] = 50f;
        LayerCullDistances frame = LayerCullDistances.FromCamera(camera);

        camera.LayerCullDistances[0] = 5f;

        frame.DistanceOf(0).Should().Be(50f);
        LayerCullDistances.FromCamera(camera).DistanceOf(0).Should().Be(5f);
    }

    [Fact]
    public void ABoxThatPokesPastTheLayerDistanceIsKept()
    {
        // The box is twenty metres away but it is fifty metres deep: the near half is inside the fifteen-metre budget,
        // so the whole box draws. Rejecting it would pop a wall out of the picture as the camera walked toward it.
        LayerCullDistances layers = LayerCullDistances.FromCamera(new Camera { LayerCullDistances = [15f] });

        layers.Keeps(0, Vector3.Zero, -Vector3.UnitZ, new Vector3(-1f, -1f, -60f), new Vector3(1f, 1f, -10f), 100f)
            .Should().BeTrue();
    }

    [Fact]
    public void ASphericalDistanceMeasuresStraightLineAndAPlanarOneMeasuresForward()
    {
        Camera camera = new() { LayerCullDistances = [15f] };
        LayerCullDistances planar = LayerCullDistances.FromCamera(camera);

        // Ten metres forward but twenty to the side: planar distance is 10, straight-line is 22.
        Vector3 point = new(20f, 0f, -10f);

        planar.KeepsPoint(0, Vector3.Zero, -Vector3.UnitZ, point, 100f).Should().BeTrue();

        camera.LayerCullSpherical = true;
        LayerCullDistances spherical = LayerCullDistances.FromCamera(camera);

        spherical.KeepsPoint(0, Vector3.Zero, -Vector3.UnitZ, point, 100f).Should().BeFalse();
    }

    [Fact]
    public void TheLayerBudgetIsASphereInFrontOfTheEyeWhenSphericalAndAOneSidedSlabWhenPlanar()
    {
        // Two behaviours worth writing down, because both are surprising and neither is wrong.
        //
        // Planar: the distance is measured along the forward axis, so everything behind the eye projects to a negative
        // number and is trivially inside any budget. A layer budget therefore never culls something behind the camera
        // — the frustum does that, and it is the frustum's job. What the budget culls is the far distance it was
        // written for.
        Camera camera = new() { LayerCullDistances = [50f] };
        LayerCullDistances planar = LayerCullDistances.FromCamera(camera);

        planar.Keeps(0, Vector3.Zero, -Vector3.UnitZ, new Vector3(-1f, -1f, 10f), new Vector3(1f, 1f, 20f), 100f)
            .Should().BeTrue("a planar budget is one-sided: ten metres behind the eye is not far away, it is negative");

        planar.Keeps(0, Vector3.Zero, -Vector3.UnitZ, new Vector3(-1f, -1f, -100f), new Vector3(1f, 1f, -60f), 100f)
            .Should().BeFalse("a hundred metres down the view is outside a fifty metre budget");

        // The same box on a 150 m budget draws. Note that the per-layer number wins over the fallback argument, so
        // this needs a camera of its own rather than a larger fallback: the fallback is only consulted for a layer
        // that has no distance of its own.
        LayerCullDistances generous = LayerCullDistances.FromCamera(new Camera { LayerCullDistances = [150f] });
        generous.Keeps(0, Vector3.Zero, -Vector3.UnitZ, new Vector3(-1f, -1f, -100f), new Vector3(1f, 1f, -60f), 100f)
            .Should().BeTrue();

        // Spherical: a radius around the eye, so "behind" counts the same as "ahead". The ten-metre box that the
        // planar test kept by a negative number is now kept by an honest ten-metre distance — and a box past the
        // budget in ANY direction, which the planar test can only say about the far side, is dropped. This is what a
        // game uses to thin out a layer by true distance rather than by depth.
        camera.LayerCullSpherical = true;
        LayerCullDistances spherical = LayerCullDistances.FromCamera(camera);

        spherical.Keeps(0, Vector3.Zero, -Vector3.UnitZ, new Vector3(-1f, -1f, 10f), new Vector3(1f, 1f, 20f), 100f)
            .Should().BeTrue("ten metres behind the eye is ten metres away, inside a fifty metre radius");

        spherical.Keeps(0, Vector3.Zero, -Vector3.UnitZ, new Vector3(60f, -1f, -1f), new Vector3(80f, 1f, 1f), 100f)
            .Should().BeFalse("sixty metres to the side is outside a fifty metre radius, which the planar test would keep");
    }

    // ---------------------------------------------------------------- the policy applied to objects

    [Fact]
    public void ClassifySaysWhichRuleDroppedAnObject()
    {
        (Camera camera, _) = CameraAt();
        camera.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Default));
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);

        GameObject visible = new("Visible") { Layer = Layers.Default };
        visible.Transform.Position = new Vector3(0f, 0f, -5f);
        culler.Classify(visible, new BoundingBox { Min = new Vector3(-1f), Max = new Vector3(1f) },
            visible.Transform.GetModelMatrix()).Should().Be(CullReason.Visible);

        GameObject masked = new("Masked") { Layer = Layers.UI };
        culler.Classify(masked, new BoundingBox { Min = new Vector3(-1f), Max = new Vector3(1f) },
            masked.Transform.GetModelMatrix()).Should().Be(CullReason.LayerMask);

        GameObject behind = new("Behind");
        behind.Transform.Position = new Vector3(0f, 0f, 20f);
        culler.Classify(behind, new BoundingBox { Min = new Vector3(-1f), Max = new Vector3(1f) },
            behind.Transform.GetModelMatrix()).Should().Be(CullReason.Frustum);
    }

    [Fact]
    public void AnObjectWithNoMeshIsNeverRejectedOnGeometry()
    {
        (Camera camera, _) = CameraAt();
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);
        GameObject lightObject = new("Light");

        culler.Classify(lightObject, localBounds: null, Matrix4x4.Identity).Should().Be(CullReason.Visible);
    }

    [Fact]
    public void AnObjectOnAHiddenLayerIsDroppedBeforeAnyGeometryIsMeasured()
    {
        (Camera camera, _) = CameraAt();
        camera.CullingMask = LayerMask.Nothing;
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);
        GameObject gameObject = new("G") { Layer = Layers.Default };

        // A box the frustum would happily keep: the mask is what rejects it, in this order, so the reason is the mask.
        culler.Classify(gameObject, new BoundingBox { Min = new Vector3(-1f), Max = new Vector3(1f) },
            Matrix4x4.Identity).Should().Be(CullReason.LayerMask);
    }

    [Fact]
    public void ACullerWithNoCameraRejectsNothing()
    {
        GameObject gameObject = new("G") { Layer = Layers.Default };

        ViewCuller.Everything.Classify(gameObject, new BoundingBox { Min = new Vector3(-1000f), Max = new Vector3(-999f) },
            Matrix4x4.Identity).Should().Be(CullReason.Visible);
        ViewCuller.Everything.IsSubmeshVisible(gameObject, new Vector3(500f, 0f, 0f), 1f, Matrix4x4.Identity)
            .Should().BeTrue();
    }

    // ---------------------------------------------------------------- lights

    [Fact]
    public void ALightReachingNoDrawnLayerIsDroppedAndOneReachingAnyIsKept()
    {
        // The frame-level approximation §3 of docs/culling.md records: a forward renderer cannot test a light's mask
        // per surface, so it drops a light that reaches no layer the camera draws and lets one that reaches any layer
        // light all of them. Both halves are asserted so the approximation cannot silently become a different one.
        (Camera camera, _) = CameraAt();
        camera.CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Default), Layers.NameOf(Layers.Water));
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);

        Light worldOnly = new() { CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Default)) };
        Light waterOnly = new() { CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.Water)) };
        Light neither = new() { CullingMask = LayerMask.GetMask(Layers.NameOf(Layers.UI)) };
        Light everything = new();

        culler.ReachesDrawnLayers(worldOnly).Should().BeTrue();
        culler.ReachesDrawnLayers(waterOnly).Should().BeTrue();
        culler.ReachesDrawnLayers(neither).Should().BeFalse("layer 5 is not in the camera's mask");
        culler.ReachesDrawnLayers(everything).Should().BeTrue();

        // Nothing means nothing: a camera that draws no layer is lit by no light.
        camera.CullingMask = LayerMask.Nothing;
        culler = ViewCuller.FromCamera(camera, Aspect);
        culler.ReachesDrawnLayers(everything).Should().BeFalse();
    }

    // ---------------------------------------------------------------- per-submesh

    [Fact]
    public void ASubmeshOfAVisibleMeshIsItselfTested()
    {
        (Camera camera, _) = CameraAt();
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);
        GameObject gameObject = new("G");

        // The whole mesh passed because its left half is in view; the right half is a kilometre to the side.
        culler.IsSubmeshVisible(gameObject, new Vector3(0f, 0f, -5f), 1f, Matrix4x4.Identity)
            .Should().BeTrue();
        culler.IsSubmeshVisible(gameObject, new Vector3(1000f, 0f, -5f), 1f, Matrix4x4.Identity)
            .Should().BeFalse();
    }

    [Fact]
    public void AWorldRadiusGrowsWithTheWorldMatrixsLargestAxisNotItsAverage()
    {
        // A submesh's radius is local; the matrix decides what it is in metres. The rule is the LARGEST axis, because
        // a sphere has no axis to prefer: a 10x1x1 stretch turns a 1 m local radius into 10 m, and a 5x5x5 scale turns
        // it into 5. Taking the average — or the smallest — is how a stretched mesh's sections vanish at the edge.
        float identity = ViewCuller.LargestScale(Matrix4x4.Identity);
        float uniform = ViewCuller.LargestScale(Matrix4x4.CreateScale(5f));
        float stretched = ViewCuller.LargestScale(Matrix4x4.CreateScale(10f, 1f, 1f));
        float rotatedAndStretched = ViewCuller.LargestScale(
            Matrix4x4.CreateScale(10f, 1f, 1f) * Matrix4x4.CreateRotationY(0.9f) * Matrix4x4.CreateRotationZ(1.3f));

        identity.Should().BeApproximately(1f, 0.0001f);
        uniform.Should().BeApproximately(5f, 0.0001f);
        stretched.Should().BeApproximately(10f, 0.0001f);
        rotatedAndStretched.Should().BeApproximately(10f, 0.0001f, "rotation moves an axis but does not stretch one");
    }

    [Fact]
    public void ASubmeshIsJudgedByItsWorldCentreNotItsLocalOne()
    {
        // The trap this pins: a submesh's centre is in the mesh's LOCAL space and the layer budget is measured from
        // the eye in WORLD space. Testing the local centre turns the object's own offset into a phantom distance, and
        // the case where that is visible as a wrong answer — not just a different one — is a mesh whose vertices sit
        // ahead of its origin, on an object that stands behind it.
        //
        // The numbers are chosen so the two readings disagree in opposite directions: the local centre is 40 m "in
        // front" of an eye it is not in front of, and the world centre is 10 m in front, well inside the 30 m budget.
        (Camera camera, _) = CameraAt();
        camera.LayerCullDistances = new float[Layers.Count];
        camera.LayerCullDistances[0] = 30f;
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);

        GameObject gameObject = new("G");

        // The object stands 40 m BEHIND the eye and its vertices sit 50 m ahead of its own origin, so the world centre
        // is 10 m in front of the eye — well inside the 30 m budget — while the raw local centre, read as if it were
        // world space, is 50 m ahead and outside the budget. The two readings disagree about the answer, which is the
        // only way this test can fail when the bug is present.
        gameObject.Transform.Position = new Vector3(0f, 0f, 40f);

        Vector3 localCentre = new(0f, 0f, -50f);
        Matrix4x4 worldMatrix = gameObject.Transform.GetModelMatrix();
        Vector3 worldCentre = Vector3.Transform(localCentre, worldMatrix);

        worldCentre.Z.Should().BeApproximately(-10f, 0.0001f, "the local centre lands at -10 once the offset applies");
        localCentre.Z.Should().BeApproximately(-50f, 0.0001f, "the raw local value reads as 50 forward, which the budget rejects");

        // 10 m in front of the eye: inside the 30 m budget and inside the frustum, so it draws.
        culler.IsSubmeshVisible(gameObject, localCentre, 0.5f, worldMatrix)
            .Should().BeTrue("the submesh is 10 m from the eye in world space, well inside the 30 m budget");
    }

    [Fact]
    public void ASubmeshBehindTheEyeIsDropped()
    {
        (Camera camera, _) = CameraAt();
        ViewCuller culler = ViewCuller.FromCamera(camera, Aspect);

        culler.IsSubmeshVisible(new GameObject("G"), new Vector3(0f, 0f, 30f), 1f, Matrix4x4.Identity)
            .Should().BeFalse();
    }

    // ---------------------------------------------------------------- the submesh bounds themselves

    [Fact]
    public void AMeshMeasuresASubmeshOnceAndCachesIt()
    {
        // Two triangles: one at the origin, one a hundred metres away.
        Mesh mesh = new(
        [
            new Vertex(new Vector3(-1f, -1f, 0f), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero),
            new Vertex(new Vector3(1f, -1f, 0f), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero),
            new Vertex(new Vector3(0f, 1f, 0f), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero),
            new Vertex(new Vector3(99f, -1f, 0f), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero),
            new Vertex(new Vector3(101f, -1f, 0f), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero),
            new Vertex(new Vector3(100f, 1f, 0f), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero)
        ], [0u, 1u, 2u, 3u, 4u, 5u], [new MeshSubmesh(0, 3, 0), new MeshSubmesh(3, 3, 1)]);

        SubmeshBounds near = mesh.GetSubmeshBounds(new MeshSubmesh(0, 3, 0));
        SubmeshBounds far = mesh.GetSubmeshBounds(new MeshSubmesh(3, 3, 1));

        near.Center.Should().Be(new Vector3(0f, 0f, 0f));
        far.Center.Should().Be(new Vector3(100f, 0f, 0f));
        far.Radius.Should().BeGreaterThan(1f);
        mesh.GetSubmeshBounds(new MeshSubmesh(3, 3, 1)).Should().Be(far, "the measurement is cached");
    }

    [Fact]
    public void AnEmptySubmeshHasAZeroRadius()
    {
        Mesh mesh = new(
            [new Vertex(Vector3.Zero, Vector3.UnitZ, RgbaFloat.White, Vector2.Zero)],
            [],
            [new MeshSubmesh(0, 0, 0)]);

        SubmeshBounds bounds = mesh.GetSubmeshBounds(new MeshSubmesh(0, 0, 0));

        bounds.Radius.Should().Be(0f);
        bounds.Center.Should().Be(Vector3.Zero);
    }

    // ---------------------------------------------------------------- the world box

    [Fact]
    public void AWorldBoxAroundARotatedMeshIsTheBoxOfItsMovedCorners()
    {
        // A 45-degree turn about Y: the box's min/max cannot be the transformed min and max, because a rotation mixes
        // the axes. This is the mistake every engine has had to fix once, asserted here so it is not made again.
        BoundingBox local = new() { Min = new Vector3(-1f), Max = new Vector3(1f) };
        Matrix4x4 rotation = Matrix4x4.CreateRotationY(MathF.PI / 4f);

        (Vector3 min, Vector3 max) = Frustum.WorldBounds(local, rotation);

        // The rotated square's extent along X is the diagonal: +/- sqrt(2).
        min.X.Should().BeApproximately(-MathF.Sqrt(2f), 0.0001f);
        max.X.Should().BeApproximately(MathF.Sqrt(2f), 0.0001f);
        min.Y.Should().BeApproximately(-1f, 0.0001f);
        max.Y.Should().BeApproximately(1f, 0.0001f);
    }

    [Fact]
    public void TheGameObjectWorldBoxAndTheCulingsAgree()
    {
        GameObject gameObject = new("G");
        gameObject.Transform.Position = new Vector3(3f, 4f, 5f);
        gameObject.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);
        Mesh mesh = Mesh.CreateCube();
        gameObject.AddComponent(new MeshRenderer { Mesh = mesh, MeshName = string.Empty, Material = new Material(null, "White") });

        BoundingBox box = gameObject.GetWorldSpaceAABB();
        (Vector3 min, Vector3 max) = Frustum.WorldBounds(mesh.AABB, gameObject.Transform.GetModelMatrix());

        min.Should().Be(box.Min);
        max.Should().Be(box.Max);
    }

    // ---------------------------------------------------------------- the plane itself

    [Fact]
    public void APlaneKnowsWhichSideAPointIsOn()
    {
        // The +X-facing plane through x = 5: in front is x > 5, behind is x < 5.
        CullingPlane plane = new(Vector3.UnitX, -5f);

        plane.SignedDistance(new Vector3(10f, 0f, 0f)).Should().Be(5f);
        plane.SignedDistance(new Vector3(0f, 0f, 0f)).Should().Be(-5f);
        plane.SignedDistance(new Vector3(5f, 0f, 0f)).Should().Be(0f);
    }

    [Fact]
    public void APlaneTransformedByAScaleIsStillADistance()
    {
        // Moved and doubled: the plane through x = 5 becomes the plane through x = 12 under x' = 2x + 2. A plane that
        // was not renormalised would report a distance four times too large here.
        CullingPlane plane = new(Vector3.UnitX, -5f);
        Matrix4x4 matrix = Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(2f, 0f, 0f);
        Matrix4x4 inverseTranspose = Matrix4x4.Transpose(Matrix4x4.Invert(matrix, out Matrix4x4 inverse)
            ? inverse
            : Matrix4x4.Identity);

        CullingPlane moved = plane.Transform(matrix, inverseTranspose);

        moved.SignedDistance(new Vector3(12f, 0f, 0f)).Should().BeApproximately(0f, 0.0001f);
        moved.SignedDistance(new Vector3(0f, 0f, 0f)).Should().BeApproximately(-12f, 0.0001f);
    }
}
