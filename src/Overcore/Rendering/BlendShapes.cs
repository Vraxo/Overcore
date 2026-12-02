using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Morph-target deformation: a vertex's base position plus the weighted deltas, glTF's blend-shape math.
/// </summary>
/// <remarks>
/// This is the one place the deformation is computed, shared by every backend and pinned by tests without a
/// graphics context. Weights are 0..1 fractions (glTF's unit): the vertex lands at
/// <c>base + Σ weightₜ × deltaₜ</c>, and a negative or over-one weight is honored exactly as written — a
/// script may overdrive a shape, and clamping here would hide it.
/// </remarks>
public static class BlendShapes
{
    /// <summary>
    /// The morphed position of one vertex: <paramref name="basePosition"/> plus every target's delta scaled by
    /// its weight. Targets or weights beyond what the lists hold contribute nothing.
    /// </summary>
    public static Vector3 MorphPosition(
        Vector3 basePosition,
        IReadOnlyList<MorphTarget> targets,
        IReadOnlyList<float> weights,
        int vertexIndex)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(weights);

        if (targets.Count == 0 || weights.Count == 0 || vertexIndex < 0)
        {
            return basePosition;
        }

        Vector3 position = basePosition;

        for (int target = 0; target < targets.Count && target < weights.Count; target++)
        {
            float weight = weights[target];

            if (weight == 0f || !float.IsFinite(weight))
            {
                continue;
            }

            Vector3[] deltas = targets[target].PositionDeltas;

            if (vertexIndex < deltas.Length)
            {
                position += deltas[vertexIndex] * weight;
            }
        }

        return position;
    }

    /// <summary>
    /// Morphs every vertex into <paramref name="destination"/>. The destination must hold at least as many
    /// entries as <paramref name="basePositions"/>.
    /// </summary>
    public static void Apply(
        IReadOnlyList<Vector3> basePositions,
        IReadOnlyList<MorphTarget> targets,
        IReadOnlyList<float> weights,
        Vector3[] destination)
    {
        ArgumentNullException.ThrowIfNull(basePositions);
        ArgumentNullException.ThrowIfNull(destination);

        if (destination.Length < basePositions.Count)
        {
            throw new ArgumentException(
                $"The destination holds {destination.Length} positions but the mesh has {basePositions.Count} vertices.",
                nameof(destination));
        }

        for (int vertex = 0; vertex < basePositions.Count; vertex++)
        {
            destination[vertex] = MorphPosition(basePositions[vertex], targets, weights, vertex);
        }
    }
}
