using Overcore.Animation;

namespace Overcore.Components;

/// <summary>
/// Marks an object's <see cref="MeshRenderer"/> as deformed by a <see cref="Skeleton"/> — the data an importer
/// produces for a glTF node that names a skin.
/// </summary>
/// <remarks>
/// <para>
/// This is deliberately a component of its own rather than a flag on <see cref="MeshRenderer"/>: the inspector, the
/// scene file and the renderer all ask "is this mesh skinned, and by what?" and a separate component answers that
/// without every mesh paying for a field it never sets.
/// </para>
/// <para>
/// Increment one of the animation layer: the link from mesh to bones exists and is saved, and nothing deforms a
/// vertex yet. The GPU-side palette and the skinning shader are the next increment, and they read this component to
/// find the skeleton they need. Until then a skinned mesh draws at its bind pose, which is exactly what the
/// importer left its bones in.
/// </para>
/// </remarks>
public class SkinnedMesh : Component
{
    public SkinnedMesh()
    {
    }

    public SkinnedMesh(Skeleton skeleton)
    {
        Skeleton = skeleton;
    }

    /// <summary>The bones this mesh follows, or null when the import found no skin for it.</summary>
    public Skeleton? Skeleton { get; set; }

    private readonly List<float> _blendShapeWeights = [];
    private int _blendShapeVersion;

    /// <summary>
    /// The blend-shape weights (morph target weights), in the mesh's morph-target order, as 0..1 fractions —
    /// glTF's unit. Unity's 0..100 percent is a hundred times these. A shorter list than the mesh has targets
    /// means the missing weights are zero.
    /// </summary>
    public IReadOnlyList<float> BlendShapeWeights => _blendShapeWeights;

    public int BlendShapeCount => _blendShapeWeights.Count;

    /// <summary>
    /// Every weight change bumps this, so a renderer can spot a morph without diffing the weights — the same
    /// guard the joint matrices have.
    /// </summary>
    public int BlendShapeVersion => _blendShapeVersion;

    /// <summary>The weight at <paramref name="index"/>, or zero when unset.</summary>
    public float GetBlendShapeWeight(int index) =>
        index >= 0 && index < _blendShapeWeights.Count ? _blendShapeWeights[index] : 0f;

    /// <summary>
    /// Sets one weight. Setting past the end grows the list with zeros, so a mesh that gains a shape needs no
    /// bookkeeping here.
    /// </summary>
    public void SetBlendShapeWeight(int index, float weight)
    {
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "A blend-shape index cannot be negative.");
        }

        while (_blendShapeWeights.Count <= index)
        {
            _blendShapeWeights.Add(0f);
        }

        if (_blendShapeWeights[index] == weight)
        {
            return;
        }

        _blendShapeWeights[index] = weight;
        _blendShapeVersion++;
    }
}
