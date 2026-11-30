using AwesomeAssertions;
using Overcore.Animation;
using OvercoreEditor.Inspectors;
using Xunit;

namespace OvercoreEditor.Tests.Editor;

/// <summary>
/// The inspector's mapping editor (docs/avatar.md §6): a `.avatar` mapping corrected by buttons and fields
/// instead of by hand in YAML — assign, clear, auto-map, validate, save, and read back.
/// </summary>
public class AvatarMappingEditorTests
{
    [Fact]
    public void AssignReadAndClearRoundTripTheMapping()
    {
        AvatarMappingEditor editor = new();
        editor.Description.Skeleton.Add(new SkeletonBone { Name = "Rig/Hips" });
        editor.Description.Skeleton.Add(new SkeletonBone { Name = "Rig/Spine" });

        editor.Assign(HumanBodyBones.Hips, "Rig/Hips").Should().BeTrue();
        editor.GetAssignment(HumanBodyBones.Hips).Should().Be("Rig/Hips");

        // Reassignment replaces the mapping rather than mapping the bone twice.
        editor.Assign(HumanBodyBones.Hips, "Rig/Spine").Should().BeTrue();
        editor.GetAssignment(HumanBodyBones.Hips).Should().Be("Rig/Spine");
        editor.Description.Human.Should().HaveCount(1);

        // A row the skeleton does not have is refused.
        editor.Assign(HumanBodyBones.Spine, "Rig/Missing").Should().BeFalse();
        editor.GetAssignment(HumanBodyBones.Spine).Should().BeEmpty();

        editor.Clear(HumanBodyBones.Hips).Should().BeTrue();
        editor.GetAssignment(HumanBodyBones.Hips).Should().BeEmpty();
        editor.Clear(HumanBodyBones.Hips).Should().BeFalse();
    }

    [Fact]
    public void AutoMapReadsTheNamesAndValidateAgrees()
    {
        AvatarMappingEditor editor = new() { AvatarName = "Hero" };

        foreach (SkeletonBone row in MinimalMixamoRows())
        {
            editor.Description.Skeleton.Add(row);
        }

        editor.AutoMap();

        editor.GetAssignment(HumanBodyBones.Hips).Should().Be("Rig/mixamorig:Hips");
        editor.GetAssignment(HumanBodyBones.LeftUpperLeg).Should().Be("Rig/mixamorig:Hips/mixamorig:LeftUpLeg");
        editor.GetAssignment(HumanBodyBones.RightLowerArm).Should().Be("Rig/mixamorig:Hips/mixamorig:Spine/mixamorig:RightArm/mixamorig:RightForeArm");

        AvatarBuildResult result = editor.Validate();
        result.IsHuman.Should().BeTrue(string.Join("; ", result.Errors));
    }

    [Fact]
    public void ValidateReportsTheRules_WhenTheMappingIsPartial()
    {
        AvatarMappingEditor editor = new();
        editor.Description.Skeleton.Add(new SkeletonBone { Name = "Rig/Hips" });
        editor.Assign(HumanBodyBones.Hips, "Rig/Hips");

        AvatarBuildResult result = editor.Validate();

        result.IsHuman.Should().BeFalse();
        result.Avatar.Should().BeNull();
        result.Errors.Should().Contain(error => error.Contains("required bone"));
    }

    [Fact]
    public void SaveAndLoadRoundTripTheMapping()
    {
        string directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(directory);

        try
        {
            string path = Path.Combine(directory, "Hero.avatar");

            AvatarMappingEditor writer = new() { AvatarName = "Hero" };

            foreach (SkeletonBone row in MinimalMixamoRows())
            {
                writer.Description.Skeleton.Add(row);
            }

            writer.AutoMap();
            writer.Save(path);

            AvatarMappingEditor reader = new();
            reader.Load(path);

            reader.GetAssignment(HumanBodyBones.Hips).Should().Be("Rig/mixamorig:Hips");
            reader.GetAssignment(HumanBodyBones.LeftFoot).Should().Be("Rig/mixamorig:Hips/mixamorig:LeftUpLeg/mixamorig:LeftLeg/mixamorig:LeftFoot");
            reader.Description.Skeleton.Should().HaveCount(writer.Description.Skeleton.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CopyLeavesTheSourceUntouched()
    {
        HumanDescription source = new() { FeetSpacing = 0.1f, RootMotionBoneName = "Rig/mixamorig:Hips" };

        foreach (SkeletonBone row in MinimalMixamoRows())
        {
            source.Skeleton.Add(row);
        }

        source.Human.Add(new HumanBone { HumanName = HumanBodyBones.Hips, BoneName = "Rig/mixamorig:Hips" });

        HumanDescription copy = AvatarMappingEditor.Copy(source);

        copy.FeetSpacing.Should().Be(0.1f);
        copy.RootMotionBoneName.Should().Be("Rig/mixamorig:Hips");
        copy.Skeleton.Should().HaveCount(15);
        copy.Human.Should().HaveCount(1);

        // The copy's lists are independent: correcting the copy leaves the live description alone.
        copy.Human[0].BoneName = "Rig/Other";
        copy.Skeleton[0].Name = "Rig/Other";
        source.Human[0].BoneName.Should().Be("Rig/mixamorig:Hips");
        source.Skeleton[0].Name.Should().Be("Rig/mixamorig:Hips");
    }

    /// <summary>The minimal fifteen-bone humanoid, named the Mixamo way and nested the way a rig nests.</summary>
    private static List<SkeletonBone> MinimalMixamoRows()
    {
        List<SkeletonBone> rows = [];
        const string hips = "Rig/mixamorig:Hips";
        const string spine = hips + "/mixamorig:Spine";

        rows.Add(new SkeletonBone { Name = hips });
        rows.Add(new SkeletonBone { Name = spine });
        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:Head" });

        rows.Add(new SkeletonBone { Name = hips + "/mixamorig:LeftUpLeg" });
        rows.Add(new SkeletonBone { Name = hips + "/mixamorig:LeftUpLeg/mixamorig:LeftLeg" });
        rows.Add(new SkeletonBone { Name = hips + "/mixamorig:LeftUpLeg/mixamorig:LeftLeg/mixamorig:LeftFoot" });

        rows.Add(new SkeletonBone { Name = hips + "/mixamorig:RightUpLeg" });
        rows.Add(new SkeletonBone { Name = hips + "/mixamorig:RightUpLeg/mixamorig:RightLeg" });
        rows.Add(new SkeletonBone { Name = hips + "/mixamorig:RightUpLeg/mixamorig:RightLeg/mixamorig:RightFoot" });

        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:LeftArm" });
        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:LeftArm/mixamorig:LeftForeArm" });
        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:LeftArm/mixamorig:LeftForeArm/mixamorig:LeftHand" });

        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:RightArm" });
        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:RightArm/mixamorig:RightForeArm" });
        rows.Add(new SkeletonBone { Name = spine + "/mixamorig:RightArm/mixamorig:RightForeArm/mixamorig:RightHand" });

        return rows;
    }
}
