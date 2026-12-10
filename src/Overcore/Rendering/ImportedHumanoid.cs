using Overcore.Animation;
using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>
/// The humanoid reading of one imported skeleton (docs/avatar.md §6): the T-pose rows the auto-mapper saw —
/// every joint named by its node path, posed by its imported local transform — and the human description it
/// proposed from the names. A proposal is a starting point; the inspector's mapping editor corrects it.
/// </summary>
/// <param name="SkeletonName">The skin's skeleton this reading is for.</param>
/// <param name="TPose">The joints as T-pose rows, named by node path.</param>
/// <param name="Description">The mapping <see cref="HumanoidAutoMapper"/> proposed from the names.</param>
public sealed record ImportedHumanoid(
    string SkeletonName,
    IReadOnlyList<SkeletonBone> TPose,
    HumanDescription Description)
{
    /// <summary>Builds the avatar this proposal describes — the mapping editor's corrections included.</summary>
    public AvatarBuildResult BuildAvatar(string name) => Avatar.BuildHumanAvatar(Description, name);
}
