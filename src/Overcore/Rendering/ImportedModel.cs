using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering;

/// <summary>
/// What importing a model produced: a hierarchy, the meshes the file carried, the skeletons its skins described,
/// and the clips its animations described.
/// </summary>
/// <remarks>
/// A model is a hierarchy, not a bag of meshes. Meshes, skeletons and clips are assets: they are data about bones and
/// vertices, and know nothing about the scene they are dropped into.
/// </remarks>
public sealed class ImportedModel
{
    /// <summary>The path the model was read from, as clips record it for re-import.</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>The root objects, in the order the file's scene listed them.</summary>
    public List<GameObject> Roots { get; } = [];

    /// <summary>
    /// Every object the file described, keyed by the node path Unity would show — <c>"Armature/Hips"</c>. This is
    /// also the addressing an animation curve and a bone path use.
    /// </summary>
    public Dictionary<string, ImportedObject> ObjectsByPath { get; } = new(StringComparer.Ordinal);

    /// <summary>Every mesh in the file, keyed by the glTF mesh's name. Built once however many nodes instance it.</summary>
    public Dictionary<string, Components.Mesh> Meshes { get; } = new(StringComparer.Ordinal);

    /// <summary>Skeletons, keyed by the skin's name (or <c>"Skin N"</c> when it has none).</summary>
    public Dictionary<string, Skeleton> Skeletons { get; } = new(StringComparer.Ordinal);

    /// <summary>Clips, keyed by clip name.</summary>
    public Dictionary<string, AnimationClip> Clips { get; } = new(StringComparer.Ordinal);

    /// <summary>Objects built but not reachable from a root — a skin joint the file's scene never lists.</summary>
    public List<GameObject> Orphans { get; } = [];

    /// <summary>
    /// The humanoid auto-mapping proposed for each skinned skeleton, in the file's skin order (docs/avatar.md
    /// §6): what the joints' names said, ready for the inspector's mapping editor to correct.
    /// </summary>
    public List<ImportedHumanoid> HumanoidProposals { get; } = [];

    /// <summary>Why parts of the file were skipped, one readable line each. Empty when the import was complete.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Finds an object by its node path, or null when the path names nothing.</summary>
    public ImportedObject? Find(string nodePath) =>
        ObjectsByPath.TryGetValue(nodePath, out ImportedObject found) ? found : null;
}
