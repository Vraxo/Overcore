using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// The solver-space conversions and basis math the joint types share: which way an axis points on a body, and
/// how far the two bodies have twisted about it.
/// </summary>
internal static class JointGeometry
{
    /// <summary>
    /// Converts a world direction into a body-local direction, and a world point into a body-local offset. The
    /// body frame, not the transform origin, is what the solver constrains — see <c>docs/joints.md</c> §1.1.
    /// </summary>
    public static Vector3 ToLocalDirection(Vector3 world, Quaternion bodyRotation) =>
        Vector3.Transform(world, Quaternion.Conjugate(bodyRotation));

    /// <summary>A unit axis, falling back when the author left it zero so the solver never sees a NaN direction.</summary>
    public static Vector3 SafeAxis(Vector3 axis, Vector3 fallback) =>
        axis.LengthSquared() > 1.0e-8f ? Vector3.Normalize(axis) : fallback;

    /// <summary>
    /// A rotation whose Z axis is <paramref name="z"/> — Bepu's twist basis convention (X = 0°, Y = 90°, Z = twist).
    /// Built from one shared world basis on both sides so the measured twist is zero at rest.
    /// </summary>
    public static Quaternion BasisFromZ(Vector3 z)
    {
        z = Vector3.Normalize(z);
        float dot = Vector3.Dot(Vector3.UnitZ, z);
        if (dot > 0.999999f)
        {
            return Quaternion.Identity;
        }

        if (dot < -0.999999f)
        {
            return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        }

        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, z));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(Math.Clamp(dot, -1.0f, 1.0f)));
    }

    /// <summary>
    /// The signed twist angle between two bodies' bases, replicating Bepu's <c>TwistServo</c> measurement so a
    /// hinge's <c>Angle</c> readout matches what the solver enforces. Right-hand positive around the twist axis.
    /// </summary>
    public static float TwistAngle(Quaternion rotationA, Quaternion rotationB, Quaternion basisA, Quaternion basisB)
    {
        Quaternion worldA = rotationA * basisA;
        Quaternion worldB = rotationB * basisB;

        Vector3 ax = Vector3.Transform(Vector3.UnitX, worldA);
        Vector3 ay = Vector3.Transform(Vector3.UnitY, worldA);
        Vector3 az = Vector3.Transform(Vector3.UnitZ, worldA);
        Vector3 bx = Vector3.Transform(Vector3.UnitX, worldB);
        Vector3 bz = Vector3.Transform(Vector3.UnitZ, worldB);

        Quaternion align = RotationBetween(bz, az);
        Vector3 alignedBx = Vector3.Transform(bx, align);

        float x = Vector3.Dot(alignedBx, ax);
        float y = Vector3.Dot(alignedBx, ay);
        float absolute = MathF.Acos(Math.Clamp(x, -1.0f, 1.0f));
        return y < 0.0f ? -absolute : absolute;
    }

    /// <summary>The shortest-arc rotation taking one unit vector to another, Bepu's aligning rotation.</summary>
    private static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        float dot = Vector3.Dot(from, to);
        if (dot > 0.999999f)
        {
            return Quaternion.Identity;
        }

        if (dot < -0.999999f)
        {
            Vector3 perpendicular = Vector3.Cross(from, Vector3.UnitX);
            if (perpendicular.LengthSquared() < 1.0e-6f)
            {
                perpendicular = Vector3.Cross(from, Vector3.UnitY);
            }

            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(perpendicular), MathF.PI);
        }

        Vector3 axis = Vector3.Normalize(Vector3.Cross(from, to));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(Math.Clamp(dot, -1.0f, 1.0f)));
    }
}
