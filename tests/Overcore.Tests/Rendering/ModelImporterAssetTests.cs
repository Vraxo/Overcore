using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Import writes what it found as assets (docs/animation.md §6): the <c>&lt;Model&gt;.skeletons.yaml</c> export
/// and one <c>&lt;Model&gt;@&lt;Clip&gt;.anim</c> per clip, next to the model, guids intact across re-imports.
/// </summary>
public class ModelImporterAssetTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public ModelImporterAssetTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string PathFor(string name) => Path.Combine(_directory, name);

    [Fact]
    public void WriteAssets_WritesTheSkeletonsExportAndSiblingClipFiles()
    {
        ImportedModel model = BuildImport();

        IReadOnlyList<string> written = ModelAssetWriter.WriteAssets(model, model.SourcePath);

        written.Should().Equal(
            PathFor("Hero.skeletons.yaml"),
            PathFor("Hero@Run.anim"));

        File.Exists(written[0]).Should().BeTrue();
        File.Exists(written[1]).Should().BeTrue();

        // The skeletons export names bones by node path — the addressing the curves use.
        List<SkeletonData> skeletons = SkeletonAsset.Load(written[0]);
        skeletons.Should().HaveCount(1);
        skeletons[0].Name.Should().Be("Rig");
        skeletons[0].Bones.Should().Equal("Armature/Hips");

        AnimationClip loadedClip = AnimationClipAsset.Load(written[1]);
        loadedClip.Name.Should().Be("Run");
        loadedClip.Curves.Should().HaveCount(1);
        loadedClip.Curves[0].BonePath.Should().Be("Hips");

        AssetMeta.TryGet(written[0], out string skeletonsGuid).Should().BeTrue();
        skeletonsGuid.Should().NotBeEmpty();
        AssetMeta.TryGet(written[1], out string clipGuid).Should().BeTrue();
        clipGuid.Should().NotBeEmpty();
    }

    [Fact]
    public void ReimportOverwritesTheFilesAndKeepsTheirGuids()
    {
        ImportedModel model = BuildImport();
        IReadOnlyList<string> written = ModelAssetWriter.WriteAssets(model, model.SourcePath);

        AssetMeta.TryGet(written[1], out string clipGuid).Should().BeTrue();

        // The model is re-imported with a longer walk: same files, new contents, same identities.
        model.Clips["Run"].Length = 2f;
        IReadOnlyList<string> again = ModelAssetWriter.WriteAssets(model, model.SourcePath);

        again.Should().Equal(written);
        AssetMeta.GetOrCreate(again[1]).Should().Be(clipGuid, "re-import keeps the guid a scene references by");
        AnimationClipAsset.Load(again[1]).Length.Should().BeApproximately(2f, 1e-5f);
    }

    /// <summary>One skeleton, one clip, and the node paths the importer would have built.</summary>
    private ImportedModel BuildImport()
    {
        GameObject armature = new("Armature");
        GameObject hips = new("Hips");
        hips.Transform.Parent = armature.Transform;
        hips.Transform.Position = new Vector3(0f, 1f, 0f);

        Skeleton skeleton = new() { Name = "Rig", RootBone = armature };
        skeleton.AddBone(hips, Matrix4x4.CreateTranslation(0f, -1f, 0f));

        AnimationClip clip = new("Run") { Length = 1f };
        AnimationCurve curve = new("Hips", AnimationProperty.LocalPosition, AnimationAxis.Z);
        curve.AddKey(0f, 0f);
        curve.AddKey(1f, 2f);
        clip.AddCurve(curve);

        ImportedModel model = new() { SourcePath = PathFor("Hero.glb") };
        model.ObjectsByPath["Armature"] = new ImportedObject(armature, 0);
        model.ObjectsByPath["Armature/Hips"] = new ImportedObject(hips, 1);
        model.Skeletons["Rig"] = skeleton;
        model.Clips["Run"] = clip;

        return model;
    }
}
