using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// Retargeting: the same motion, authored on one rig, played on another — muscle values travel, local rotations
/// and proportions do not. Assertions are sampled poses and curve keys, never eyeballs.
/// </summary>
public class RetargeterTests
{
    [Fact]
    public void Retarget_KeyesTheTargetsPaths_AndKeepsTheTiming()
    {
        AnimationClip source = new("Walk") { Length = 1f, WrapMode = AnimationWrapMode.Loop };
        KeyPosition(source, "Hips", (0f, new Vector3(0f, 1f, 0f)), (1f, new Vector3(0f, 1.1f, 0f)));
        source.AddEvent(new AnimationEvent("Footstep", 0.5f) { StringParameter = "left", IntParameter = 2, FloatParameter = 0.25f });

        AnimationClip result = Retargeter.Retarget(
            source, Build(HumanoidFixtures.StraightRig()), Build(HumanoidFixtures.TallRig()));

        result.Name.Should().Be("Walk");
        result.Length.Should().Be(1f);
        result.FrameRate.Should().Be(30f);
        result.WrapMode.Should().Be(AnimationWrapMode.Loop);

        result.Curves.Should().Contain(curve =>
            curve.BonePath == "TallHips" && curve.Property == AnimationProperty.LocalPosition && curve.Axis == AnimationAxis.Y);
        result.Curves.Should().NotContain(curve => curve.BonePath == "Hips");

        result.Events.Should().HaveCount(1);
        result.Events[0].Function.Should().Be("Footstep");
        result.Events[0].Time.Should().Be(0.5f);
        result.Events[0].StringParameter.Should().Be("left");
        result.Events[0].IntParameter.Should().Be(2);
        result.Events[0].FloatParameter.Should().BeApproximately(0.25f, 1e-6f);
    }

    [Fact]
    public void Retarget_TransfersTheMuscleNotTheLocalRotation()
    {
        // The thigh muscle carries; the local rotation that produces it on the source rig must not be copied,
        // because the target's thigh sits in a different bone frame.
        Quaternion turn = Quaternion.CreateFromAxisAngle(-Vector3.UnitX, 0.6f);
        AnimationClip source = new("Turn") { Length = 1f };
        KeyRotation(source, "Hips/LeftUpperLeg", (0f, Quaternion.Identity), (1f, turn));

        Avatar sourceAvatar = Build(HumanoidFixtures.StraightRig());
        Avatar targetAvatar = Build(HumanoidFixtures.TallRig());

        AnimationClip result = Retargeter.Retarget(source, sourceAvatar, targetAvatar);

        AnimationPose sourcePose = new();
        AnimationPose targetPose = new();
        source.SampleAt(0.5f, sourcePose);
        result.SampleAt(0.5f, targetPose);

        HumanPose sourceHuman = new();
        HumanPose targetHuman = new();
        MuscleSpace.Extract(sourcePose, sourceAvatar, sourceHuman);
        MuscleSpace.Extract(targetPose, targetAvatar, targetHuman);

        // The muscles — everything the left thigh owns — must come across intact.
        for (int muscle = 21; muscle <= 28; muscle++)
        {
            targetHuman[muscle].Should().BeApproximately(sourceHuman[muscle], 1e-3f);
        }

        // And the local rotation must not be the source's copy: the thigh's T-pose frame differs.
        Quaternion written = targetPose.GetRotation("TallHips/TallLeftUpperLeg");
        Quaternion sourceLocal = sourcePose.GetRotation("Hips/LeftUpperLeg");
        MathF.Abs(Quaternion.Dot(written, sourceLocal)).Should().BeLessThan(0.999f);

        // What is written is exactly what applying the same muscles through the target avatar produces.
        AnimationPose expected = new();
        MuscleSpace.Apply(targetHuman, targetAvatar, expected);
        MathF.Abs(Quaternion.Dot(written, expected.GetRotation("TallHips/TallLeftUpperLeg"))).Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void Retarget_CarriesTheHipsAsTPoseRelative_Stopgap()
    {
        // The hips carry zero muscles, so their motion transfers T-pose-relative — the documented stopgap until
        // root motion lands (docs/avatar.md §6). The bob keeps its source amplitude; the base is the target's.
        AnimationClip source = new("Bob") { Length = 1f };
        KeyPosition(source, "Hips", (0f, new Vector3(0f, 1f, 0f)), (1f, new Vector3(0f, 1.1f, 0f)));
        KeyRotation(source, "Hips", (0f, Quaternion.Identity), (1f, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f)));

        AnimationClip result = Retargeter.Retarget(
            source, Build(HumanoidFixtures.StraightRig()), Build(HumanoidFixtures.TallRig()));

        AnimationPose pose = new();
        result.SampleAt(0f, pose);
        pose.Get("TallHips").Position.Y.Should().BeApproximately(2f, 1e-4f);

        result.SampleAt(1f, pose);
        pose.Get("TallHips").Position.Y.Should().BeApproximately(2.1f, 1e-4f);
        Quaternion expectedRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);
        MathF.Abs(Quaternion.Dot(pose.GetRotation("TallHips"), expectedRotation)).Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void Retarget_DropsWhatTheMusclesCannotCarry()
    {
        // Fingers are mapped bones with zero muscles: the retargeter leaves them for the target's own clips.
        AnimationClip source = new("Point") { Length = 1f };
        KeyRotation(source, "Hips/Spine/LeftUpperArm/LeftLowerArm/LeftHand/LeftIndexProximal",
            (0f, Quaternion.Identity), (1f, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f)));
        KeyRotation(source, "Hips/LeftUpperLeg", (0f, Quaternion.Identity), (1f, Quaternion.CreateFromAxisAngle(-Vector3.UnitX, 0.4f)));

        AnimationClip result = Retargeter.Retarget(
            source, Build(HumanoidFixtures.RigWithFinger()), Build(HumanoidFixtures.RigWithFinger()));

        result.Curves.Should().NotContain(curve => curve.BonePath.Contains("IndexProximal", StringComparison.Ordinal));
        result.Curves.Should().Contain(curve =>
            curve.BonePath == "Hips/LeftUpperLeg" && curve.Property == AnimationProperty.LocalRotation);
    }

    [Fact]
    public void Retarget_KeepsQuaternionSignsContinuous()
    {
        // Two authored keys in opposite hemispheres — the classic baked-export flip. The retargeted keys must not
        // inherit the jump, or evaluation slerps the long way round between them.
        Quaternion second = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 3.1f);

        AnimationClip source = new("Flip") { Length = 0.5f, Interpolation = AnimationInterpolation.Constant };
        KeyRotation(source, "Hips", (0f, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.9f)), (0.5f, Negated(second)));

        foreach (AnimationCurve curve in source.Curves)
        {
            curve.Interpolation = AnimationInterpolation.Constant;
        }

        source.Curves.Should().OnlyContain(curve => curve.Interpolation == AnimationInterpolation.Constant);

        AnimationClip result = Retargeter.Retarget(
            source, Build(HumanoidFixtures.StraightRig()), Build(HumanoidFixtures.TallRig()));

        Quaternion previous = Quaternion.Identity;

        for (int i = 0; i <= 15; i++)
        {
            AnimationPose pose = new();
            result.SampleAt(i / 30f, pose);
            Quaternion rotation = pose.GetRotation("TallHips");
            Quaternion.Dot(previous, rotation).Should().BeGreaterThanOrEqualTo(-1e-6f);
            previous = rotation;
        }
    }

    [Fact]
    public void Retarget_OfAnEmptyClip_StaysEmpty()
    {
        AnimationClip result = Retargeter.Retarget(
            new AnimationClip("Empty"), Build(HumanoidFixtures.StraightRig()), Build(HumanoidFixtures.StraightRig()));

        result.IsEmpty.Should().BeTrue();
    }

    private static Avatar Build(HumanDescription description) => HumanoidFixtures.BuildAvatar(description);

    private static Quaternion Negated(Quaternion q) => new(-q.X, -q.Y, -q.Z, -q.W);

    private static AnimationCurve Curve(string path, AnimationProperty property, AnimationAxis axis, params (float Time, float Value)[] keys)
    {
        AnimationCurve curve = new(path, property, axis);

        foreach ((float time, float value) in keys)
        {
            curve.AddKey(time, value);
        }

        return curve;
    }

    private static void KeyRotation(AnimationClip clip, string path, params (float Time, Quaternion Value)[] keys)
    {
        clip.AddCurve(Curve(path, AnimationProperty.LocalRotation, AnimationAxis.X, [.. keys.Select(key => (key.Time, key.Value.X))]));
        clip.AddCurve(Curve(path, AnimationProperty.LocalRotation, AnimationAxis.Y, [.. keys.Select(key => (key.Time, key.Value.Y))]));
        clip.AddCurve(Curve(path, AnimationProperty.LocalRotation, AnimationAxis.Z, [.. keys.Select(key => (key.Time, key.Value.Z))]));
        clip.AddCurve(Curve(path, AnimationProperty.LocalRotation, AnimationAxis.W, [.. keys.Select(key => (key.Time, key.Value.W))]));
    }

    private static void KeyPosition(AnimationClip clip, string path, params (float Time, Vector3 Value)[] keys)
    {
        clip.AddCurve(Curve(path, AnimationProperty.LocalPosition, AnimationAxis.X, [.. keys.Select(key => (key.Time, key.Value.X))]));
        clip.AddCurve(Curve(path, AnimationProperty.LocalPosition, AnimationAxis.Y, [.. keys.Select(key => (key.Time, key.Value.Y))]));
        clip.AddCurve(Curve(path, AnimationProperty.LocalPosition, AnimationAxis.Z, [.. keys.Select(key => (key.Time, key.Value.Z))]));
    }
}
