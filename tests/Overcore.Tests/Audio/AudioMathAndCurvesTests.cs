using AwesomeAssertions;
using Overcore.Audio;
using Xunit;

namespace Overcore.Tests.Audio;

public sealed class AudioMathAndCurvesTests
{
    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(-6.0206f, 0.5f)]
    [InlineData(-20f, 0.1f)]
    [InlineData(6.0206f, 2f)]
    [InlineData(20f, 10f)]
    public void DecibelsToLinear_MatchesStandardFormula(float db, float expectedLinear)
    {
        AudioMath.DecibelsToLinear(db).Should().BeApproximately(expectedLinear, 0.002f);
    }

    [Fact]
    public void DecibelsFloorAndRoundTrip_BehaveCleanly()
    {
        AudioMath.DecibelsToLinear(AudioMath.MinDecibels).Should().Be(0f);
        AudioMath.DecibelsToLinear(-120f).Should().Be(0f);
        AudioMath.DecibelsToLinear(float.NaN).Should().Be(0f);
        AudioMath.LinearToDecibels(0f).Should().Be(AudioMath.MinDecibels);
        AudioMath.LinearToDecibels(-0.5f).Should().Be(AudioMath.MinDecibels);

        float linear = AudioMath.DecibelsToLinear(-12.5f);
        AudioMath.LinearToDecibels(linear).Should().BeApproximately(-12.5f, 0.001f);
    }

    [Fact]
    public void SemitonePitchConversion_RoundTripsAcrossOctaves()
    {
        AudioMath.SemitonesToPitchRatio(0f).Should().BeApproximately(1f, 1e-5f);
        AudioMath.SemitonesToPitchRatio(12f).Should().BeApproximately(2f, 1e-5f);
        AudioMath.SemitonesToPitchRatio(-12f).Should().BeApproximately(0.5f, 1e-5f);
        AudioMath.PitchRatioToSemitones(2f).Should().BeApproximately(12f, 1e-4f);
        AudioMath.PitchRatioToSemitones(0.5f).Should().BeApproximately(-12f, 1e-4f);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(-0.5f)]
    [InlineData(0f)]
    [InlineData(0.35f)]
    [InlineData(1f)]
    public void ConstantPowerPan_PreservesUnitEnergy(float pan)
    {
        AudioMath.ComputeConstantPowerPan(pan, out float left, out float right);
        float power = (left * left) + (right * right);
        power.Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void ConstantPowerPan_HardLeftCenterAndRight()
    {
        AudioMath.ComputeConstantPowerPan(-1f, out float l, out float r);
        l.Should().BeApproximately(1f, 1e-5f);
        r.Should().BeApproximately(0f, 1e-5f);

        AudioMath.ComputeConstantPowerPan(0f, out l, out r);
        l.Should().BeApproximately(0.70710678f, 1e-5f);
        r.Should().BeApproximately(0.70710678f, 1e-5f);

        AudioMath.ComputeConstantPowerPan(1f, out l, out r);
        l.Should().BeApproximately(0f, 1e-5f);
        r.Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void DopplerPitch_ApproachingRaisesAndRecedingLowers()
    {
        var listenerPos = System.Numerics.Vector3.Zero;
        var sourcePos = new System.Numerics.Vector3(0f, 0f, -20f);

        float approaching = AudioMath.ComputeDopplerPitch(
            listenerPos, System.Numerics.Vector3.Zero,
            sourcePos, new System.Numerics.Vector3(0f, 0f, 34.3f),
            dopplerLevel: 1f, speedOfSound: 343f);
        float receding = AudioMath.ComputeDopplerPitch(
            listenerPos, System.Numerics.Vector3.Zero,
            sourcePos, new System.Numerics.Vector3(0f, 0f, -34.3f),
            dopplerLevel: 1f, speedOfSound: 343f);
        float disabled = AudioMath.ComputeDopplerPitch(
            listenerPos, System.Numerics.Vector3.Zero,
            sourcePos, new System.Numerics.Vector3(0f, 0f, 100f),
            dopplerLevel: 0f, speedOfSound: 343f);

        approaching.Should().BeGreaterThan(1.05f);
        receding.Should().BeLessThan(0.95f);
        disabled.Should().Be(1f);
    }

    [Fact]
    public void ComputePeakAndRms_MatchesStereoWaveforms()
    {
        // Left = constant 0.5, Right = alternating +1/-1 (peak 1, RMS 1).
        float[] stereo = [0.5f, 1f, 0.5f, -1f, 0.5f, 1f, 0.5f, -1f];
        AudioMath.ComputePeakAndRms(stereo, out float pL, out float pR, out float rL, out float rR);
        pL.Should().BeApproximately(0.5f, 1e-5f);
        pR.Should().BeApproximately(1f, 1e-5f);
        rL.Should().BeApproximately(0.5f, 1e-5f);
        rR.Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void AudioCurve_EvaluatesLinearClampsAndRoundTripsPairs()
    {
        AudioCurve curve = AudioCurve.Linear(0f, 1f, 1f, 0f);
        curve.Evaluate(-0.5f).Should().BeApproximately(1f, 1e-5f);
        curve.Evaluate(0f).Should().BeApproximately(1f, 1e-5f);
        curve.Evaluate(0.25f).Should().BeApproximately(0.75f, 1e-5f);
        curve.Evaluate(0.5f).Should().BeApproximately(0.5f, 1e-5f);
        curve.Evaluate(1f).Should().BeApproximately(0f, 1e-5f);
        curve.Evaluate(2f).Should().BeApproximately(0f, 1e-5f);

        AudioCurve multi = new();
        multi.AddKey(1f, 0f);
        multi.AddKey(0f, 1f);
        multi.AddKey(0.5f, 0.25f);
        multi.Evaluate(0.5f).Should().BeApproximately(0.25f, 1e-5f);

        float[] pairs = multi.ToPairArray();
        AudioCurve restored = AudioCurve.FromPairArray(pairs);
        restored.Length.Should().Be(3);
        restored.Evaluate(0f).Should().BeApproximately(1f, 1e-5f);
        restored.Evaluate(0.5f).Should().BeApproximately(0.25f, 1e-5f);
        restored.Evaluate(1f).Should().BeApproximately(0f, 1e-5f);
    }

    [Fact]
    public void SoftClip_RemainsBoundedForExtremeInputs()
    {
        AudioMath.SoftClip(0f).Should().Be(0f);
        AudioMath.SoftClip(10f).Should().BeLessThanOrEqualTo(1f);
        AudioMath.SoftClip(-10f).Should().BeGreaterThanOrEqualTo(-1f);
        AudioMath.SoftClip(float.NaN).Should().Be(0f);
    }
}
