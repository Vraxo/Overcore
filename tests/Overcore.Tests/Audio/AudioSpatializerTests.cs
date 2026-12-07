using AwesomeAssertions;
using Overcore.Audio;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Audio;

public sealed class AudioSpatializerTests
{
    [Fact]
    public void RolloffModes_MatchLogarithmicLinearAndCustomCurves()
    {
        AudioSpatializer.EvaluateDistanceAttenuation(0.5f, 1f, 100f, AudioRolloffMode.Logarithmic).Should().Be(1f);
        AudioSpatializer.EvaluateDistanceAttenuation(2f, 1f, 100f, AudioRolloffMode.Logarithmic).Should().BeApproximately(0.5f, 1e-5f);
        AudioSpatializer.EvaluateDistanceAttenuation(4f, 1f, 100f, AudioRolloffMode.Logarithmic).Should().BeApproximately(0.25f, 1e-5f);

        AudioSpatializer.EvaluateDistanceAttenuation(1f, 1f, 11f, AudioRolloffMode.Linear).Should().Be(1f);
        AudioSpatializer.EvaluateDistanceAttenuation(6f, 1f, 11f, AudioRolloffMode.Linear).Should().BeApproximately(0.5f, 1e-5f);
        AudioSpatializer.EvaluateDistanceAttenuation(11f, 1f, 11f, AudioRolloffMode.Linear).Should().Be(0f);
        AudioSpatializer.EvaluateDistanceAttenuation(25f, 1f, 11f, AudioRolloffMode.Linear).Should().Be(0f);

        AudioCurve curve = new();
        curve.AddKey(0f, 1f);
        curve.AddKey(0.5f, 0.8f);
        curve.AddKey(1f, 0f);
        AudioSpatializer.EvaluateDistanceAttenuation(50f, 1f, 100f, AudioRolloffMode.Custom, curve)
            .Should().BeApproximately(0.8f, 1e-4f);
    }

    [Fact]
    public void Panning_PutsRightSourceInRightChannelAndLeftSourceInLeftChannel()
    {
        AudioListenerState listener = AudioListenerState.Default; // Forward = -Z, Right = +X

        AudioSpatialResult rightResult = AudioSpatializer.Compute(listener, MakeInput(new Vector3(10f, 0f, 0f)));
        rightResult.MonoGainR.Should().BeGreaterThan(0.09f);
        rightResult.MonoGainL.Should().BeApproximately(0f, 1e-4f);

        AudioSpatialResult leftResult = AudioSpatializer.Compute(listener, MakeInput(new Vector3(-10f, 0f, 0f)));
        leftResult.MonoGainL.Should().BeGreaterThan(0.09f);
        leftResult.MonoGainR.Should().BeApproximately(0f, 1e-4f);

        AudioSpatialResult frontResult = AudioSpatializer.Compute(listener, MakeInput(new Vector3(0f, 0f, -10f)));
        frontResult.MonoGainL.Should().BeApproximately(frontResult.MonoGainR, 1e-5f);
    }

    [Fact]
    public void Pure2DSource_IgnoresDistanceAndOcclusionAndHonorsPanStereo()
    {
        AudioListenerState listener = AudioListenerState.Default;
        AudioSourceSpatialInput input = MakeInput(
            position: new Vector3(1000f, 0f, 0f),
            spatialBlend: 0f,
            panStereo: -1f,
            occlusionFactor: 1f,
            occlusionVolumeFactor: 0.1f,
            velocity: new Vector3(100f, 0f, 0f));

        AudioSpatialResult result = AudioSpatializer.Compute(listener, input);
        result.MonoGainL.Should().BeApproximately(1f, 1e-5f);
        result.MonoGainR.Should().BeApproximately(0f, 1e-5f);
        result.DopplerPitch.Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void StereoSpread_CollapsesAt0AndSeparatesAt180()
    {
        AudioListenerState listener = AudioListenerState.Default;
        AudioSpatialResult point = AudioSpatializer.Compute(listener, MakeInput(new Vector3(0f, 0f, -1f), spread: 0f));
        // At spread 0° directly ahead, both stereo inputs map equally to L and R.
        point.GainLL.Should().BeApproximately(point.GainLR, 1e-4f);
        point.GainRL.Should().BeApproximately(point.GainRR, 1e-4f);

        AudioSpatialResult wide = AudioSpatializer.Compute(listener, MakeInput(new Vector3(0f, 0f, -1f), spread: 180f));
        // At spread 180° directly ahead, left stays left and right stays right.
        wide.GainLL.Should().BeGreaterThan(0.95f);
        wide.GainLR.Should().BeApproximately(0f, 1e-4f);
        wide.GainRR.Should().BeGreaterThan(0.95f);
        wide.GainRL.Should().BeApproximately(0f, 1e-4f);
    }

    [Fact]
    public void BypassReverbZonesAndIgnoreListenerVolume_WorkAsExpected()
    {
        AudioListenerState quietListener = AudioListenerState.Default with { Volume = 0.2f };

        AudioSpatialResult normal = AudioSpatializer.Compute(quietListener, MakeInput(Vector3.Zero, ignoreListenerVolume: false, bypassReverb: false));
        AudioSpatialResult ignored = AudioSpatializer.Compute(quietListener, MakeInput(Vector3.Zero, ignoreListenerVolume: true, bypassReverb: true));

        ignored.Audibility.Should().BeApproximately(normal.Audibility * 5f, 1e-4f);
        normal.EffectiveReverbSend.Should().BeApproximately(1f, 1e-5f);
        ignored.EffectiveReverbSend.Should().Be(0f);
    }

    private static AudioSourceSpatialInput MakeInput(
        Vector3 position,
        float spatialBlend = 1f,
        float panStereo = 0f,
        float spread = 0f,
        float occlusionFactor = 0f,
        float occlusionVolumeFactor = 0.35f,
        Vector3 velocity = default,
        bool ignoreListenerVolume = false,
        bool bypassReverb = false) => new(
        Position: position,
        Velocity: velocity,
        Volume: 1f,
        SpatialBlend: spatialBlend,
        PanStereo: panStereo,
        SpreadDegrees: spread,
        DopplerLevel: 1f,
        MinDistance: 1f,
        MaxDistance: 500f,
        RolloffMode: AudioRolloffMode.Logarithmic,
        ReverbZoneMix: 1f,
        BypassReverbZones: bypassReverb,
        IgnoreListenerVolume: ignoreListenerVolume,
        OcclusionFactor: occlusionFactor,
        OcclusionVolumeFactor: occlusionVolumeFactor);
}
