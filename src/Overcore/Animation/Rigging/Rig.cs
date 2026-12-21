namespace Overcore.Components;

/// <summary>
/// A weight layer over the rig constraints under it — Unity Animation Rigging's rig layer. Put one on a
/// character (or on a limb) and every constraint at or below it inherits its <see cref="Weight"/>:
/// zero mutes the rig under it, one passes it through, anything between blends it. The nearest
/// ancestor layer wins, so a whole-body layer can sit over a per-limb one.
/// </summary>
/// <remarks>
/// A layer carries no solver of its own; it is the multiplier a <see cref="RigBuilder"/> reads when it
/// folds a constraint's effective weight together. With no ancestor layer the multiplier is one.
/// </remarks>
public sealed class Rig : Component
{
    private float _weight = 1f;

    /// <summary>The layer's multiplier: how much of every constraint beneath it reaches the pose.</summary>
    public float Weight
    {
        get => _weight;
        set
        {
            if (float.IsFinite(value))
            {
                _weight = Math.Clamp(value, 0f, 1f);
            }
        }
    }
}
