using Overcore.Components;
using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// A skeleton as data: bone node paths in weight order and their bind-pose inverses — what a
/// <c>&lt;Model&gt;.skeletons.yaml</c> file carries (docs/animation.md §6), so a skeleton can be saved, shared and
/// re-bound to a re-imported hierarchy instead of living only inside one import's scene objects.
/// </summary>
/// <remarks>
/// The paths are the importer's node paths ("Armature/Hips"), the same addressing animation curves use — which is
/// what lets <see cref="Bind"/> walk a hierarchy it has never seen. Bone order is the weight order: index <c>i</c>
/// is the bone a vertex's <c>JOINTS_0</c> calls <c>i</c>.
/// </remarks>
public sealed class SkeletonData
{
    /// <summary>The skeleton's name, usually the skin's.</summary>
    public string Name { get; set; } = "Skeleton";

    /// <summary>The armature root's node path, when the file named one; empty is normal.</summary>
    public string RootBone { get; set; } = string.Empty;

    /// <summary>The bone node paths, in weight order.</summary>
    public List<string> Bones { get; set; } = [];

    /// <summary>The inverse bind matrices, one per bone, in the same order as <see cref="Bones"/>.</summary>
    public List<Matrix4x4> BindPoseInverses { get; set; } = [];

    /// <summary>Captures a live skeleton as data, naming each bone with <paramref name="pathOf"/>.</summary>
    /// <param name="skeleton">The skeleton to capture.</param>
    /// <param name="pathOf">How a bone object is named in the file's addressing.</param>
    public static SkeletonData From(Skeleton skeleton, Func<GameObject, string> pathOf)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(pathOf);

        SkeletonData data = new()
        {
            Name = skeleton.Name,
            RootBone = skeleton.RootBone is null ? string.Empty : pathOf(skeleton.RootBone),
        };

        foreach (GameObject bone in skeleton.Bones)
        {
            data.Bones.Add(pathOf(bone));
        }

        foreach (Matrix4x4 bindPoseInverse in skeleton.BindPoseInverses)
        {
            data.BindPoseInverses.Add(bindPoseInverse);
        }

        return data;
    }

    /// <summary>
    /// Rebuilds the skeleton against a hierarchy <paramref name="resolve"/> can walk — the re-import case: new
    /// objects, same paths.
    /// </summary>
    /// <param name="resolve">Finds the object a node path names.</param>
    /// <exception cref="InvalidOperationException">A path the file names resolves to nothing.</exception>
    public Skeleton Bind(Func<string, GameObject?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);

        Skeleton skeleton = new() { Name = Name };

        if (RootBone.Length > 0)
        {
            skeleton.RootBone = resolve(RootBone) ?? throw Unresolved(RootBone);
        }

        for (int index = 0; index < Bones.Count; index++)
        {
            string path = Bones[index];
            GameObject bone = resolve(path) ?? throw Unresolved(path);

            Matrix4x4 bindPoseInverse = index < BindPoseInverses.Count
                ? BindPoseInverses[index]
                : Matrix4x4.Identity;

            skeleton.AddBone(bone, bindPoseInverse);
        }

        return skeleton;
    }

    private static InvalidOperationException Unresolved(string path) =>
        new($"the skeleton bone '{path}' resolves to nothing in this hierarchy.");
}
