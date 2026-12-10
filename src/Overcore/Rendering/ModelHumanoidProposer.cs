using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>
/// Proposes humanoid avatar mappings for imported skinned skeletons based on bone names.
/// </summary>
internal static class ModelHumanoidProposer
{
    /// <summary>
    /// Auto-maps every skinned skeleton to a human description from its joints' names (docs/avatar.md §6). The
    /// proposal lands on the result whether or not it validates, so the inspector's mapping editor always has a
    /// starting point to correct — Unity's Configure step, minus the ceremony.
    /// </summary>
    internal static void ProposeHumanoids(ImportedModel result)
    {
        Dictionary<GameObject, string> paths = ModelHierarchyImporter.InvertPaths(result);

        foreach ((string name, Skeleton skeleton) in result.Skeletons)
        {
            if (skeleton.BoneCount == 0)
            {
                continue;
            }

            // The rows are named by node path — that is the addressing the avatar resolves bones by — and posed
            // by the imported local transforms, which is the rig's T-pose as the file exported it.
            List<SkeletonBone> rows = new(skeleton.BoneCount);

            foreach (GameObject bone in skeleton.Bones)
            {
                rows.Add(new SkeletonBone
                {
                    Name = paths.TryGetValue(bone, out string? path) ? path : bone.Name,
                    Position = bone.Transform.Position,
                    Rotation = bone.Transform.Rotation,
                });
            }

            result.HumanoidProposals.Add(new ImportedHumanoid(name, rows, HumanoidAutoMapper.Propose(rows)));
        }
    }
}
