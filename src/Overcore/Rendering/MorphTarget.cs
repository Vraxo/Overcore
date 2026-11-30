using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// One glTF morph target (blend shape): the offset every vertex takes at full weight — the file's
/// <c>targets[i]</c>, POSITION deltas only.
/// </summary>
/// <remarks>
/// Normals and tangents are not carried yet: a target with <c>NORMAL</c>/<c>TANGENT</c> deltas imports with a
/// warning and its position deltas alone. The weights that drive a target live on the <see cref="SkinnedMesh"/>
/// of the object the mesh is on, as 0..1 fractions — glTF's unit, not Unity's 0..100 percent.
/// </remarks>
public sealed class MorphTarget
{
    /// <param name="name">The target's name (glTF <c>extras.targetNames</c>), or <c>Target N</c> when unnamed.</param>
    /// <param name="positionDeltas">One delta per mesh vertex, in vertex order.</param>
    public MorphTarget(string name, Vector3[] positionDeltas)
    {
        Name = name ?? string.Empty;
        PositionDeltas = positionDeltas ?? throw new ArgumentNullException(nameof(positionDeltas));
    }

    public string Name { get; }

    /// <summary>One position offset per mesh vertex. A missing delta is the zero offset.</summary>
    public Vector3[] PositionDeltas { get; }
}
