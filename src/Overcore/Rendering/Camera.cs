using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A perspective camera: the clip planes and field of view a scene is drawn through.
/// </summary>
/// <remarks>
/// <para>
/// The three values are clamped as they are written, because a camera that is out of range is not a slightly
/// wrong picture, it is a renderer that throws: OpenTK's <c>CreatePerspectiveFieldOfView</c> rejects a negative
/// or zero near plane, and the render loop dies with it. Anything that can reach a camera — the inspector's
/// number field, a drag, a reset, a scene file, a script — goes through these setters, so the values here are
/// ones a projection can always be built from.
/// </para>
/// <para>
/// The rule the frustum is kept in: the near plane is at least <see cref="MinimumNearClipPlane"/> and the far
/// plane is at least twice as far as the near one. A value that is not a number at all is ignored rather than
/// clamped, since clamping NaN would store NaN.
/// </para>
/// </remarks>
public class Camera : Component
{
    /// <summary>The closest a near plane may be to the eye, in world units.</summary>
    public const float MinimumNearClipPlane = 0.001f;

    /// <summary>The narrowest field of view, in degrees. A perspective projection wants more than nothing.</summary>
    public const float MinimumFieldOfView = 1f;

    /// <summary>The widest field of view, in degrees: below a half turn, or the matrix flips.</summary>
    public const float MaximumFieldOfView = 179f;

    private float _fieldOfView = 60f;
    private float _nearClipPlane = 0.1f;
    private float _farClipPlane = 100f;

    /// <summary>Vertical field of view, in degrees, kept between 1 and 179.</summary>
    public float FieldOfView
    {
        get => _fieldOfView;
        set
        {
            if (float.IsFinite(value))
            {
                _fieldOfView = Math.Clamp(value, MinimumFieldOfView, MaximumFieldOfView);
            }
        }
    }

    /// <summary>
    /// Distance to the near clip plane, in world units, kept at or above
    /// <see cref="MinimumNearClipPlane"/>. Pushing it past the far plane moves the far plane out with it.
    /// </summary>
    public float NearClipPlane
    {
        get => _nearClipPlane;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            _nearClipPlane = MathF.Max(value, MinimumNearClipPlane);

            if (_farClipPlane <= _nearClipPlane)
            {
                // No frustum at all otherwise: the far plane is kept twice as deep as the near one.
                _farClipPlane = _nearClipPlane * 2f;
            }
        }
    }

    /// <summary>
    /// Distance to the far clip plane, in world units, kept at least twice the near plane so the frustum always
    /// has depth.
    /// </summary>
    public float FarClipPlane
    {
        get => _farClipPlane;
        set
        {
            if (float.IsFinite(value))
            {
                _farClipPlane = MathF.Max(value, _nearClipPlane * 2f);
            }
        }
    }

    /// <summary>The vertical field of view in radians, which is the unit a projection matrix takes.</summary>
    public float FieldOfViewRadians => _fieldOfView * (MathF.PI / 180f);

    /// <summary>
    /// The render texture this camera renders into instead of the window or editor viewport
    /// (docs/render-pipeline.md §4.6, increment 6). When set on any camera other than the main one, the
    /// renderer draws this camera into the texture before the main camera's frame; the main camera itself
    /// always renders to its usual target (its <see cref="TargetTexture"/> is ignored). Null is the
    /// default and changes nothing. Camera stacking (a target-bound camera composited over another) is
    /// not built.
    /// </summary>
    public RenderTexture? TargetTexture { get; set; }

    /// <summary>Whether this camera culls opaque static geometry fully hidden behind nearer opaque
    /// geometry (docs/render-pipeline.md §4.7, increment 7): a coarse CPU occlusion grid stamped from the
    /// frame's visible opaque bounds and consulted by the render-list builder before submission. Off by
    /// default — the grid costs a stamp per visible opaque candidate per frame — and it only ever removes
    /// draws the eye cannot see; shadow casters, skinned and transparent draws are unaffected either way.</summary>
    public bool OcclusionCulling { get; set; }

    // ---------------------------------------------------------------- culling

    private LayerMask _cullingMask = LayerMask.Everything;
    private bool _layerCullSpherical;
    private float[]? _layerCullDistances;

    /// <summary>
    /// The layers this camera draws, Unity's <c>cullingMask</c>: a bit set means the layer is visible, so
    /// <see cref="LayerMask.Nothing"/> draws an empty scene and the default draws all 32.
    /// </summary>
    /// <remarks>
    /// The layer a <see cref="GameObject"/> is on comes from <see cref="GameObject.Layer"/>, and the names come from
    /// <see cref="Core.Layers"/>, which already carries Unity's first eight. The UI layer is named there for exactly
    /// this: a scene camera that does not list it leaves the canvas to whichever camera does.
    /// </remarks>
    public LayerMask CullingMask
    {
        get => _cullingMask;
        set => _cullingMask = value;
    }

    /// <summary>
    /// Whether a layer's cull distance is measured as a sphere around the camera eye — Unity's
    /// <c>layerCullSpherical</c> — rather than as a distance along its forward axis, which is the default.
    /// </summary>
    public bool LayerCullSpherical
    {
        get => _layerCullSpherical;
        set => _layerCullSpherical = value;
    }

    /// <summary>
    /// Per-layer cull distances, Unity's <c>layerCullDistances</c>: 32 numbers, one per layer, where zero means
    /// "use <see cref="FarClipPlane"/>" and a positive one is the distance past which that layer stops drawing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the inspector's list-of-numbers kind — the one the shadow settings' cascade splits use — which is why it
    /// is a plain <see cref="float"/> array rather than a wrapper type: both front ends already draw and edit that
    /// shape, and a scene file already round-trips it as a flow sequence.
    /// </para>
    /// <para>
    /// A written array is rehomed into exactly 32 entries — shorter is padded with zeros, longer is truncated — so
    /// the getter never hands back an array whose length disagrees with the layer count and a serializer never
    /// records a ragged list. Writing null restores "no per-layer distances", which is distinct from 32 zeros only in
    /// what a scene file says: a camera at the defaults writes nothing at all.
    /// </para>
    /// <para>
    /// The array that is stored is a fresh one, and the getter hands back that stored array rather than a copy. That
    /// makes Unity's idiom work — <c>camera.LayerCullDistances[10] = 15f</c> after assigning the array sets layer 10,
    /// the way <c>camera.layerCullDistances</c> does — and it is why the copy happens once, on assignment, rather
    /// than on every read. The culler does not keep the reference: <see cref="Overcore.Rendering.Culling.LayerCullDistances.FromCamera"/>
    /// copies it into the frame's policy, so a script editing this array mid-frame changes the next frame and never
    /// the one already being drawn.
    /// </para>
    /// </remarks>
    public float[]? LayerCullDistances
    {
        get => _layerCullDistances;
        set
        {
            if (value is null)
            {
                _layerCullDistances = null;
                return;
            }

            float[] normalised = new float[Layers.Count];

            for (int layer = 0; layer < normalised.Length && layer < value.Length; layer++)
            {
                float distance = value[layer];
                normalised[layer] = float.IsFinite(distance) ? MathF.Max(distance, 0f) : 0f;
            }

            _layerCullDistances = normalised;
        }
    }

    // Handed back for a camera that never set the field. Read-only by convention: every write goes through the
    // property, which replaces the array rather than editing this one, so a stray write here would be a bug in the
    // caller — and a shared one would leak into every camera that never set a list.
    private static readonly float[] NoLayerDistances = new float[Layers.Count];

    /// <summary>
    /// The per-layer distances as a 32-entry array the culler reads: the stored list when one exists, and a dense
    /// all-zero one otherwise — zero per entry being the same "use the far plane" a missing entry means. Never null,
    /// so a caller never has to branch on whether the author set any.
    /// </summary>
    /// <remarks>
    /// A camera with no list gets a shared all-zero array, so the common case allocates nothing and the camera's own
    /// field stays null — which is what keeps such a camera writing nothing to its scene file.
    /// </remarks>
    public float[] GetLayerCullDistances() => _layerCullDistances ?? NoLayerDistances;

    /// <summary>
    /// Whether this camera draws a layer at all: the mask test alone, without the distance — what a script checks
    /// when it asks "would this camera show an object on this layer if it were in view".
    /// </summary>
    /// <param name="layer">A layer number.</param>
    public bool DrawsLayer(int layer) => _cullingMask.Contains(layer);

    public Matrix4x4 GetViewMatrix()
    {
        // Assumes camera looks along its local -Z axis
        Transform transform = GameObject.Transform;
        Vector3 lookAt = transform.Position + Vector3.Transform(-Vector3.UnitZ, transform.Rotation);
        Vector3 up = Vector3.Transform(Vector3.UnitY, transform.Rotation);

        return Matrix4x4.CreateLookAt(transform.Position, lookAt, up);
    }

    /// <summary>Builds the projection for a viewport of the given aspect ratio.</summary>
    /// <param name="aspectRatio">Width over height. Anything that is not a positive number is drawn as 1:1.</param>
    public Matrix4x4 GetProjectionMatrix(float aspectRatio)
    {
        // The clip planes are already valid; the aspect is the one thing a caller can get wrong, and a zero or
        // NaN one would produce a matrix full of NaNs rather than a picture.
        float aspect = float.IsFinite(aspectRatio) && aspectRatio > 0f ? aspectRatio : 1f;

        return Matrix4x4.CreatePerspectiveFieldOfView(FieldOfViewRadians, aspect, NearClipPlane, FarClipPlane);
    }
}
