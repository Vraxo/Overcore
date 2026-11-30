using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// The twist split: how much of a bone's roll about its own axis stays on it and how much passes down the limb —
/// what <c>HumanDescription</c>'s twist fields distribute (<c>docs/avatar.md</c> §8). A forearm that absorbs its
/// share of the upper arm's twist is a wrist that no longer turns inside-out when the elbow rotates.
/// </summary>
public static class TwistDistribution
{
    /// <summary>The signed angle a rotation turns about <paramref name="axis"/>, its axial part.</summary>
    public static float TwistAngle(Quaternion rotation, Vector3 axis)
    {
        Vector3 unit = Axis(axis);

        if (unit == Vector3.Zero)
        {
            return 0f;
        }

        float projected = (rotation.X * unit.X) + (rotation.Y * unit.Y) + (rotation.Z * unit.Z);

        return 2f * MathF.Atan2(projected, rotation.W);
    }

    /// <summary>
    /// Splits a rotation about the limb axis: <paramref name="keep"/> carries
    /// <c>(1 − fraction)</c> of the twist and <paramref name="passed"/> is the roll of
    /// <paramref name="fraction"/> of it, ready to hand down the chain. The aim — everything not about the
    /// axis — stays put on both sides.
    /// </summary>
    public static void Split(Quaternion rotation, Vector3 axis, float fraction, out Quaternion keep, out Quaternion passed)
    {
        Vector3 unit = Axis(axis);
        float amount = Math.Clamp(fraction, 0f, 1f) * TwistAngle(rotation, axis);

        if (unit == Vector3.Zero || amount == 0f)
        {
            keep = rotation;
            passed = Quaternion.Identity;
            return;
        }

        // The twist is the rotation's left factor, so subtracting part of it is a pre-multiplied un-roll.
        keep = Quaternion.Normalize(Quaternion.Multiply(Quaternion.CreateFromAxisAngle(unit, -amount), rotation));
        passed = Quaternion.CreateFromAxisAngle(unit, amount);
    }

    private static Vector3 Axis(Vector3 axis) =>
        axis.LengthSquared() > 1e-12f ? Vector3.Normalize(axis) : Vector3.Zero;
}
