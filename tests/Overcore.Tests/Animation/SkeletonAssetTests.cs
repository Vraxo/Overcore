using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Core;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The <c>&lt;Model&gt;.skeletons.yaml</c> file (docs/animation.md §6): skeletons as node paths in weight order
/// with their bind-pose inverses — saved, read back whole, and re-bound to a hierarchy by path.
/// </summary>
public class SkeletonAssetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public SkeletonAssetTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PathFor(string name) => Path.Combine(_directory, name);

    [Fact]
    public void SaveAndLoadRoundTripTheSkeletons()
    {
        Matrix4x4 bind = Matrix4x4.CreateTranslation(1f, 2f, 3f) * Matrix4x4.CreateRotationY(0.5f);

        SkeletonData rig = new() { Name = "Rig", RootBone = "Armature/Hips" };
        rig.Bones.Add("Armature/Hips");
        rig.Bones.Add("Armature/Hips/Spine");
        rig.BindPoseInverses.Add(Matrix4x4.Identity);
        rig.BindPoseInverses.Add(bind);

        SkeletonData spare = new() { Name = "Spare" };
        spare.Bones.Add("Other/Bone");
        spare.BindPoseInverses.Add(Matrix4x4.Identity);

        string path = PathFor("Hero.skeletons.yaml");
        SkeletonAsset.Save(path, [rig, spare]);
        File.Exists(path + AssetMeta.Suffix).Should().BeTrue("every asset carries its .meta guid sidecar");

        List<SkeletonData> loaded = SkeletonAsset.Load(path);

        loaded.Should().HaveCount(2);

        loaded[0].Name.Should().Be("Rig");
        loaded[0].RootBone.Should().Be("Armature/Hips");
        loaded[0].Bones.Should().Equal("Armature/Hips", "Armature/Hips/Spine");
        loaded[0].BindPoseInverses.Should().HaveCount(2);
        AssertMatrix(loaded[0].BindPoseInverses[1], bind);

        loaded[1].Name.Should().Be("Spare");
        loaded[1].RootBone.Should().BeEmpty();
        loaded[1].Bones.Should().Equal("Other/Bone");
    }

    [Fact]
    public void TheFileCarriesTheDocumentedShape()
    {
        SkeletonData rig = new() { Name = "Rig" };
        rig.Bones.Add("Armature/Hips");
        rig.BindPoseInverses.Add(Matrix4x4.Identity);

        string path = PathFor("Hero.skeletons.yaml");
        SkeletonAsset.Save(path, [rig]);
        string text = File.ReadAllText(path);

        text.Should().Contain("Skeletons:");
        text.Should().Contain("Bones:");
        text.Should().Contain("BindPoseInverses:");
        text.Should().Contain("Armature/Hips");
    }

    [Fact]
    public void FromCapturesTheSkeletonInWeightOrder_AndBindRebuildsIt()
    {
        GameObject armature = new("Armature");
        GameObject hips = new("Hips");
        hips.Transform.Parent = armature.Transform;
        hips.Transform.Position = new Vector3(0f, 1f, 0f);

        GameObject spine = new("Spine");
        spine.Transform.Parent = hips.Transform;

        Skeleton skeleton = new() { Name = "Rig", RootBone = armature };
        skeleton.AddBone(hips, Matrix4x4.CreateTranslation(0f, -1f, 0f));
        skeleton.AddBone(spine, Matrix4x4.Identity);

        SkeletonData data = SkeletonData.From(skeleton, bone => bone.Name);

        data.Bones.Should().Equal(new[] { "Hips", "Spine" }, "weight order is the file's order");
        data.RootBone.Should().Be("Armature");

        Skeleton rebound = data.Bind(name => name switch
        {
            "Hips" => hips,
            "Spine" => spine,
            "Armature" => armature,
            _ => null,
        });

        rebound.Name.Should().Be("Rig");
        rebound.RootBone.Should().BeSameAs(armature);
        rebound.Bones.Should().Equal(hips, spine);
        rebound.BindPoseInverses[0].M42.Should().BeApproximately(-1f, 1e-6f);
        AssertMatrix(rebound.BindPoseInverses[1], Matrix4x4.Identity);
    }

    [Fact]
    public void BindRefusesAPathThatResolvesToNothing()
    {
        SkeletonData data = new();
        data.Bones.Add("Missing/Bone");
        data.BindPoseInverses.Add(Matrix4x4.Identity);

        Action bind = () => data.Bind(_ => null);

        bind.Should().Throw<InvalidOperationException>().WithMessage("*Missing/Bone*");
    }

    [Fact]
    public void ReimportOverwritesTheFileAndKeepsTheGuid()
    {
        string path = PathFor("Hero.skeletons.yaml");

        SkeletonData first = new() { Name = "Rig" };
        first.Bones.Add("Hips");
        first.BindPoseInverses.Add(Matrix4x4.Identity);
        SkeletonAsset.Save(path, [first]);

        string guid = AssetMeta.GetOrCreate(path);

        SkeletonData second = new() { Name = "Other" };
        second.Bones.Add("Spine");
        second.BindPoseInverses.Add(Matrix4x4.Identity);
        SkeletonAsset.Save(path, [second]);

        AssetMeta.GetOrCreate(path).Should().Be(guid, "re-import overwrites the file and keeps the guid");
        SkeletonAsset.Load(path).Single().Name.Should().Be("Other");
    }

    private static void AssertMatrix(Matrix4x4 actual, Matrix4x4 expected)
    {
        actual.M11.Should().BeApproximately(expected.M11, 1e-6f);
        actual.M12.Should().BeApproximately(expected.M12, 1e-6f);
        actual.M13.Should().BeApproximately(expected.M13, 1e-6f);
        actual.M14.Should().BeApproximately(expected.M14, 1e-6f);
        actual.M21.Should().BeApproximately(expected.M21, 1e-6f);
        actual.M22.Should().BeApproximately(expected.M22, 1e-6f);
        actual.M23.Should().BeApproximately(expected.M23, 1e-6f);
        actual.M24.Should().BeApproximately(expected.M24, 1e-6f);
        actual.M31.Should().BeApproximately(expected.M31, 1e-6f);
        actual.M32.Should().BeApproximately(expected.M32, 1e-6f);
        actual.M33.Should().BeApproximately(expected.M33, 1e-6f);
        actual.M34.Should().BeApproximately(expected.M34, 1e-6f);
        actual.M41.Should().BeApproximately(expected.M41, 1e-6f);
        actual.M42.Should().BeApproximately(expected.M42, 1e-6f);
        actual.M43.Should().BeApproximately(expected.M43, 1e-6f);
        actual.M44.Should().BeApproximately(expected.M44, 1e-6f);
    }
}
