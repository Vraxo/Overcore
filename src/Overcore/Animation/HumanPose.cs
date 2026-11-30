using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// One frame of muscle space: the 55 muscle values every rig agrees on, plus the root motion that travels with
/// them. The thing a clip retargets <i>through</i>, and the thing <see cref="MuscleSpace"/> converts to and from a
/// hierarchy pose.
/// </summary>
/// <remarks>
/// <para>
/// A muscle value is quarter-turns on its DoF's axis: <c>0</c> is the T-pose, <c>1</c> is a 90° rotation toward the
/// muscle's positive extreme, clamped to the range <see cref="Avatar.GetMuscleRange"/> resolves. The 55 values are
/// laid out by <see cref="HumanTrait"/> — a rig's pose is always this wide, mapped or not; a muscle whose bone is
/// unmapped simply holds zero and changes nothing.
/// </para>
/// <para>
/// <see cref="DeltaPosition"/>/<see cref="DeltaRotation"/> are the root motion extracted with the frame
/// (<c>docs/avatar.md</c> §7). Muscle space fills them in when root motion lands; until then they are the identity
/// and extract clears them.
/// </para>
/// </remarks>
public sealed class HumanPose
{
    private readonly float[] _muscles = new float[HumanTrait.MuscleCount];

    /// <summary>The number of muscle values, <see cref="HumanTrait.MuscleCount"/>.</summary>
    public int MuscleCount => _muscles.Length;

    /// <summary>
    /// One muscle value, in quarter-turns.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <c>0</c>..<c>HumanTrait.MuscleCount - 1</c>.</exception>
    public float this[int muscle]
    {
        get
        {
            ValidateMuscle(muscle);
            return _muscles[muscle];
        }
        set
        {
            ValidateMuscle(muscle);
            _muscles[muscle] = value;
        }
    }

    /// <summary>
    /// The root translation that travels with this frame: the root-motion bone's offset from its T-pose position.
    /// Extract fills it (<c>docs/avatar.md</c> §7), and it is what the retargeter re-keys and the animator turns
    /// into per-frame root motion.
    /// </summary>
    public Vector3 DeltaPosition { get; set; }

    /// <summary>
    /// The body-facing rotation that travels with this frame: the root-motion bone's rotation past its T-pose
    /// rotation, in the T-pose's frame — the turn a retargeted rig re-plies around its own T-pose.
    /// </summary>
    public Quaternion DeltaRotation { get; set; } = Quaternion.Identity;

    /// <summary>Every muscle to zero — the T-pose — and the deltas to their identity.</summary>
    public void Clear()
    {
        Array.Clear(_muscles);
        DeltaPosition = Vector3.Zero;
        DeltaRotation = Quaternion.Identity;
    }

    /// <summary>
    /// Clamps every muscle to the range <paramref name="avatar"/> resolves for it, the step extract and apply both
    /// take so a value can never aim a joint past its limits.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A muscle index is out of range.</exception>
    public void ClampTo(Avatar avatar)
    {
        ArgumentNullException.ThrowIfNull(avatar);

        for (int muscle = 0; muscle < _muscles.Length; muscle++)
        {
            avatar.GetMuscleRange(muscle, out float min, out float max);
            _muscles[muscle] = Math.Clamp(_muscles[muscle], min, max);
        }
    }

    private static void ValidateMuscle(int muscle)
    {
        if (muscle < 0 || muscle >= HumanTrait.MuscleCount)
        {
            throw new ArgumentOutOfRangeException(nameof(muscle), muscle, "A muscle index must be in range 0..54.");
        }
    }
}
