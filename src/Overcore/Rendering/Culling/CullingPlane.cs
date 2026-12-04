using System.Numerics;

namespace Overcore.Rendering.Culling;

/// <summary>
/// One side of a convex region — a frustum's six faces — as Unity's <c>Plane</c> records it: a unit normal and a
/// distance, with the region's inside on the negative side.
/// </summary>
/// <remarks>
/// <para>
/// The convention is the one Gribb/Hartmann extraction produces and Unity's <see cref="Plane.GetSide"/> uses: a point
/// <c>p</c> is in front of the plane when <c>dot(normal, p) + distance</c> is positive, so a frustum's planes all face
/// <em>outward</em> and a point is inside the frustum when every one of them reports zero or less. Keeping the sign
/// the same on both sides of the test is what lets <see cref="Frustum"/> and <see cref="LayerCullDistances"/> be
/// reasoned about independently.
/// </para>
/// <para>
/// A plane is arithmetic over four floats, so it is constructed, transformed and queried with no engine state — the
/// same property that makes <c>LightSpaceFit</c> testable without a GPU.
/// </para>
/// </remarks>
public readonly record struct CullingPlane(Vector3 Normal, float Distance)
{
    /// <summary>How far the point is in front of the plane; zero on it, negative behind it.</summary>
    /// <param name="point">A world-space point.</param>
    public float SignedDistance(Vector3 point) => Vector3.Dot(Normal, point) + Distance;

    /// <summary>Normalises the plane so <see cref="SignedDistance"/> is a distance rather than a scaled number.</summary>
    /// <returns>The plane with a unit normal and its distance scaled to match, or the plane unchanged when it is
    /// degenerate.</returns>
    public CullingPlane Normalized()
    {
        float length = Normal.Length();

        // A zero normal is a plane that contains every point and none; leaving it alone keeps a broken matrix from
        // dividing by zero into NaN, and the caller treats a NaN distance as "keep", not "cull".
        return length < 1e-6f ? this : new CullingPlane(Normal / length, Distance / length);
    }

    /// <summary>Moves the plane into another space — a caster's world matrix turning a local bound into world
    /// space, or the inverse to take a world-space plane down into local space.</summary>
    /// <remarks>
    /// The transformed normal is not unit-length, which is why the result is renormalised: a plane that only looks
    /// normalised gives a <see cref="SignedDistance"/> scaled by the matrix's scale, and a sphere test against a scaled
    /// distance rejects the wrong things.
    /// </remarks>
    /// <param name="matrix">The matrix to apply.</param>
    /// <param name="inverseTranspose">The matrix's inverse transpose, which is how a normal — rather than a
    /// direction — transforms. Passing the wrong one shears the plane; the caller computes it once.</param>
    public CullingPlane Transform(Matrix4x4 matrix, Matrix4x4 inverseTranspose)
    {
        Vector3 normal = Vector3.TransformNormal(Normal, inverseTranspose);

        // A point on the plane, moved by the same matrix, is where the moved plane passes through.
        Vector3 pointOnPlane = Normal * -Distance;
        Vector3 movedPoint = Vector3.Transform(pointOnPlane, matrix);

        return new CullingPlane(normal, -Vector3.Dot(normal, movedPoint)).Normalized();
    }

    /// <summary>Whether a sphere is wholly outside the plane — the test a frustum's faces are each asked.</summary>
    /// <param name="center">The sphere's centre.</param>
    /// <param name="radius">The sphere's radius, in the same units.</param>
    public bool RejectsSphere(Vector3 center, float radius) => SignedDistance(center) > radius;

    /// <summary>
    /// Whether an axis-aligned box is wholly outside the plane. The plane is asked the box's <em>negative</em> vertex —
    /// the corner furthest toward the inside — because that corner has the box's smallest signed distance. If even it
    /// is outside, every corner is, and the box can be dropped; if it is inside, the plane cuts the box and the box
    /// must be kept. Using the positive vertex instead is the classic bug: it rejects anything the plane cuts through
    /// whenever the far corner happens to be on the outside.
    /// </summary>
    /// <param name="min">The box's minimum corner.</param>
    /// <param name="max">The box's maximum corner.</param>
    public bool RejectsBox(Vector3 min, Vector3 max)
    {
        Vector3 negative = new(
            Normal.X >= 0f ? min.X : max.X,
            Normal.Y >= 0f ? min.Y : max.Y,
            Normal.Z >= 0f ? min.Z : max.Z);

        return SignedDistance(negative) > 0f;
    }
}
