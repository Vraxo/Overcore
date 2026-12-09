using Overcore.Components;

namespace Overcore.Core.Physics;

/// <summary>
/// Layer collision policy: which physics layers may collide or trigger with each other.
/// </summary>
internal static class PhysicsLayerMatrix
{
    internal static readonly bool[,] IgnoredLayers = new bool[Layers.Count, Layers.Count];

    /// <summary>
    /// Stops two layers from colliding, Unity's <c>Physics.IgnoreLayerCollision</c>: contacts between them are
    /// never solved, and trigger overlaps are never reported.
    /// </summary>
    /// <param name="layer1">One layer, 0 to 31.</param>
    /// <param name="layer2">The other layer.</param>
    /// <param name="ignore">True to let them pass through each other, false to let them collide again.</param>
    public static void IgnoreLayerCollision(int layer1, int layer2, bool ignore = true)
    {
        if (layer1 is < 0 or >= Layers.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(layer1), layer1, "A layer is a number from 0 to 31.");
        }

        if (layer2 is < 0 or >= Layers.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(layer2), layer2, "A layer is a number from 0 to 31.");
        }

        IgnoredLayers[layer1, layer2] = ignore;
        IgnoredLayers[layer2, layer1] = ignore;
    }

    /// <summary>True when two layers have been told to pass through each other — Unity's <c>GetIgnoreLayerCollision</c>.</summary>
    /// <param name="layer1">One layer, 0 to 31.</param>
    /// <param name="layer2">The other layer.</param>
    public static bool GetIgnoreLayerCollision(int layer1, int layer2) =>
        IgnoredLayers[layer1, layer2];

    /// <summary>True when two colliders may touch at all, as far as their layers are concerned.</summary>
    /// <param name="a">One collider.</param>
    /// <param name="b">The other collider.</param>
    internal static bool LayersInteract(Collider a, Collider b) =>
        !IgnoredLayers[PhysicsQueryHelpers.LayerOf(a), PhysicsQueryHelpers.LayerOf(b)];

    /// <summary>Puts the layer switches back to how a new world starts: everything collides with everything.</summary>
    public static void ResetLayers()
    {
        Array.Clear(IgnoredLayers);
    }
}
