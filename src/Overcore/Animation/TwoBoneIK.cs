using System.Numerics;

namespace Overcore.Animation;

/// <summary>Where a two-bone chain's middle joint lands, and by how much the limb stretched to get there.</summary>
public readonly record struct TwoBoneIKSolution(Vector3 MidPosition, float Scale);

/// <summary>
/// The two-bone solver: where a limb's elbow or knee must sit so the hand or foot lands on its goal — the piece
/// Unity's retargeting ships without, and the reason the whole FinalIK ecosystem exists
/// (<c>docs/avatar.md</c> §8).
/// </summary>
/// <remarks>
/// The bend plane comes from the pole hint when there is one — the knee points at the hint, the elbow away from
/// it — and otherwise keeps the plane the chain is already bent in. A target past the limb's reach straightens it
/// toward the target; <c>stretch</c> (ArmStretch/LegStretch) lets the limb grow by up to that fraction to close
/// the last of the gap.
/// </remarks>
public static class TwoBoneIK
{
    /// <summary>
    /// Solves the chain <paramref name="rootPosition"/> → <paramref name="midPosition"/> →
    /// <paramref name="endPosition"/> onto <paramref name="target"/>, bending toward <paramref name="hint"/>.
    /// The end lands exactly on the target when the chain can reach it — bones and stretch included.
    /// </summary>
    public static TwoBoneIKSolution Solve(
        Vector3 rootPosition,
        Vector3 midPosition,
        Vector3 endPosition,
        Vector3 target,
        Vector3? hint,
        float stretch)
    {
        float upperLength = Vector3.Distance(rootPosition, midPosition);
        float lowerLength = Vector3.Distance(midPosition, endPosition);

        if (upperLength < 1e-6f || lowerLength < 1e-6f)
        {
            return new TwoBoneIKSolution(midPosition, 1f);
        }

        Vector3 toTarget = target - rootPosition;
        float distance = toTarget.Length();

        if (distance < 1e-6f)
        {
            return new TwoBoneIKSolution(midPosition, 1f);
        }

        // Stretch grows the bones only past their reach; a closer target keeps their lengths and simply folds.
        float reach = upperLength + lowerLength;
        float scale = distance > reach
            ? MathF.Min(distance / reach, 1f + MathF.Max(stretch, 0f))
            : 1f;
        float upper = upperLength * scale;
        float lower = lowerLength * scale;

        Vector3 targetDirection = toTarget / distance;
        float along = MathF.Min(distance, upper + lower - 1e-5f);

        Vector3 bendDirection = BendDirection(midPosition, rootPosition, targetDirection, hint);

        float cosine = Math.Clamp(
            ((upper * upper) + (along * along) - (lower * lower)) / (2f * upper * along),
            -1f,
            1f);
        float sine = MathF.Sqrt(MathF.Max(0f, 1f - (cosine * cosine)));

        Vector3 mid = rootPosition
            + (targetDirection * (upper * cosine))
            + (bendDirection * (upper * sine));

        return new TwoBoneIKSolution(mid, scale);
    }

    /// <summary>The unit direction the middle joint bends toward: the hint's side, else the current bend's.</summary>
    private static Vector3 BendDirection(Vector3 midPosition, Vector3 rootPosition, Vector3 targetDirection, Vector3? hint)
    {
        Vector3 reference = hint ?? midPosition;
        Vector3 perpendicular = (reference - rootPosition)
            - (targetDirection * Vector3.Dot(reference - rootPosition, targetDirection));

        if (perpendicular.LengthSquared() > 1e-10f)
        {
            return Vector3.Normalize(perpendicular);
        }

        // The chain points straight at its reference: any perpendicular will do to keep the plane defined.
        Vector3 fallback = MathF.Abs(targetDirection.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        perpendicular = fallback - (targetDirection * Vector3.Dot(fallback, targetDirection));

        return Vector3.Normalize(perpendicular);
    }
}
