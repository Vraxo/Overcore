using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Shadows;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// What a frame gathers for the depth pass, and — more importantly — the cases in which it gathers nothing. A frame
/// that returns a half-built cascade list is a frame that draws into a map the receiver will sample, so every reason to
/// skip is <see cref="ShadowFrame.None"/> rather than a partially filled instance.
/// </summary>
public class ShadowFrameTests
{
    private static Camera Camera()
    {
        GameObject gameObject = new("camera");
        Camera camera = new();
        gameObject.AddComponent(camera);

        return camera;
    }

    private static GameObject CascadingLight(ShadowType shadows = ShadowType.Soft)
    {
        GameObject gameObject = new("sun");
        gameObject.AddComponent(new Light { Type = LightType.Directional, Shadows = shadows });

        return gameObject;
    }

    // ---------------------------------------------------------------- when there is no frame

    [Fact]
    public void NoCameraIsNoFrame()
    {
        ShadowFrame frame = ShadowFrame.Build([CascadingLight()], null, 16f / 9f);

        frame.Enabled.Should().BeFalse();
        frame.Cascades.Should().BeEmpty();
    }

    [Fact]
    public void NoCastingLightIsNoFrame()
    {
        // A point light explicitly configured not to cast still contributes direct light, but needs no shadow pass.
        GameObject gameObject = new("lamp");
        gameObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.None });

        ShadowFrame frame = ShadowFrame.Build([gameObject], Camera(), 16f / 9f);

        frame.Enabled.Should().BeFalse();
    }

    [Fact]
    public void PointLightBuildsSixPerspectiveShadowViewsWithoutDirectionalCascades()
    {
        GameObject pointObject = new("point");
        pointObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.Hard });

        ShadowFrame frame = ShadowFrame.Build([pointObject], Camera(), 16f / 9f);

        frame.Enabled.Should().BeTrue();
        frame.Cascades.Should().BeEmpty();
        frame.LocalLights.Should().ContainSingle();
        frame.LocalLights[0].FaceCount.Should().Be(6);
        frame.LocalLights[0].ViewProjections.Should().HaveCount(6);
        frame.LocalLights[0].Type.Should().Be(LightType.Point);
        frame.LocalLights[0].ViewProjections.SelectMany(matrix => new[]
        {
            matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44
        }).Should().OnlyContain(value => float.IsFinite(value));
    }

    [Fact]
    public void SpotLightBuildsOnePerspectiveShadowViewAndHonorsShadowOff()
    {
        GameObject spotObject = new("spot");
        Light spot = spotObject.AddComponent(new Light { Type = LightType.Spot, Shadows = ShadowType.Soft, Range = 30f });

        ShadowFrame frame = ShadowFrame.Build([spotObject], Camera(), 1f);

        frame.LocalLights.Should().ContainSingle();
        frame.LocalLights[0].FaceCount.Should().Be(1);
        frame.LocalLights[0].Range.Should().Be(30f);
        frame.LocalLights[0].ViewProjections.Should().ContainSingle();
        spot.Shadows = ShadowType.None;
        ShadowFrame.Build([spotObject], Camera(), 1f).Enabled.Should().BeFalse();
    }

    [Fact]
    public void LocalShadowIndicesFollowTheSameExplicitLightOrderUsedByColorPass()
    {
        GameObject unshadowedObject = new("unshadowed");
        Light unshadowed = unshadowedObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.None });
        GameObject castingObject = new("casting");
        Light casting = castingObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.Hard });

        ShadowFrame frame = ShadowFrame.Build([unshadowedObject, castingObject], Camera(), 1f,
            lights: [casting, unshadowed]);

        frame.LocalLights.Should().ContainSingle();
        frame.LocalLights[0].Light.Should().BeSameAs(casting);
        frame.LocalLights[0].LightIndex.Should().Be(0);
    }

    private static GameObject CastingLocal(LightType type, ShadowResolution resolution)
    {
        GameObject gameObject = new("lamp");
        gameObject.AddComponent(new Light
        {
            Type = type,
            Shadows = ShadowType.Hard,
            Range = 20f,
            ShadowResolution = resolution,
        });
        return gameObject;
    }

    [Fact]
    public void SixMediumSpotsAllCastAndNegotiateWithinOneAtlas()
    {
        GameObject[] lamps = [.. Enumerable.Range(0, 6).Select(_ => CastingLocal(LightType.Spot, ShadowResolution.Medium))];
        ShadowFrame frame = ShadowFrame.Build(lamps, Camera(), 1f);

        // The old array budget stopped at four casting locals outright. The atlas admits by count first
        // (everybody at 256), then grows resolutions in order: three full 1024 tiles, one negotiated to
        // 512, and the tail at the floor — six casters where there were four.
        frame.LocalLights.Should().HaveCount(6);
        frame.LocalLights.Select(light => light.TileTexels).Should().Equal(1024, 1024, 1024, 512, 256, 256);
    }

    [Fact]
    public void AMediumPointLightNegotiatesItsCubeDownToFitTheAtlas()
    {
        ShadowFrame frame = ShadowFrame.Build([CastingLocal(LightType.Point, ShadowResolution.Medium)], Camera(), 1f);

        LocalShadowLight light = frame.LocalLights[0];
        light.Tiles.Should().HaveCount(6);
        // Six 1024 tiles need three shelf rows (3072 texels of height); six 512 tiles need two.
        light.TileTexels.Should().Be(512);
    }

    [Fact]
    public void LocalTilesStayInsideTheAtlasAndNeverOverlap()
    {
        GameObject[] lamps =
        [
            CastingLocal(LightType.Point, ShadowResolution.Medium),
            CastingLocal(LightType.Spot, ShadowResolution.Low),
            CastingLocal(LightType.Point, ShadowResolution.Low),
            CastingLocal(LightType.Spot, ShadowResolution.Medium),
            CastingLocal(LightType.Spot, ShadowResolution.Medium),
        ];
        ShadowFrame frame = ShadowFrame.Build(lamps, Camera(), 1f);

        List<Vector4> tiles = [.. frame.LocalLights.SelectMany(light => light.Tiles)];
        tiles.Should().NotBeEmpty();
        tiles.Should().OnlyContain(tile => tile.X >= 0 && tile.Y >= 0
            && tile.X + tile.Z <= LocalShadowAtlas.Side && tile.Y + tile.W <= LocalShadowAtlas.Side
            && tile.Z == tile.W, "every tile is a square inside the atlas");
        frame.LocalLights.Sum(light => light.FaceCount).Should().Be(tiles.Count);

        // Pairwise disjoint: a shared texel would sample one light's depth as another's shadow.
        for (int i = 0; i < tiles.Count; i++)
        for (int j = i + 1; j < tiles.Count; j++)
        {
            Vector4 a = tiles[i];
            Vector4 b = tiles[j];
            bool overlap = a.X < b.X + b.Z && b.X < a.X + a.Z && a.Y < b.Y + b.W && b.Y < a.Y + a.W;
            overlap.Should().BeFalse($"tiles {i} and {j} overlap");
        }
    }

    [Fact]
    public void TheSeventeenthCastingLocalIsBeyondTheReceiverArrays()
    {
        GameObject[] lamps = [.. Enumerable.Range(0, 17).Select(_ => CastingLocal(LightType.Spot, ShadowResolution.Low))];
        ShadowFrame frame = ShadowFrame.Build(lamps, Camera(), 1f);

        frame.LocalLights.Should().HaveCount(LocalShadowAtlas.MaxLights);
    }

    [Fact]
    public void ADirectionalLightThatDoesNotCastIsNoFrame()
    {
        ShadowFrame frame = ShadowFrame.Build(
            [CascadingLight(ShadowType.None)],
            Camera(),
            16f / 9f);

        frame.Enabled.Should().BeFalse();
    }

    [Fact]
    public void ADisabledLightIsNoFrame()
    {
        GameObject gameObject = CascadingLight();
        gameObject.GetComponent<Light>()!.Enabled = false;

        ShadowFrame.Build([gameObject], Camera(), 16f / 9f).Enabled.Should().BeFalse();
    }

    [Fact]
    public void ALightOnAnInactiveObjectIsNoFrame()
    {
        GameObject gameObject = CascadingLight();
        gameObject.SetActive(false);

        ShadowFrame.Build([gameObject], Camera(), 16f / 9f).Enabled.Should().BeFalse();
    }

    [Fact]
    public void AnEmptySceneIsNoFrame()
    {
        ShadowFrame.Build([], Camera(), 16f / 9f).Enabled.Should().BeFalse();
        ShadowFrame.Build(null, Camera(), 16f / 9f).Enabled.Should().BeFalse();
    }

    // ---------------------------------------------------------------- when there is

    [Fact]
    public void ACastingDirectionalLightAndACameraGiveFourCascades()
    {
        ShadowFrame frame = ShadowFrame.Build([CascadingLight()], Camera(), 16f / 9f);

        frame.Enabled.Should().BeTrue();
        frame.Cascades.Should().HaveCount(CascadeSplits.DefaultCascades);
        frame.Ranges.Should().HaveCount(CascadeSplits.DefaultCascades);

        // The depths the document promises at the defaults: 10, 30, 70 and 150 metres.
        frame.Ranges[^1].Far.Should().Be(CascadeSplits.DefaultDistance);
    }

    [Fact]
    public void EveryCascadeCarriesEightWorldCorners()
    {
        ShadowFrame frame = ShadowFrame.Build([CascadingLight()], Camera(), 16f / 9f);

        frame.SliceCorners.Should().HaveCount(frame.Cascades.Count * 8);
    }

    [Fact]
    public void TheSliceCornersOfTheFirstCascadeSitInFrontOfTheCamera()
    {
        // A camera at the origin looking down -Z with no rotation. The first cascade covers the near plane to ten
        // metres, so its corners are all ahead of the eye and none is behind it. A sign error in the camera matrix
        // puts every corner behind, which culls every caster in the scene and reads as "shadows are broken".
        GameObject gameObject = new("camera");
        Camera camera = new();
        gameObject.AddComponent(camera);

        ShadowFrame frame = ShadowFrame.Build([CascadingLight()], camera, 16f / 9f);

        frame.Enabled.Should().BeTrue();

        for (int corner = 0; corner < 8; corner++)
        {
            // Camera looks down -Z, so "in front" is a negative Z.
            frame.SliceCorners[corner].Z.Should().BeLessThan(0f);
        }
    }

    [Fact]
    public void TheCascadesGetFartherFromTheCameraAsTheyGoOut()
    {
        ShadowFrame frame = ShadowFrame.Build([CascadingLight()], Camera(), 16f / 9f);

        float previous = 0f;

        foreach (CascadeRange range in frame.Ranges)
        {
            range.Near.Should().BeGreaterThanOrEqualTo(previous);
            range.Far.Should().BeGreaterThan(range.Near);
            previous = range.Far;
        }
    }

    [Fact]
    public void TheFirstCastingDirectionalLightIsTheOneUsed()
    {
        // The same light OpenGLSceneRenderer shades from, chosen with FirstOrDefault. A scene with two directional
        // lights shades and shadows from the first; the second's ShadowType is inert rather than half-honoured.
        GameObject first = CascadingLight();
        GameObject second = CascadingLight(ShadowType.None);

        ShadowFrame frame = ShadowFrame.Build([first, second], Camera(), 16f / 9f);

        frame.Enabled.Should().BeTrue();
        frame.Light.Should().Be(first.GetComponent<Light>());
    }

    [Fact]
    public void TheLightDirectionOpposesTheDirectionToIt()
    {
        // uDirLight.direction in the shading programs is the direction *to* the light, and the cascades are fitted
        // looking back along it. Getting this backwards lights and shadows the scene from opposite ends.
        GameObject gameObject = CascadingLight();
        gameObject.Transform.Rotation = System.Numerics.Quaternion.CreateFromAxisAngle(
            System.Numerics.Vector3.UnitX,
            MathF.PI / 4f);

        ShadowFrame frame = ShadowFrame.Build([gameObject], Camera(), 16f / 9f);

        // LightDirection is the direction the light travels, so it is the negation of the direction to it — the axis
        // the fit itself looks along.
        System.Numerics.Vector3 toLight = LightSpaceFit.DirectionToLight(gameObject.Transform.Rotation);

        frame.LightDirection.X.Should().BeApproximately(-toLight.X, 0.001f);
        frame.LightDirection.Y.Should().BeApproximately(-toLight.Y, 0.001f);
        frame.LightDirection.Z.Should().BeApproximately(-toLight.Z, 0.001f);
    }

    [Fact]
    public void TheShadowLightTravelsTheWayTheSunPoints()
    {
        // The lit pass shines the sun along its forward axis, so the maps have to be drawn looking the same way. The
        // pitch is on the parent, because it is the world rotation that counts.
        GameObject parent = new("pivot");
        parent.Transform.Rotation = System.Numerics.Quaternion.CreateFromAxisAngle(
            System.Numerics.Vector3.UnitX,
            -MathF.PI / 4f);
        GameObject gameObject = CascadingLight();
        gameObject.Transform.Parent = parent.Transform;

        ShadowFrame frame = ShadowFrame.Build([parent, gameObject], Camera(), 16f / 9f);

        frame.LightDirection.Y.Should().BeLessThan(-0.7f, "this sun is above the horizon");
        System.Numerics.Vector3.Distance(frame.LightDirection, gameObject.Transform.Forward).Should().BeLessThan(0.001f);
    }

    // ---------------------------------------------------------------- resolution

    [Fact]
    public void AnExplicitResolutionOverridesTheLightsSetting()
    {
        GameObject gameObject = CascadingLight();
        gameObject.GetComponent<Light>()!.ShadowResolution = ShadowResolution.Low;

        ShadowFrame.Build([gameObject], Camera(), 16f / 9f, 3072).Resolution.Should().Be(3072);
    }

    [Fact]
    public void WithNoExplicitResolutionTheLightsSettingDecides()
    {
        GameObject gameObject = CascadingLight();
        gameObject.GetComponent<Light>()!.ShadowResolution = ShadowResolution.Low;

        // The parameter defaults to zero, meaning "ask the light". A caller that passed nothing used to get 2048
        // regardless of what the light asked for, which made the setting inert without failing anything.
        ShadowFrame.Build([gameObject], Camera(), 16f / 9f).Resolution.Should().Be(512);
    }

    [Fact]
    public void TheResolutionFollowsTheCascadesTexelSize()
    {
        GameObject gameObject = CascadingLight();

        ShadowFrame small = ShadowFrame.Build([gameObject], Camera(), 16f / 9f, 1024);
        ShadowFrame large = ShadowFrame.Build([gameObject], Camera(), 16f / 9f, 4096);

        // Four times the texels a side is a quarter of the world per texel, which is what makes the normal offset scale
        // with the resolution instead of detaching a shadow at exactly one of them.
        //
        // Not exactly 4, and the reason is a property of the fit rather than rounding: the box is the slice's sphere
        // plus one texel of slack on every axis (`LightSpaceFit.SlackTexels`), so a coarser map carries a
        // proportionally larger slack and its texel divides out slightly more than a quarter. At these resolutions the
        // difference is 0.15%, which is why this is a relative tolerance rather than an equality.
        (small.Cascades[0].TexelSize / large.Cascades[0].TexelSize).Should().BeApproximately(4f, 0.01f);
    }

    [Fact]
    public void EachCascadesTexelSizeIsWiderThanTheLast()
    {
        // The upload hands all four to the shader, which picks by cascade. If the fit returned one size for every
        // cascade the offset would be uniform and the outer cascades would be the acne-prone ones, so the property is
        // worth pinning where it is cheap rather than only where it is invisible.
        ShadowFrame frame = ShadowFrame.Build([CascadingLight()], Camera(), 16f / 9f);

        for (int cascade = 1; cascade < frame.Cascades.Count; cascade++)
        {
            frame.Cascades[cascade].TexelSize.Should().BeGreaterThan(
                frame.Cascades[cascade - 1].TexelSize,
                "a farther cascade covers more world per texel");
        }

        // Not the slice ratio. Each cascade's box is sized by its own slice's *bounding sphere*, and the sphere is set
        // by the slice's far plane and its field of view rather than by its width: the slices go 0.1-10, 10-30, 30-70,
        // 70-150, so their spheres grow much faster than the widths do. At the defaults the innermost texel is 0.0125 m
        // and the outermost 0.177 m — a factor of 14.2. (The figure is computed in the test rather than quoted from the
        // document, which had 20 in an earlier revision and was wrong.)
        (frame.Cascades[^1].TexelSize / frame.Cascades[0].TexelSize).Should().BeApproximately(14.2f, 0.2f);
        frame.Cascades[0].TexelSize.Should().BeApproximately(0.0125f, 0.0005f);
        frame.Cascades[^1].TexelSize.Should().BeApproximately(0.177f, 0.002f);
    }

    // ---------------------------------------------------------------- the singleton

    [Fact]
    public void NoneIsADisabledFrameRatherThanNull()
    {
        // A backend without a depth pass — Veldrid, today — is handed this and draws exactly what it drew before.
        // Returning null would put a null check in both backends and a null dereference in whichever one forgot it.
        ShadowFrame.None.Enabled.Should().BeFalse();
        ShadowFrame.None.Cascades.Should().BeEmpty();
        ShadowFrame.None.Light.Should().BeNull();
        ShadowFrame.None.Resolution.Should().Be(Shadows.DefaultResolution);
    }
}
