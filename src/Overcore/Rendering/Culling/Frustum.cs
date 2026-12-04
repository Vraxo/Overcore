using Overcore.Components;
using System.Numerics;

namespace Overcore.Rendering.Culling;

/// <summary>
/// The view frustum as six outward-facing planes, and the intersection tests a renderer asks of it: does this
/// box/sphere reach into the view at all?
/// </summary>
/// <remarks>
/// <para>
/// Three views of the same thing: <see cref="FromViewProjection"/> takes the matrix the renderer already builds (so
/// both backends agree with the picture they are about to draw), <see cref="FromCamera"/> builds it from a
/// <see cref="Overcore.Components.Camera"/> for callers that do not have a view-projection yet, and
/// <see cref="FromPlanes"/> exists so a test can write a frustum down instead of deriving one.
/// </para>
/// <para>
/// Every test is conservative the way a culling test has to be: it may keep something that turns out not to draw a
/// pixel, but it must never reject a shape that touches the view. That asymmetry is why the box test and the sphere
/// test are asserted against each other in the tests — a plane test that agrees with the slow corner test on shapes
/// near the boundary is the only proof that the fast path did not trade correctness for speed.
/// </para>
/// <para>
/// The tests are arithmetic over vectors, so they are exact-testable without a context: the draw is the part a green
/// run cannot prove, and it is not the part that gets a shape wrong.
/// </para>
/// </remarks>
public sealed class Frustum
{
    /// <summary>The six planes, every one facing out of the view. A point is inside when it is behind all six.</summary>
    public IReadOnlyList<CullingPlane> Planes { get; }

    /// <summary>The eye's world-space position — where the camera's transform put it.</summary>
    public Vector3 Eye { get; }

    /// <summary>The eye's forward axis, normalised: the direction a layer's cull distance is measured along.</summary>
    public Vector3 Forward { get; }

    /// <summary>The eye's up axis, normalised. The plane test and the spherical test both need an orientation.</summary>
    public Vector3 Up { get; }

    private Frustum(IReadOnlyList<CullingPlane> planes, Vector3 eye, Vector3 forward, Vector3 up)
    {
        Planes = planes;
        Eye = eye;
        Forward = forward;
        Up = up;
    }

    /// <summary>A frustum with the given planes and axes, for a test that wants to write one down.</summary>
    /// <param name="planes">The outward-facing planes.</param>
    /// <param name="eye">The eye's position; the origin when not given.</param>
    /// <param name="forward">The eye's forward axis; the world's -Z when not given.</param>
    /// <param name="up">The eye's up axis; the world's +Y when not given.</param>
    public static Frustum FromPlanes(
        IEnumerable<CullingPlane> planes,
        Vector3 eye = default,
        Vector3 forward = default,
        Vector3 up = default)
    {
        ArgumentNullException.ThrowIfNull(planes);

        return new Frustum(
            [.. planes],
            eye,
            NormalizeOrDefault(forward, -Vector3.UnitZ),
            NormalizeOrDefault(up, Vector3.UnitY));
    }

    /// <summary>
    /// Extracts the six planes from a view-projection matrix — Gribb &amp; Hartmann's method, read off the correct
    /// matrix for the engine's row-vector convention.
    /// </summary>
    /// <param name="viewProjection">The matrix the scene is drawn through, in <see cref="System.Numerics.Matrix4x4"/>'s
    /// row-vector convention: <c>v * VP</c>.</param>
    /// <param name="eye">The eye's world position.</param>
    /// <param name="forward">The eye's forward axis.</param>
    /// <param name="up">The eye's up axis.</param>
    /// <remarks>
    /// <para>
    /// Gribb/Hartmann is usually written for the column-vector convention, where the planes are sums of the
    /// <em>columns</em> of the matrix. <see cref="System.Numerics.Matrix4x4"/> multiplies row-vectors, so it is the
    /// transpose of that matrix and the planes are sums of the <em>rows</em> — but only after the transpose is made
    /// explicit. Extracting from the rows of the column-vector matrix is the off-by-one-depth bug that leaves the
    /// frustum mirrored through the origin: everything behind the camera culled, everything in front kept, and the
    /// picture apparently fine until somebody turns around.
    /// </para>
    /// <para>
    /// The depth range is the one <see cref="Matrix4x4.CreatePerspectiveFieldOfView(float, float, float, float)"/>
    /// builds, which is <c>0 ≤ z ≤ w</c> — .NET's matrices are Direct3D-convention, not OpenGL's cube clip — so the
    /// near plane is <c>-row2</c> alone rather than a sum with <c>row3</c>. Getting this wrong is not cosmetic: with
    /// the OpenGL form the near plane lands at <c>z = -near</c> instead of <c>z = +near</c>, which re-includes the
    /// slice between the eye and the near plane. Both engines agree there, so the frustum still agreed with the
    /// picture, but the layer-distance policy — which measures from the eye, not from the near plane — would have
    /// kept geometry every rasteriser discards.
    /// </para>
    /// </remarks>
    public static Frustum FromViewProjection(Matrix4x4 viewProjection, Vector3 eye, Vector3 forward, Vector3 up)
    {
        // Transpose to the column-vector form Gribb/Hartmann is stated in, so its column sums are our row sums.
        Matrix4x4 m = Matrix4x4.Transpose(viewProjection);

        Vector4 row0 = new(m.M11, m.M12, m.M13, m.M14);
        Vector4 row1 = new(m.M21, m.M22, m.M23, m.M24);
        Vector4 row2 = new(m.M31, m.M32, m.M33, m.M34);
        Vector4 row3 = new(m.M41, m.M42, m.M43, m.M44);

        // Gribb/Hartmann's planes point *into* the frustum: their condition is "dot(n, p) + d ≥ 0 is inside". Every
        // test in this file reads the opposite sign — a plane whose inside is negative — so each sum is negated as
        // it is built. The negation is the whole difference between "culled everything in front of the camera" and a
        // working cull, and it is asserted by CullingTests' six-plane test rather than trusted.
        CullingPlane[] planes =
        [
            Plane(-(row3 + row0)),   // left:   -w ≤ x
            Plane(-(row3 - row0)),   // right:   x ≤  w
            Plane(-(row3 + row1)),   // bottom: -w ≤ y
            Plane(-(row3 - row1)),   // top:     y ≤  w
            Plane(-row2),            // near:    0 ≤ z
            Plane(row2 - row3)       // far:     z ≤  w
        ];

        return new Frustum(planes, eye, NormalizeOrDefault(forward, -Vector3.UnitZ), NormalizeOrDefault(up, Vector3.UnitY));
    }

    /// <summary>
    /// Extracts the frustum a camera draws through at a given aspect ratio, which is the view-projection the scene
    /// renderers build: the camera's view matrix times its own projection.
    /// </summary>
    /// <param name="camera">The camera, which must be on an object.</param>
    /// <param name="aspectRatio">Viewport width over height; the camera's projection treats a bad one as 1:1.</param>
    public static Frustum FromCamera(Camera camera, float aspectRatio)
    {
        ArgumentNullException.ThrowIfNull(camera);

        // The eye and its axes are read the way Camera.GetViewMatrix reads them — the same local position, the same
        // rotation — so the frustum is the view-projection that is actually drawn, not a second opinion about where
        // the camera is. A nested camera is the case where a "more correct" world-space read would disagree with the
        // picture, and the cull must agree with the picture.
        Transform transform = camera.Transform;
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, transform.Rotation);
        Vector3 up = Vector3.Transform(Vector3.UnitY, transform.Rotation);

        return FromViewProjection(
            camera.GetViewMatrix() * camera.GetProjectionMatrix(aspectRatio),
            transform.Position,
            forward,
            up);
    }

    /// <summary>The world-space box a frustum's plane tests are fastest against — <see cref="Mesh"/>'s local AABB
    /// moved by the renderer's world matrix.</summary>
    /// <param name="bounds">The mesh's local-space bounds.</param>
    /// <param name="worldMatrix">The transform's model matrix.</param>
    public static (Vector3 Min, Vector3 Max) WorldBounds(in BoundingBox bounds, Matrix4x4 worldMatrix)
    {
        // Eight corners, not two: a rotation mixes the axes, and the min/max of the transformed min and max is only
        // the right world box when the matrix has no rotation and no negative scale. A rotated cube's corner test is
        // the one every engine has had to fix at least once.
        Vector3 corner0 = Vector3.Transform(new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Min.Z), worldMatrix);
        Vector3 corner1 = Vector3.Transform(new Vector3(bounds.Max.X, bounds.Min.Y, bounds.Min.Z), worldMatrix);
        Vector3 corner2 = Vector3.Transform(new Vector3(bounds.Min.X, bounds.Max.Y, bounds.Min.Z), worldMatrix);
        Vector3 corner3 = Vector3.Transform(new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Max.Z), worldMatrix);
        Vector3 corner4 = Vector3.Transform(new Vector3(bounds.Max.X, bounds.Max.Y, bounds.Min.Z), worldMatrix);
        Vector3 corner5 = Vector3.Transform(new Vector3(bounds.Min.X, bounds.Max.Y, bounds.Max.Z), worldMatrix);
        Vector3 corner6 = Vector3.Transform(new Vector3(bounds.Max.X, bounds.Min.Y, bounds.Max.Z), worldMatrix);
        Vector3 corner7 = Vector3.Transform(new Vector3(bounds.Max.X, bounds.Max.Y, bounds.Max.Z), worldMatrix);

        Vector3 min = Vector3.Min(Vector3.Min(Vector3.Min(corner0, corner1), Vector3.Min(corner2, corner3)),
            Vector3.Min(Vector3.Min(corner4, corner5), Vector3.Min(corner6, corner7)));
        Vector3 max = Vector3.Max(Vector3.Max(Vector3.Max(corner0, corner1), Vector3.Max(corner2, corner3)),
            Vector3.Max(Vector3.Max(corner4, corner5), Vector3.Max(corner6, corner7)));

        return (min, max);
    }

    /// <summary>
    /// Whether any part of a world-space box reaches into the view. Each plane is asked the box's <em>negative</em>
    /// vertex — the corner nearest the inside — and the first plane that reports it outside ends the test. A plane
    /// can only reject a box it has wholly behind it, which is the conservatism the whole culler rests on.
    /// </summary>
    /// <param name="min">The box's minimum corner.</param>
    /// <param name="max">The box's maximum corner.</param>
    public bool IntersectsBox(Vector3 min, Vector3 max)
    {
        foreach (CullingPlane plane in Planes)
        {
            if (plane.RejectsBox(min, max))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether any part of a sphere reaches into the view. Used for an object with no mesh — a light, a camera, an
    /// audio source — where the only honest bound is a radius somebody chose.
    /// </summary>
    /// <param name="center">The sphere's world-space centre.</param>
    /// <param name="radius">Its radius, in world units.</param>
    public bool IntersectsSphere(Vector3 center, float radius)
    {
        foreach (CullingPlane plane in Planes)
        {
            if (plane.RejectsSphere(center, radius))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a single point is inside the view.</summary>
    public bool Contains(Vector3 point)
    {
        foreach (CullingPlane plane in Planes)
        {
            if (plane.SignedDistance(point) > 0f)
            {
                return false;
            }
        }

        return true;
    }

    private static CullingPlane Plane(Vector4 coefficients)
    {
        // The plane's distance is the fourth coefficient before normalisation; normalising folds both, so a matrix
        // row of any scale produces the same plane.
        return new CullingPlane(new Vector3(coefficients.X, coefficients.Y, coefficients.Z), coefficients.W).Normalized();
    }

    private static Vector3 NormalizeOrDefault(Vector3 direction, Vector3 fallback)
    {
        float length = direction.Length();

        return length < 1e-6f ? fallback : direction / length;
    }
}
