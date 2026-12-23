using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Rendering.Culling;

/// <summary>The one place a frame's culling rules are applied: layer mask, layer distance, and the view frustum, in
/// that order, for a whole object or for one of its submeshes.</summary>
/// <remarks>
/// <para>
/// This is the type a renderer asks instead of asking three questions itself. It exists so the colour pass, the depth
/// pass and the particle pass cannot drift: the order matters — a mask test is four bit operations and a layer
/// distance is four dot products, while a frustum test walks six planes and a box, so the cheap reasons are checked
/// first — and a culled object is described by the first rule that rejected it, which is what a profiler and a
/// debug view want to say.
/// </para>
/// <para>
/// The per-submesh half is where Overcore is deliberately better than Unity's per-renderer test: a mesh whose bounds
/// straddle the edge of the view is still drawn, but its submeshes outside are skipped, so a merged level mesh with
/// one visible courtyard draws the courtyard's index range and nothing else. The renderer's own instance data is
/// untouched — the palette still updates for a skinned mesh whose visible submeshes are a subset — because culling
/// decides what to submit, never what to compute.
/// </para>
/// <para>
/// A <see cref="ViewCuller"/> with no camera — the headless capture path, a test — is built with
/// <see cref="Everything"/> and rejects nothing: the type is a strict addition to the render path, so a caller that
/// has not been taught about it keeps every draw it had.
/// </para>
/// </remarks>
public sealed class ViewCuller
{
    /// <summary>The eye's world position.</summary>
    public Vector3 Eye { get; }

    /// <summary>The eye's forward axis, normalised.</summary>
    public Vector3 Forward { get; }

    /// <summary>The eye's up axis, normalised.</summary>
    public Vector3 Up { get; }

    /// <summary>The view frustum, or null when the caller gave none — the no-camera case, where nothing is rejected
    /// on geometry.</summary>
    public Frustum? Frustum { get; }

    /// <summary>The camera's layer policy.</summary>
    public LayerCullDistances Layers { get; }

    /// <summary>The distance a layer with no setting of its own is compared against, normally the camera's far
    /// clip plane.</summary>
    public float FallbackDistance { get; }

    /// <summary>Tangent of half the camera's vertical field of view — what turns a world radius at a depth into a
    /// fraction of screen height, the screen-height question LOD selection asks (docs/render-pipeline.md §4.7).
    /// Zero when the culler has no camera (<see cref="Everything"/>, <see cref="FromLayers"/>): screen height then
    /// has no answer, and callers treat that as "finest detail", never as "coarsest".</summary>
    public float TanHalfVerticalFov { get; }

    private ViewCuller(Frustum? frustum, LayerCullDistances layers, Vector3 eye, Vector3 forward, Vector3 up,
        float fallbackDistance, float tanHalfVerticalFov)
    {
        Frustum = frustum;
        Layers = layers;
        Eye = eye;
        Forward = forward;
        Up = up;
        FallbackDistance = fallbackDistance;
        TanHalfVerticalFov = tanHalfVerticalFov;
    }

    /// <summary>A culler that rejects nothing: what a renderer without a camera draws with.</summary>
    public static ViewCuller Everything { get; } =
        new(null, LayerCullDistances.Everything, Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, float.PositiveInfinity, 0f);

    /// <summary>The culler a camera describes at a viewport's aspect ratio: its frustum, its mask and its
    /// per-layer distances, with its own far plane as the fallback distance.</summary>
    /// <param name="camera">The camera being drawn through.</param>
    /// <param name="aspectRatio">Viewport width over height.</param>
    public static ViewCuller FromCamera(Camera camera, float aspectRatio)
    {
        ArgumentNullException.ThrowIfNull(camera);

        Frustum frustum = Frustum.FromCamera(camera, aspectRatio);

        return new ViewCuller(
            frustum,
            LayerCullDistances.FromCamera(camera),
            frustum.Eye,
            frustum.Forward,
            frustum.Up,
            camera.FarClipPlane,
            MathF.Tan(camera.FieldOfViewRadians * 0.5f));
    }

    /// <summary>A culler with no frustum but a camera's layer policy — the case a renderer test wants to exercise
    /// in isolation.</summary>
    /// <param name="layers">The layer policy.</param>
    /// <param name="eye">The eye.</param>
    /// <param name="forward">The eye's forward axis.</param>
    /// <param name="fallbackDistance">The distance a layer with no setting uses.</param>
    public static ViewCuller FromLayers(LayerCullDistances layers, Vector3 eye, Vector3 forward, float fallbackDistance)
    {
        ArgumentNullException.ThrowIfNull(layers);

        float length = forward.Length();
        Vector3 normalized = length < 1e-6f ? -Vector3.UnitZ : forward / length;

        return new ViewCuller(null, layers, eye, normalized, Vector3.UnitY, fallbackDistance, 0f);
    }

    /// <summary>
    /// Why an object is not drawn, in the order the rules are applied, or <see cref="CullReason.Visible"/> when it is.
    /// </summary>
    /// <param name="gameObject">The object, whose layer the mask is tested against.</param>
    /// <param name="localBounds">The mesh's bounds; null for an object with no mesh.</param>
    /// <param name="worldMatrix">The object's model matrix, with which the local bounds become a world box.</param>
    public CullReason Classify(GameObject gameObject, BoundingBox? localBounds, Matrix4x4 worldMatrix)
    {
        ArgumentNullException.ThrowIfNull(gameObject);

        if (!Layers.IsOnVisibleLayer(gameObject))
        {
            return CullReason.LayerMask;
        }

        // An object with no mesh is kept by the distance rule and the frustum rule: its only honest bound is a radius
        // nobody wrote down, and hiding a light because it has no geometry is how a level goes dark for no reason.
        if (localBounds is not { } bounds)
        {
            return CullReason.Visible;
        }

        (Vector3 min, Vector3 max) = Frustum.WorldBounds(bounds, worldMatrix);

        if (!Layers.Keeps(gameObject.Layer, Eye, Forward, min, max, FallbackDistance))
        {
            return CullReason.LayerDistance;
        }

        if (Frustum is not null && !Frustum.IntersectsBox(min, max))
        {
            return CullReason.Frustum;
        }

        return CullReason.Visible;
    }

    /// <summary>Whether the camera's mask contains the object's layer at all — the cheapest of the three rules,
    /// exposed on its own for the shadow pass, which applies it to every caster before any bound is measured.</summary>
    /// <param name="gameObject">The object.</param>
    public bool IsOnVisibleLayer(GameObject gameObject) => Layers.IsOnVisibleLayer(gameObject);

    /// <summary>Whether an object's mesh as a whole should be submitted this frame.</summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="localBounds">The mesh's bounds; null for no mesh.</param>
    /// <param name="worldMatrix">The object's model matrix.</param>
    public bool IsVisible(GameObject gameObject, BoundingBox? localBounds, Matrix4x4 worldMatrix) =>
        Classify(gameObject, localBounds, worldMatrix) == CullReason.Visible;

    /// <summary>
    /// Whether one submesh of an already-visible mesh should be submitted: its own bounds, as a sphere around its
    /// centre, tested against the same distance and frustum rules the whole mesh passed.
    /// </summary>
    /// <param name="gameObject">The object the submesh belongs to; its layer and distance are already known to pass.</param>
    /// <param name="center">The submesh's bounds centre, in the mesh's local space — the value
    /// <see cref="Mesh.GetSubmeshBounds"/> returns.</param>
    /// <param name="radius">Half the submesh's bounds diagonal, in local space.</param>
    /// <param name="worldMatrix">The object's model matrix.</param>
    /// <remarks>
    /// The submesh is a sphere in local space, moved to world space by the world matrix's largest scale. A sphere is a
    /// looser bound than the submesh's box, which is the right trade: this test only ever runs after the whole mesh
    /// has passed, and its job is to drop submeshes that are entirely outside, not to find the last visible triangle.
    /// </remarks>
    public bool IsSubmeshVisible(GameObject gameObject, Vector3 center, float radius, Matrix4x4 worldMatrix)
    {
        ArgumentNullException.ThrowIfNull(gameObject);

        // The object's own rules already passed; the submesh can only fail the frustum, and only when there is one.
        if (Frustum is null)
        {
            return true;
        }

        float worldRadius = radius * LargestScale(worldMatrix);
        Vector3 worldCenter = Vector3.Transform(center, worldMatrix);

        // The distance rule is measured in world space over the sphere's box, not over its centre: a submesh whose
        // centre is past the budget but whose near half is inside must draw, exactly as the whole-mesh test keeps a
        // box that pokes past it. Anything narrower would let this second test drop a submesh the first one kept.
        Vector3 worldExtent = new(worldRadius);
        if (!Layers.Keeps(gameObject.Layer, Eye, Forward, worldCenter - worldExtent, worldCenter + worldExtent,
                FallbackDistance))
        {
            return false;
        }

        return Frustum.IntersectsSphere(worldCenter, worldRadius);
    }

    /// <summary>
    /// Whether a light lights anything the eye draws: its own <see cref="Light.CullingMask"/> must overlap the
    /// camera's <see cref="Camera.CullingMask"/>. Unity applies the light's mask per surface, which needs the mask in
    /// the shader; the frame a real-time renderer can afford is the one where a light that reaches no drawn layer is
    /// dropped before its uniforms are uploaded, and a light that reaches some layers lights all of them — the same
    /// approximation every forward renderer makes, and one the light count per frame makes unavoidable here.
    /// </summary>
    /// <param name="light">The light.</param>
    public bool ReachesDrawnLayers(Light light)
    {
        ArgumentNullException.ThrowIfNull(light);

        return light.CullingMask.Overlaps(Layers.CullingMask);
    }

    /// <summary>Whether a point — a light, an emitter — passes the layer rules this frame.</summary>
    /// <param name="layer">The point's layer.</param>
    /// <param name="point">Its world position.</param>
    public bool KeepsPoint(int layer, Vector3 point) =>
        Layers.KeepsPoint(layer, Eye, Forward, point, FallbackDistance);

    /// <summary>The largest axis scale of a matrix — how much a local radius grows in world space.</summary>
    internal static float LargestScale(Matrix4x4 matrix)
    {
        float x = new Vector3(matrix.M11, matrix.M12, matrix.M13).Length();
        float y = new Vector3(matrix.M21, matrix.M22, matrix.M23).Length();
        float z = new Vector3(matrix.M31, matrix.M32, matrix.M33).Length();

        return MathF.Max(x, MathF.Max(y, z));
    }
}

/// <summary>Why a draw was submitted or dropped. The first rule that rejects is the one reported, which is the order
/// <see cref="ViewCuller.Classify"/> applies them in.</summary>
public enum CullReason
{
    /// <summary>Drawn: every rule passed.</summary>
    Visible,

    /// <summary>Dropped: the camera's <see cref="Camera.CullingMask"/> does not contain the object's layer.</summary>
    LayerMask,

    /// <summary>Dropped: past the layer's distance in <see cref="Camera.LayerCullDistances"/>.</summary>
    LayerDistance,

    /// <summary>Dropped: no part of the object's bounds reaches into the view frustum.</summary>
    Frustum
}
