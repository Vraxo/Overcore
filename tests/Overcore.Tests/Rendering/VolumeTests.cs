using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Volume blending and defaults (increment 5 of docs/render-pipeline.md, §4.5/§10): the pure stack maths
/// both drivers evaluate before their uber composite — two volumes blend their overrides, a missing
/// property takes the lower volume's then the default, and no Volume at all reproduces today's constants
/// exactly (Reinhard, threshold 1.1, exposure from the frame). The GPU side — whether the sampled LUT and
/// tonemapper curves land as written — is the part no test here proves; it rides the same gated GPU tests
/// as the rest of the composite.
/// </summary>
public class VolumeTests
{
    private static VolumeBlend Blend(Volume volume, float weight = 1f) => new(volume, weight);

    // ---------------------------------------------------------------- defaults: the §5 compatibility pin

    [Fact]
    public void NoVolumeReproducesTodaysConstants()
    {
        UberSettings settings = VolumeStack.Evaluate([], fallbackExposure: 0.5f, grainTime: 3f);

        settings.Tonemapper.Should().Be(TonemapperMode.Reinhard);
        settings.Exposure.Should().Be(0.5f);
        settings.BloomThreshold.Should().Be(1.1f);
        settings.BloomIntensity.Should().Be(1f);
        settings.Saturation.Should().Be(1f);
        settings.Contrast.Should().Be(1f);
        settings.Gain.Should().Be(Vector3.One);
        settings.LutTextureName.Should().BeNull();
        settings.LutIntensity.Should().Be(0f);
        settings.HasLut.Should().BeFalse();
        settings.VignetteIntensity.Should().Be(0f);
        settings.GrainIntensity.Should().Be(0f);
        settings.GrainTime.Should().Be(3f);
        settings.ChromaticAberration.Should().Be(0f);
        settings.AmbientOcclusion.Should().Be(0f);
        settings.DepthOfField.Should().BeFalse();
        settings.FocusDistance.Should().Be(10f);
        settings.Aperture.Should().Be(0.5f);
    }

    [Fact]
    public void ResolveForSceneWithoutAVolumeUsesTheDefaults()
    {
        GameObject bare = new("bare");

        VolumeStack.ResolveForScene([bare], fallbackExposure: 0.25f, grainTime: 0f).Exposure.Should().Be(0.25f);
        VolumeStack.ResolveForScene(null, fallbackExposure: 2f, grainTime: 0f).Exposure.Should().Be(2f);
        VolumeStack.ResolveForScene([], fallbackExposure: 2f, grainTime: 0f).Tonemapper
            .Should().Be(TonemapperMode.Reinhard);
    }

    // ---------------------------------------------------------------- one volume: only flagged properties speak

    [Fact]
    public void VolumeOverridesOnlyThePropertiesItFlags()
    {
        Volume volume = new()
        {
            ExposureOverride = true,
            Exposure = 2.5f,
            TonemapperOverride = true,
            Tonemapper = TonemapperMode.Aces,
            // Saturation deliberately unflagged: its value must not leak through.
            Saturation = 3f,
        };

        UberSettings settings = VolumeStack.Evaluate([Blend(volume)], fallbackExposure: 0.5f, grainTime: 0f);

        settings.Exposure.Should().Be(2.5f);
        settings.Tonemapper.Should().Be(TonemapperMode.Aces);
        settings.Saturation.Should().Be(1f);
        settings.BloomThreshold.Should().Be(1.1f);
    }

    // ---------------------------------------------------------------- two volumes: blend, fall through, top wins

    [Fact]
    public void TwoVolumesBlendTheirOverridesAndFallThrough()
    {
        Volume bottom = new()
        {
            ExposureOverride = true,
            Exposure = 2f,
            SaturationOverride = true,
            Saturation = 2f,
        };
        Volume top = new()
        {
            ExposureOverride = true,
            Exposure = 4f,
            VignetteOverride = true,
            VignetteIntensity = 0.8f,
            VignetteSmoothness = 0.2f,
        };

        UberSettings settings = VolumeStack.Evaluate(
            [Blend(bottom), Blend(top, 0.5f)], fallbackExposure: 1f, grainTime: 0f);

        // Blended halfway from the bottom volume's value toward the top's.
        settings.Exposure.Should().Be(3f);
        settings.VignetteIntensity.Should().Be(0.4f);
        // Only the bottom volume speaks for saturation: it survives the top volume untouched.
        settings.Saturation.Should().Be(2f);
        // Vignette smoothness lerps from the default (0.4) toward the top's 0.2.
        settings.VignetteSmoothness.Should().BeApproximately(0.3f, 1e-6f);
    }

    [Fact]
    public void TonemapperAndLutNameAreNotBlendedTopVolumeWins()
    {
        Volume bottom = new()
        {
            TonemapperOverride = true,
            Tonemapper = TonemapperMode.Aces,
            LutOverride = true,
            LutTextureName = "bottom-lut",
            LutIntensity = 0.2f,
        };
        Volume top = new()
        {
            TonemapperOverride = true,
            Tonemapper = TonemapperMode.AgX,
            LutOverride = true,
            LutTextureName = "top-lut",
            LutIntensity = 0.8f,
        };

        // Even at zero weight the non-lerpable choices take the top volume's word (§4.5).
        UberSettings settings = VolumeStack.Evaluate(
            [Blend(bottom), Blend(top, 0f)], fallbackExposure: 1f, grainTime: 0f);

        settings.Tonemapper.Should().Be(TonemapperMode.AgX);
        settings.LutTextureName.Should().Be("top-lut");
        // …while the LUT's blendable intensity stays where the bottom volume left it.
        settings.LutIntensity.Should().Be(0.2f);
    }

    [Fact]
    public void GainBlendsPerChannel()
    {
        Volume bottom = new() { GainOverride = true, Gain = new Vector3(2f, 0f, 0f) };
        Volume top = new() { GainOverride = true, Gain = new Vector3(0f, 2f, 0f) };

        UberSettings settings = VolumeStack.Evaluate(
            [Blend(bottom), Blend(top, 0.5f)], fallbackExposure: 1f, grainTime: 0f);

        settings.Gain.Should().Be(new Vector3(1f, 1f, 0f));
    }

    [Fact]
    public void WeightsAreClampedToTheUnitInterval()
    {
        Volume volume = new() { ExposureOverride = true, Exposure = 4f };

        VolumeStack.Evaluate([Blend(volume, 3f)], fallbackExposure: 1f, grainTime: 0f)
            .Exposure.Should().Be(4f);
        VolumeStack.Evaluate([Blend(volume, -1f)], fallbackExposure: 1f, grainTime: 0f)
            .Exposure.Should().Be(1f);
    }

    [Fact]
    public void AmbientOcclusionBlendsDepthOfFieldSwitchesFocusBlends()
    {
        Volume bottom = new()
        {
            AmbientOcclusionOverride = true,
            AmbientOcclusion = 0.4f,
            DepthOfFieldOverride = true,
            DepthOfField = true,
            FocusDistanceOverride = true,
            FocusDistance = 4f,
        };
        Volume top = new()
        {
            AmbientOcclusionOverride = true,
            AmbientOcclusion = 0.8f,
            DepthOfFieldOverride = true,
            DepthOfField = false,
            ApertureOverride = true,
            Aperture = 1.5f,
        };

        UberSettings settings = VolumeStack.Evaluate(
            [Blend(bottom), Blend(top, 0.5f)], fallbackExposure: 1f, grainTime: 0f);

        settings.AmbientOcclusion.Should().BeApproximately(0.6f, 1e-6f);
        // The DOF switch is not blended: the top volume's word wins outright, as with the tonemapper.
        settings.DepthOfField.Should().BeFalse();
        // The top volume does not flag focus distance, so the bottom volume's 4 stands untouched.
        settings.FocusDistance.Should().Be(4f);
        // Aperture lerps from the default (0.5) toward the top's 1.5.
        settings.Aperture.Should().Be(1f);
    }

    [Fact]
    public void NullStackThrows()
    {
        Assert.Throws<ArgumentNullException>(() => VolumeStack.Evaluate(null!, 1f, 0f));
    }

    // ---------------------------------------------------------------- scene resolution: first enabled wins

    [Fact]
    public void ResolveActiveFindsTheFirstEnabledVolume()
    {
        GameObject active = new("with volume");
        Volume wanted = new() { ExposureOverride = true, Exposure = 2f };
        active.AddComponent(wanted);

        GameObject inactive = new("off");
        inactive.SetActive(false);
        inactive.AddComponent(new Volume { ExposureOverride = true, Exposure = 9f });

        GameObject disabledObject = new("disabled");
        disabledObject.AddComponent(new Volume { ExposureOverride = true, Exposure = 7f, Enabled = false });

        Volume.ResolveActive([inactive, disabledObject, active]).Should().BeSameAs(wanted);
        Volume.ResolveActive([inactive, disabledObject]).Should().BeNull();
        Volume.ResolveActive(null).Should().BeNull();
    }

    [Fact]
    public void ResolveForSceneUsesTheActiveVolumeAtFullWeight()
    {
        GameObject gameObject = new("graded");
        gameObject.AddComponent(new Volume
        {
            ExposureOverride = true,
            Exposure = 2.5f,
            BloomThresholdOverride = true,
            BloomThreshold = 0.6f,
        });

        UberSettings settings = VolumeStack.ResolveForScene([gameObject], fallbackExposure: 0.5f, grainTime: 0f);

        settings.Exposure.Should().Be(2.5f);
        settings.BloomThreshold.Should().Be(0.6f);
        settings.Saturation.Should().Be(1f);
    }

    [Fact]
    public void CatalogOffersVolume()
    {
        ComponentCatalog.Find("Volume")!.ComponentType.Should().Be(typeof(Volume));
    }
}
