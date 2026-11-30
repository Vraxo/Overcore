using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The `.avatar` asset: a human description round-trips through YAML — including custom limits, bones with no
/// defaults to hide behind, and the T-pose's rotations — and a save writes the `.meta` sidecar every asset gets.
/// </summary>
public class AvatarAssetTests
{
    [Fact]
    public void AnAvatarFile_RoundTripsTheDescription()
    {
        HumanDescription description = HumanoidFixtures.StraightRig();
        description.RootMotionBoneName = "Hips";
        description.HasTranslationDoF = true;
        description.UpperArmTwist = 0.25f;
        description.FeetSpacing = 0.1f;
        description.Human.Find(row => row.HumanName == HumanBodyBones.LeftUpperLeg)!.Limit = new HumanLimit
        {
            UseDefaultValues = false,
            Min = new Vector3(-2f, -1f, -1f),
            Max = new Vector3(2f, 1f, 1f),
            Length = 0.42f,
            Axis = new Vector3(1f, 0f, 0f),
        };

        string path = TempPath();

        try
        {
            AvatarAsset.Save(path, description);
            HumanDescription loaded = AvatarAsset.Load(path);

            loaded.Human.Should().HaveCount(description.Human.Count);
            loaded.Skeleton.Should().HaveCount(description.Skeleton.Count);

            for (int i = 0; i < description.Human.Count; i++)
            {
                loaded.Human[i].HumanName.Should().Be(description.Human[i].HumanName);
                loaded.Human[i].BoneName.Should().Be(description.Human[i].BoneName);
            }

            for (int i = 0; i < description.Skeleton.Count; i++)
            {
                loaded.Skeleton[i].Name.Should().Be(description.Skeleton[i].Name);
                loaded.Skeleton[i].Position.X.Should().BeApproximately(description.Skeleton[i].Position.X, 1e-5f);
                loaded.Skeleton[i].Position.Y.Should().BeApproximately(description.Skeleton[i].Position.Y, 1e-5f);
                loaded.Skeleton[i].Position.Z.Should().BeApproximately(description.Skeleton[i].Position.Z, 1e-5f);
                loaded.Skeleton[i].Rotation.X.Should().BeApproximately(description.Skeleton[i].Rotation.X, 1e-5f);
                loaded.Skeleton[i].Rotation.Y.Should().BeApproximately(description.Skeleton[i].Rotation.Y, 1e-5f);
                loaded.Skeleton[i].Rotation.Z.Should().BeApproximately(description.Skeleton[i].Rotation.Z, 1e-5f);
                loaded.Skeleton[i].Rotation.W.Should().BeApproximately(description.Skeleton[i].Rotation.W, 1e-5f);
            }

            HumanLimit limit = loaded.Human.Find(row => row.HumanName == HumanBodyBones.LeftUpperLeg)!.Limit;
            limit.UseDefaultValues.Should().BeFalse();
            limit.Min.X.Should().BeApproximately(-2f, 1e-5f);
            limit.Max.X.Should().BeApproximately(2f, 1e-5f);
            limit.Length.Should().BeApproximately(0.42f, 1e-5f);
            limit.Axis.X.Should().BeApproximately(1f, 1e-5f);

            loaded.RootMotionBoneName.Should().Be("Hips");
            loaded.HasTranslationDoF.Should().BeTrue();
            loaded.UpperArmTwist.Should().BeApproximately(0.25f, 1e-5f);
            loaded.FeetSpacing.Should().BeApproximately(0.1f, 1e-5f);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".meta");
        }
    }

    [Fact]
    public void Saving_WritesTheDocumentedShape_AndAMetaSidecar()
    {
        string path = TempPath();

        try
        {
            AvatarAsset.Save(path, HumanoidFixtures.StraightRig());

            string text = File.ReadAllText(path);
            text.Should().Contain("Human:");
            text.Should().Contain("Skeleton:");
            text.Should().Contain("BoneName:");
            text.Should().Contain("Rotation: [");

            File.Exists(path + ".meta").Should().BeTrue();
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".meta");
        }
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"overcore-avatar-{Guid.NewGuid():N}.avatar");
}
