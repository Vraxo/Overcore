using Overcore.Core;
using Overcore.Components;
using System.Numerics;

namespace Overcore.Rendering.Culling;

/// <summary>
/// The per-camera visibility policy Unity splits across three <c>Camera</c> fields — <c>cullingMask</c>,
/// <c>layerCullDistances</c> and <c>layerCullSpherical</c> — applied to one object at a time: is this object's layer
/// drawn at all, and is it close enough for the eye to bother with?
/// </summary>
/// <remarks>
/// <para>
/// The frustum in <see cref="Frustum"/> answers "is it in view"; this answers "should the view have it". They are
/// separate on purpose: a mask is a decision the scene author made, and a layer distance is a budget spent on small
/// things far away, while the frustum is geometry. Keeping the policy in one type means the colour pass, the shadow
/// pass and the particle pass apply the same rules in the same order, and an object that is dropped has one reason
/// rather than three.
/// </para>
/// <para>
/// The conventions are Unity's, because the point of the type is to be the same thing: a mask bit of one means "this
/// layer is drawn" (a mask of zero draws nothing), a distance of zero means "use the camera's far clip plane", and a
/// positive distance is measured along the eye's forward axis — or as a radius around the eye when the camera sets
/// <c>layerCullSpherical</c>.
/// </para>
/// <para>
/// Deliberately independent of any renderer: the policy is a pure function of the camera's settings, the eye and the
/// object's bounds, so every test is exact and no GPU is needed to know whether a box thirty metres away on layer ten
/// stays visible.
/// </para>
/// </remarks>
public sealed class LayerCullDistances
{
    /// <summary>The value a layer with no distance of its own carries: use the fallback, normally far clip.</summary>
    public const float UseFallback = 0f;

    private readonly float[] _distances;

    /// <summary>The mask the eye draws: a bit set means the layer is visible.</summary>
    public LayerMask CullingMask { get; }

    /// <summary>Whether a layer's distance is a sphere around the eye rather than a distance along the forward axis.</summary>
    public bool Spherical { get; }

    private LayerCullDistances(LayerMask cullingMask, float[] distances, bool spherical)
    {
        CullingMask = cullingMask;
        Spherical = spherical;
        _distances = distances;
    }

    /// <summary>The policy of a camera that does nothing special: every layer, no per-layer distance. The value a
    /// renderer without a camera is drawn with, so nothing is hidden by a missing setting.</summary>
    public static LayerCullDistances Everything { get; } = new(LayerMask.Everything, [], spherical: false);

    /// <summary>The policy a camera component describes.</summary>
    /// <param name="camera">The camera whose three fields are read.</param>
    /// <remarks>
    /// The distance array is copied here rather than referenced, because the camera's array is editable while the
    /// frame it was read for is in flight: a script that shrinks a layer's budget mid-frame must not change the fate
    /// of an object already tested against the larger one.
    /// </remarks>
    public static LayerCullDistances FromCamera(Camera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);

        // The copy happens here, not in the constructor, because the constructor is also how a caller hands over an
        // array it already owns — and the per-frame path is the one that must not share the camera's live array.
        return new LayerCullDistances(camera.CullingMask, [.. camera.GetLayerCullDistances()], camera.LayerCullSpherical);
    }

    /// <summary>
    /// The distance assigned to a layer, or <see cref="UseFallback"/> when it has none — which includes
    /// <see cref="Everything"/>, which holds an empty array and so gives every layer the fallback.
    /// </summary>
    /// <param name="layer">A layer number. A value outside 0..31 has no distance.</param>
    public float DistanceOf(int layer) =>
        layer is >= 0 and < Layers.Count && layer < _distances.Length ? _distances[layer] : UseFallback;

    /// <summary>Whether the object is on a layer the eye draws at all — Unity's mask bit test.</summary>
    /// <param name="gameObject">The object; its <see cref="GameObject.Layer"/> decides.</param>
    public bool IsOnVisibleLayer(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);

        return CullingMask.Contains(gameObject.Layer);
    }

    /// <summary>
    /// Whether an object with a world-space box is inside its layer's budget.
    /// </summary>
    /// <param name="layer">The object's layer.</param>
    /// <param name="eye">The eye's world position.</param>
    /// <param name="forward">The eye's forward axis, normalised.</param>
    /// <param name="min">The box's world minimum corner.</param>
    /// <param name="max">The box's world maximum corner.</param>
    /// <param name="fallbackDistance">The distance a layer with no setting of its own uses, normally far clip.</param>
    /// <remarks>
    /// The box is kept when <em>any</em> part of it is inside the budget, which means the corner <em>nearest</em> the
    /// budget along the eye's forward axis is the one compared: a box that pokes past the limit still draws, because
    /// its near part is in budget. Comparing the farthest corner instead — the natural mistake, and the one this
    /// first shipped with — pops a wall out of the picture as the camera walks toward it.
    /// A layer with no distance, a coordinate that is not a number, or a fallback that is not a distance all keep the
    /// object: the same conservatism the frustum has, so a missing setting can never hide geometry.
    /// </remarks>
    public bool Keeps(int layer, Vector3 eye, Vector3 forward, Vector3 min, Vector3 max, float fallbackDistance)
    {
        float distance = ResolveDistance(layer, fallbackDistance);

        if (!float.IsFinite(distance) || distance <= 0f)
        {
            return true;
        }

        Vector3 boxMin = Vector3.Min(min, max);
        Vector3 boxMax = Vector3.Max(min, max);

        if (Spherical)
        {
            // The nearest point of the box to the eye: clamping the eye into the box is the distance-to-a-box.
            Vector3 nearest = Vector3.Clamp(eye, boxMin, boxMax);

            return Vector3.Distance(eye, nearest) <= distance;
        }

        // The NEAREST corner decides: a box is kept when any part of it is inside the budget, so a wall whose near
        // half is in budget draws in full rather than vanishing the moment its far end crosses the line. Comparing
        // the farthest corner instead is the same class of bug as RejectsBox's positive vertex — it rejects a shape
        // the budget only partly covers.
        float nearestDot = float.MaxValue;

        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = new(
                (corner & 1) == 0 ? boxMin.X : boxMax.X,
                (corner & 2) == 0 ? boxMin.Y : boxMax.Y,
                (corner & 4) == 0 ? boxMin.Z : boxMax.Z);

            nearestDot = MathF.Min(nearestDot, Vector3.Dot(point - eye, forward));
        }

        return nearestDot <= distance;
    }

    /// <summary>Whether a point — a light, an emitter, an object with no mesh — is inside its layer's budget.</summary>
    /// <param name="layer">The object's layer.</param>
    /// <param name="eye">The eye's world position.</param>
    /// <param name="forward">The eye's forward axis, normalised.</param>
    /// <param name="point">The point tested.</param>
    /// <param name="fallbackDistance">The distance a layer with no setting of its own uses.</param>
    public bool KeepsPoint(int layer, Vector3 eye, Vector3 forward, Vector3 point, float fallbackDistance)
    {
        float distance = ResolveDistance(layer, fallbackDistance);

        if (!float.IsFinite(distance) || distance <= 0f)
        {
            return true;
        }

        Vector3 offset = point - eye;

        return (Spherical ? offset.Length() : Vector3.Dot(offset, forward)) <= distance;
    }

    private float ResolveDistance(int layer, float fallbackDistance)
    {
        float stored = DistanceOf(layer);

        // Zero is Unity's "unset", and a negative number is not a distance; both fall back rather than hiding the
        // whole layer, which is the failure mode nobody could diagnose from a picture.
        return stored > 0f && float.IsFinite(stored) ? stored : fallbackDistance;
    }
}
