using Overcore.Components;
using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// The rotation kernels the rigging constraints share: fractional world-space bone deltas, the aim
/// solver behind <c>MultiAimConstraint</c>, and rotate-a-bone-toward-a-point for the two-bone and
/// chain solvers. Everything works in world space on live <see cref="Transform"/>s — the same
/// convention the Animator's IK pass uses (<c>AnimatorIK.RotateTo</c>) — and every entry point takes
/// the weight already folded in, so a weight of zero never moves anything and a weight of one turns
/// the kernel fully.
/// </summary>
public static class RigMath
{
    /// <summary>
    /// Turns <paramref name="bone"/> by <paramref name="weight"/> of a world-space rotation delta:
    /// the delta is slerped from identity and premultiplied onto the bone's world rotation, which is
    /// how a world delta composes in this engine's row-vector order (<c>world = parent * local</c>).
    /// </summary>
    public static void ApplyWorldDelta(Transform bone, Quaternion deltaWorld, float weight)
    {
        float t = Math.Clamp(weight, 0f, 1f);
        if (t <= 0f || bone is null)
        {
            return;
        }

        Quaternion fraction = t >= 1f
            ? Quaternion.Normalize(deltaWorld)
            : Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(deltaWorld), t);
        bone.WorldRotation = Quaternion.Normalize(Quaternion.Multiply(fraction, bone.WorldRotation));
    }

    /// <summary>
    /// Rotates <paramref name="bone"/> so the point it carries (<paramref name="fromPoint"/>) swings
    /// toward <paramref name="toPoint"/>, by <paramref name="weight"/> of the full turn. A zero-length
    /// arm on either side has no turn to take and leaves the bone alone.
    /// </summary>
    public static void RotateBoneTowardPoint(Transform bone, Vector3 fromPoint, Vector3 toPoint, float weight)
    {
        Vector3 from = fromPoint - bone.WorldPosition;
        Vector3 to = toPoint - bone.WorldPosition;
        if (from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f)
        {
            return;
        }

        ApplyWorldDelta(bone, RotationBetween(from, to), weight);
    }

    /// <summary>
    /// The MultiAim kernel: turns <paramref name="bone"/> so its local <paramref name="aimAxis"/>
    /// points at <paramref name="targetWorld"/>, keeping <paramref name="upAxis"/> as close to
    /// <paramref name="worldUp"/> as the aim allows. The up correction runs after the aim swing, as a
    /// roll about the new aim direction, so the two never fight: at weight one the axis lands on the
    /// target exactly and the up axis lands in the plane the world up defines. A null
    /// <paramref name="worldUp"/> aims without any roll correction.
    /// </summary>
    public static void AimAt(Transform bone, Vector3 targetWorld, Vector3 aimAxis, Vector3 upAxis, Vector3? worldUp, float weight)
    {
        if (bone is null || weight <= 0f)
        {
            return;
        }

        if (aimAxis.LengthSquared() < 1e-12f)
        {
            return;
        }

        Vector3 toTarget = targetWorld - bone.WorldPosition;
        if (toTarget.LengthSquared() < 1e-12f)
        {
            return;
        }

        aimAxis = Vector3.Normalize(aimAxis);
        Vector3 desiredAim = Vector3.Normalize(toTarget);
        Vector3 currentAim = Vector3.Transform(aimAxis, bone.WorldRotation);
        ApplyWorldDelta(bone, RotationBetween(currentAim, desiredAim), weight);

        if (worldUp is not { } up || up.LengthSquared() < 1e-12f || upAxis.LengthSquared() < 1e-12f)
        {
            return;
        }

        // The desired up is the world up with the aim direction projected out of it: the roll that
        // carries the bone's up axis onto that direction keeps the aim axis pinned.
        Vector3 desiredUp = up - (desiredAim * Vector3.Dot(up, desiredAim));
        if (desiredUp.LengthSquared() < 1e-12f)
        {
            return;
        }

        desiredUp = Vector3.Normalize(desiredUp);
        Vector3 currentUp = Vector3.Transform(Vector3.Normalize(upAxis), bone.WorldRotation);
        float roll = MathF.Atan2(
            Vector3.Dot(Vector3.Cross(currentUp, desiredUp), desiredAim),
            Vector3.Dot(currentUp, desiredUp));
        if (MathF.Abs(roll) > 1e-6f)
        {
            ApplyWorldDelta(bone, Quaternion.CreateFromAxisAngle(desiredAim, roll), weight);
        }
    }

    /// <summary>
    /// The smallest rotation that carries one direction onto another — the same kernel
    /// <c>AnimatorIK.RotateTo</c> turns limbs with, including its antiparallel case, where any axis
    /// perpendicular to the direction will do for the half-turn.
    /// </summary>
    public static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        Vector3 a = Vector3.Normalize(from);
        Vector3 b = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);

        if (dot > 1f - 1e-7f)
        {
            return Quaternion.Identity;
        }

        if (dot < -1f + 1e-7f)
        {
            Vector3 axis = Vector3.Normalize(Vector3.Cross(a, MathF.Abs(a.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, b)), MathF.Acos(dot));
    }
}
