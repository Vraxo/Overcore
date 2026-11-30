namespace Overcore.Animation;

/// <summary>
/// Which human bones a layer is allowed to drive — Unity's <c>AvatarMask</c>, in the humanoid form. A mask names
/// human bones, not rig paths, so a controller outlives any one rig: the mask resolves against each avatar at play
/// time.
/// </summary>
/// <remarks>
/// <para>
/// The set is exact: a bone passes when it is in the set, and its human children do not follow — Unity's body-part
/// toggles are separate too. <see cref="IncludeSubtree"/> is the convenience for "this arm, hand and fingers
/// included".
/// </para>
/// <para>
/// Resolution needs an <see cref="Avatar"/>: <see cref="Resolve"/> turns the named bones into the rig's skeleton
/// paths. A mask with no avatar resolves to nothing — an armed mask gates the layer, so a layer with an unresolvable
/// mask drives no bones rather than all of them.
/// </para>
/// </remarks>
public sealed class AvatarMask
{
    private readonly HashSet<HumanBodyBones> _bones = [];
    private readonly List<HumanBodyBones> _order = [];

    /// <summary>The mask's name, for the inspector and the `.controller` file.</summary>
    public string Name { get; set; } = "Mask";

    /// <summary>The masked human bones, in the order they were added.</summary>
    public IReadOnlyList<HumanBodyBones> Bones => _order;

    /// <summary>Whether a human bone passes this mask.</summary>
    public bool Contains(HumanBodyBones bone) => _bones.Contains(bone);

    /// <summary>Adds human bones to the mask and returns it, so a mask can be written as one expression.</summary>
    public AvatarMask Include(params HumanBodyBones[] bones)
    {
        ArgumentNullException.ThrowIfNull(bones);

        foreach (HumanBodyBones bone in bones)
        {
            if (_bones.Add(bone))
            {
                _order.Add(bone);
            }
        }

        return this;
    }

    /// <summary>
    /// Adds a human bone and everything below it in the human hierarchy — a whole arm, a whole leg — and returns
    /// the mask.
    /// </summary>
    public AvatarMask IncludeSubtree(HumanBodyBones bone)
    {
        Include(bone);

        // A bone is below another when walking its parent chain finds the other.
        for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
        {
            HumanBodyBones candidate = (HumanBodyBones)i;

            if (candidate == bone || _bones.Contains(candidate))
            {
                continue;
            }

            HumanBodyBones? parent = HumanTrait.ParentOf(candidate);

            while (parent is not null && parent != bone)
            {
                parent = HumanTrait.ParentOf(parent.Value);
            }

            if (parent == bone)
            {
                Include(candidate);
            }
        }

        return this;
    }

    /// <summary>
    /// The skeleton paths the masked bones resolve to on this avatar. A masked bone the avatar does not map
    /// contributes nothing; a null avatar resolves to the empty set.
    /// </summary>
    public IReadOnlySet<string> Resolve(Avatar? avatar)
    {
        HashSet<string> paths = new(StringComparer.Ordinal);

        if (avatar is null)
        {
            return paths;
        }

        foreach (HumanBodyBones bone in _order)
        {
            if (avatar.TryGetSkeletonPath(bone, out string path))
            {
                paths.Add(path);
            }
        }

        return paths;
    }
}
