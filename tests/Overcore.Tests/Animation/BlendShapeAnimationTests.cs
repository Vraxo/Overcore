using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Utils;
using System.Numerics;
using Veldrid;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// Blend shapes through the animation layer (<c>docs/animation.md</c> §2, §6): a curve names its morph target,
/// the pose carries the weight through sampling and blending, and applying the pose writes it onto the mesh's
/// <see cref="SkinnedMesh"/> — the same pipeline transform channels travel.
/// </summary>
public class BlendShapeAnimationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public BlendShapeAnimationTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PathFor(string name) => Path.Combine(_directory, name);

    private static Mesh FaceMesh()
    {
        Mesh mesh = new(
        [
            new Vertex(Vector3.Zero, Vector3.UnitY, new RgbaFloat(1f, 1f, 1f, 1f), Vector2.Zero),
        ],
        [0u]);

        mesh.AddMorphTarget(new MorphTarget("Smile", [new Vector3(0f, 0f, 1f)]));
        mesh.AddMorphTarget(new MorphTarget("Frown", [new Vector3(0f, 0f, -1f)]));
        return mesh;
    }

    [Fact]
    public void BlendShapeCurve_CarriesItsTarget_TransformCurvesDoNot()
    {
        AnimationCurve morph = new("Face", AnimationProperty.BlendShape, AnimationAxis.X, "Smile");
        AnimationCurve position = new("Face", AnimationProperty.LocalPosition, AnimationAxis.X);

        morph.Target.Should().Be("Smile");
        morph.Property.Should().Be(AnimationProperty.BlendShape);
        position.Target.Should().BeEmpty("a transform curve drives no morph target");
    }

    [Fact]
    public void AnimFile_RoundTripsTheTargetRow()
    {
        AnimationClip clip = new("Grin") { Length = 1f };
        AnimationCurve morph = new("Face", AnimationProperty.BlendShape, AnimationAxis.X, "Smile");
        morph.AddKey(0f, 0f);
        morph.AddKey(1f, 1f);
        clip.AddCurve(morph);
        clip.AddCurve(new AnimationCurve("Face", AnimationProperty.LocalPosition, AnimationAxis.Y).TapAddKey());

        string path = PathFor("Grin.anim");
        AnimationClipAsset.Save(path, clip);

        string yaml = File.ReadAllText(path);
        yaml.Should().Contain("Target: Smile", "a blend-shape row names its morph target");
        yaml.Should().Contain("Property: blendShape");

        AnimationClip loaded = AnimationClipAsset.Load(path);
        loaded.Curves.Should().HaveCount(2);
        loaded.Curves[0].Target.Should().Be("Smile");
        loaded.Curves[1].Target.Should().BeEmpty("a transform row writes no Target");
    }

    [Fact]
    public void Pose_CarriesBlendShapeWeights_ThroughBlendCopyAndMask()
    {
        AnimationPose pose = new();
        pose.SetBlendShape("Face", "Smile", 0.8f);

        pose.GetBlendShape("Face", "Smile").Should().Be(0.8f);
        pose.ContainsBlendShape("Face", "Frown").Should().BeFalse();

        pose.Blend("Face", "Smile", 0.4f, 0.5f);
        pose.GetBlendShape("Face", "Smile").Should().BeApproximately(0.6f, 1e-6f, "halfway between 0.8 and 0.4");

        pose.Blend("Face", "Smile", 1f, 0f);
        pose.GetBlendShape("Face", "Smile").Should().BeApproximately(0.6f, 1e-6f, "a zero blend weight changes nothing");

        AnimationPose layer = new();
        layer.SetBlendShape("Face", "Smile", 1f);
        layer.SetBlendShape("Face", "Frown", 1f);
        layer.SetBlendShape("Arm", "Wave", 1f);

        AnimationPose blended = new();
        blended.Blend(layer, 0.5f);
        blended.GetBlendShape("Face", "Frown").Should().BeApproximately(0.5f, 1e-6f, "a pose's channel blends like its transforms");
        blended.GetBlendShape("Arm", "Wave").Should().BeApproximately(0.5f, 1e-6f);

        AnimationPose masked = new();
        masked.Blend(layer, 1f, new HashSet<string> { "Face" });
        masked.ContainsBlendShape("Face", "Frown").Should().BeTrue("the mask gates by the path the target rides on");
        masked.ContainsBlendShape("Arm", "Wave").Should().BeFalse("a masked-out path leaves the weight alone");

        AnimationPose copied = new();
        copied.CopyFrom(layer);
        copied.GetBlendShape("Face", "Smile").Should().Be(1f);

        copied.Clear();
        copied.BlendShapeBindings.Should().BeEmpty();
    }

    [Fact]
    public void ClipSampling_WritesTheWeightIntoThePose()
    {
        AnimationClip clip = new("Grin") { Length = 1f };
        AnimationCurve morph = new("Face", AnimationProperty.BlendShape, AnimationAxis.X, "Smile");
        morph.AddKey(0f, 0f);
        morph.AddKey(1f, 1f);
        clip.AddCurve(morph);

        AnimationPose pose = new();
        clip.Sample(0.5f, pose);

        pose.GetBlendShape("Face", "Smile").Should().BeApproximately(0.5f, 1e-5f, "a linear curve at half time is half weight");

        AnimationPose partial = new();
        clip.Sample(0.5f, partial, 0.25f);
        partial.GetBlendShape("Face", "Smile").Should().BeApproximately(0.125f, 1e-5f, "the clip weight scales the channel");
    }

    [Fact]
    public void ApplyBlendShapesTo_WritesWeightsByTargetName()
    {
        GameObject stage = new("Stage");
        GameObject face = new("Face");
        face.Transform.Parent = stage.Transform;
        face.AddComponent(new MeshRenderer { Mesh = FaceMesh(), MeshName = "Face" });
        SkinnedMesh skinned = face.AddComponent<SkinnedMesh>();

        AnimationPose pose = new();
        pose.SetBlendShape("Face", "Smile", 0.75f);
        pose.SetBlendShape("Face", "Gone", 1f);

        int applied = pose.ApplyBlendShapesTo(stage.Transform, warnOnMissing: false);

        applied.Should().Be(1, "the known target writes and the unknown one is skipped");
        skinned.GetBlendShapeWeight(0).Should().Be(0.75f, "'Smile' is the mesh's first morph target");
        skinned.GetBlendShapeWeight(1).Should().Be(0f, "the skipped target writes nothing");
    }
}

internal static class BlendShapeTestExtensions
{
    /// <summary>Adds one key and hands the curve back, for compact test setup.</summary>
    public static AnimationCurve TapAddKey(this AnimationCurve curve)
    {
        curve.AddKey(0f, 0f);
        return curve;
    }
}
