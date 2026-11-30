using Overcore.Animation;

namespace OvercoreEditor.Inspectors;

/// <summary>
/// The mapping editor's logic (docs/avatar.md §6): a human description under correction — auto-mapped by the
/// importer's proposal, adjusted bone by bone against the skeleton's rows, checked by the avatar rules, and
/// written out as an `.avatar`. The ImGui view above it is thin on purpose, so everything here is testable.
/// </summary>
public sealed class AvatarMappingEditor
{
    public AvatarMappingEditor(HumanDescription? description = null)
    {
        Description = description ?? new HumanDescription();
    }

    /// <summary>The mapping under correction.</summary>
    public HumanDescription Description { get; private set; }

    /// <summary>The name the avatar is built under.</summary>
    public string AvatarName { get; set; } = "Avatar";

    /// <summary>Every skeleton row name an assignment can name.</summary>
    public IReadOnlyList<string> RowNames
    {
        get
        {
            List<string> names = new(Description.Skeleton.Count);

            foreach (SkeletonBone row in Description.Skeleton)
            {
                names.Add(row.Name);
            }

            return names;
        }
    }

    /// <summary>
    /// Re-runs the importer's name heuristics over the rows, replacing the human list — the "auto-map" button.
    /// </summary>
    public void AutoMap() => Description = HumanoidAutoMapper.Propose(Description.Skeleton);

    /// <summary>Points a human bone at a skeleton row. False when the row is not in the skeleton.</summary>
    public bool Assign(HumanBodyBones bone, string skeletonBoneName)
    {
        bool knownRow = false;

        foreach (SkeletonBone row in Description.Skeleton)
        {
            if (string.Equals(row.Name, skeletonBoneName, StringComparison.Ordinal))
            {
                knownRow = true;
                break;
            }
        }

        if (!knownRow)
        {
            return false;
        }

        foreach (HumanBone human in Description.Human)
        {
            if (human.HumanName == bone)
            {
                human.BoneName = skeletonBoneName;
                return true;
            }
        }

        Description.Human.Add(new HumanBone { HumanName = bone, BoneName = skeletonBoneName });
        return true;
    }

    /// <summary>Unmaps a human bone; false when it was not mapped.</summary>
    public bool Clear(HumanBodyBones bone)
    {
        for (int index = 0; index < Description.Human.Count; index++)
        {
            if (Description.Human[index].HumanName == bone)
            {
                Description.Human.RemoveAt(index);
                return true;
            }
        }

        return false;
    }

    /// <summary>The row a human bone is mapped to, or empty when it is not.</summary>
    public string GetAssignment(HumanBodyBones bone)
    {
        foreach (HumanBone human in Description.Human)
        {
            if (human.HumanName == bone)
            {
                return human.BoneName;
            }
        }

        return string.Empty;
    }

    /// <summary>What the avatar rules say about the mapping as it stands.</summary>
    public AvatarBuildResult Validate() => Avatar.BuildHumanAvatar(Description, AvatarName);

    /// <summary>Writes the mapping as an `.avatar` file, plus its `.meta` sidecar.</summary>
    public void Save(string filePath) => AvatarAsset.Save(filePath, Description);

    /// <summary>Replaces the mapping with one read from an `.avatar` file.</summary>
    public void Load(string filePath) => Description = AvatarAsset.Load(filePath);

    /// <summary>
    /// A copy of a description — the mapping editor corrects a copy, never the live avatar's own description.
    /// </summary>
    public static HumanDescription Copy(HumanDescription source)
    {
        ArgumentNullException.ThrowIfNull(source);

        HumanDescription copy = new()
        {
            UpperArmTwist = source.UpperArmTwist,
            LowerArmTwist = source.LowerArmTwist,
            UpperLegTwist = source.UpperLegTwist,
            LowerLegTwist = source.LowerLegTwist,
            ArmStretch = source.ArmStretch,
            LegStretch = source.LegStretch,
            FeetSpacing = source.FeetSpacing,
            HasTranslationDoF = source.HasTranslationDoF,
            RootMotionBoneName = source.RootMotionBoneName,
        };

        foreach (HumanBone human in source.Human)
        {
            copy.Human.Add(new HumanBone
            {
                HumanName = human.HumanName,
                BoneName = human.BoneName,
                Limit = new HumanLimit
                {
                    UseDefaultValues = human.Limit.UseDefaultValues,
                    Min = human.Limit.Min,
                    Max = human.Limit.Max,
                    Length = human.Limit.Length,
                    Axis = human.Limit.Axis,
                },
            });
        }

        foreach (SkeletonBone row in source.Skeleton)
        {
            copy.Skeleton.Add(new SkeletonBone
            {
                Name = row.Name,
                Position = row.Position,
                Rotation = row.Rotation,
                Scale = row.Scale,
            });
        }

        return copy;
    }
}
