using Overcore.Components;
using System.Numerics;

namespace Overcore.Rendering.Culling;

/// <summary>
/// A coarse, conservative CPU occlusion grid for one camera (docs/render-pipeline.md §4.7, increment 7):
/// the view's direction space is divided into cells, candidate occluders stamp the cells they fully cover
/// with their entry distance, and a bounds query is occluded only when <i>every</i> cell its footprint
/// touches was stamped nearer than the bounds' closest point. Built per camera per frame from the frame's
/// visible opaque bounds (the render-list builder stamps, then judges); nothing here survives the frame.
/// </summary>
/// <remarks>
/// <para>Conservatism is the design's whole point — a false cull is a hole in the world, a missed cull is
/// only a wasted draw. Two rules buy it: a cell is stamped only when all four corner rays (and the centre
/// ray) hit the occluder — the bounds' direction cone is convex in projection space, so corner coverage
/// implies whole-cell coverage — and target footprints err large (projected corners, expanded a cell)
/// while occluder stamps err small (fully covered cells only). The one approximation, stated plainly: a
/// stamp's depth is the maximum entry distance sampled at five points in the cell, and entry distance
/// within a cell can vary a little beyond the sampled extremes — the caller's margin absorbs that, which
/// is why the default margin is half a metre, not zero.</para>
/// <para>Cost is stamping: one footprint walk plus five ray-box tests per covered cell per candidate. At
/// the default 48×27 that is noise for a few hundred buildings and real money for thousands of small
/// props — small bounds naturally stamp almost nothing (they rarely cover a whole cell), and the feature
/// is opt-in per camera (<see cref="Camera.OcclusionCulling"/>) besides.</para>
/// </remarks>
public sealed class OcclusionGrid
{
    /// <summary>Default grid width in cells across the view.</summary>
    public const int DefaultResolutionX = 48;

    /// <summary>Default grid height in cells across the view.</summary>
    public const int DefaultResolutionY = 27;

    /// <summary>Default clearance (metres) an occluder must win by along every touched cell.</summary>
    public const float DefaultMargin = 0.5f;

    private readonly float[] _nearest;
    private readonly Vector3[] _cornerRays;
    private readonly Vector3[] _centreRays;
    private readonly Vector3 _eye;
    private readonly Matrix4x4 _worldToView;
    private readonly float _tanHalfFovX;
    private readonly float _tanHalfFovY;
    private readonly int _resolutionX;
    private readonly int _resolutionY;

    /// <summary>Builds a grid for a camera: eye and basis from its view matrix, tangents from its vertical
    /// field of view and the aspect the frame renders at (the same aspect its projection uses).</summary>
    public static OcclusionGrid FromCamera(Camera camera, float aspect)
    {
        ArgumentNullException.ThrowIfNull(camera);
        Matrix4x4 view = camera.GetViewMatrix();
        float tanHalfFovY = MathF.Tan(camera.FieldOfViewRadians * 0.5f);
        return new OcclusionGrid(view, tanHalfFovY * Math.Max(aspect, 1e-4f), tanHalfFovY);
    }

    /// <summary>Builds a grid from a world-to-view matrix (rigid: a camera pose) and the projection's
    /// half-field tangents. Grid rays are directions at NDC (−1..1)², so the tangents must match the
    /// projection the frame renders with.</summary>
    public OcclusionGrid(
        Matrix4x4 worldToView,
        float tanHalfFovX,
        float tanHalfFovY,
        int resolutionX = DefaultResolutionX,
        int resolutionY = DefaultResolutionY)
    {
        if (resolutionX < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(resolutionX));
        }

        if (resolutionY < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(resolutionY));
        }

        if (tanHalfFovX <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(tanHalfFovX));
        }

        if (tanHalfFovY <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(tanHalfFovY));
        }

        _worldToView = worldToView;
        _tanHalfFovX = tanHalfFovX;
        _tanHalfFovY = tanHalfFovY;
        _resolutionX = resolutionX;
        _resolutionY = resolutionY;

        _ = Matrix4x4.Invert(worldToView, out Matrix4x4 viewToWorld);
        _eye = viewToWorld.Translation;

        _nearest = new float[resolutionX * resolutionY];
        Array.Fill(_nearest, float.PositiveInfinity);

        _cornerRays = new Vector3[(resolutionX + 1) * (resolutionY + 1)];
        for (int y = 0; y <= resolutionY; y++)
        {
            for (int x = 0; x <= resolutionX; x++)
            {
                float ndcX = -1f + 2f * x / resolutionX;
                float ndcY = 1f - 2f * y / resolutionY;
                _cornerRays[y * (resolutionX + 1) + x] = RayFromNdc(ndcX, ndcY, viewToWorld);
            }
        }

        _centreRays = new Vector3[resolutionX * resolutionY];
        for (int y = 0; y < resolutionY; y++)
        {
            for (int x = 0; x < resolutionX; x++)
            {
                float ndcX = -1f + (2f * x + 1f) / resolutionX;
                float ndcY = 1f - (2f * y + 1f) / resolutionY;
                _centreRays[y * resolutionX + x] = RayFromNdc(ndcX, ndcY, viewToWorld);
            }
        }
    }

    /// <summary>The eye this grid was built for.</summary>
    public Vector3 Eye => _eye;

    /// <summary>Stamps every cell <paramref name="worldBounds"/> fully covers with the greatest sampled
    /// entry distance over the cell (kept only where it beats the existing stamp). Bounds containing the
    /// eye stamp nothing: from inside, “nearer” has no meaning the grid can honour.</summary>
    public void Stamp(in BoundingBox worldBounds)
    {
        if (ContainsEye(worldBounds) || !TryFootprint(worldBounds, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int index = y * _resolutionX + x;
                if (TryCellDepth(x, y, worldBounds, out float depth) && depth < _nearest[index])
                {
                    _nearest[index] = depth;
                }
            }
        }
    }

    /// <summary>Whether every cell <paramref name="worldBounds"/>' footprint touches is stamped nearer
    /// than the bounds' closest point to the eye, by at least <paramref name="margin"/> metres. Anything
    /// the grid cannot reason about — bounds containing the eye, bounds behind it, any unstamped or
    /// too-far cell — is reported visible: occlusion may only ever remove what is certainly hidden.</summary>
    public bool IsOccluded(in BoundingBox worldBounds, float margin = DefaultMargin)
    {
        if (ContainsEye(worldBounds) || !TryFootprint(worldBounds, out int x0, out int y0, out int x1, out int y1))
        {
            return false;
        }

        Vector3 closest = new(
            Math.Clamp(_eye.X, worldBounds.Min.X, worldBounds.Max.X),
            Math.Clamp(_eye.Y, worldBounds.Min.Y, worldBounds.Max.Y),
            Math.Clamp(_eye.Z, worldBounds.Min.Z, worldBounds.Max.Z));
        float threshold = (_eye - closest).Length() - margin;

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                if (_nearest[y * _resolutionX + x] >= threshold)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private Vector3 CornerRay(int x, int y) => _cornerRays[y * (_resolutionX + 1) + x];

    private Vector3 RayFromNdc(float ndcX, float ndcY, Matrix4x4 viewToWorld) =>
        Vector3.Normalize(Vector3.TransformDirection(
            new Vector3(ndcX * _tanHalfFovX, ndcY * _tanHalfFovY, -1f), viewToWorld));

    private bool ContainsEye(in BoundingBox bounds) =>
        _eye.X >= bounds.Min.X && _eye.X <= bounds.Max.X
        && _eye.Y >= bounds.Min.Y && _eye.Y <= bounds.Max.Y
        && _eye.Z >= bounds.Min.Z && _eye.Z <= bounds.Max.Z;

    /// <summary>The conservative cell range the bounds' footprint can touch: projected corners in front
    /// of the eye, expanded one cell on every side (over-approximating the touched set is the safe
    /// direction for both stamping candidates and occlusion queries). False when nothing is in front.</summary>
    private bool TryFootprint(in BoundingBox bounds, out int x0, out int y0, out int x1, out int y1)
    {
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        bool anyInFront = false;

        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
            Vector3 v = Vector3.Transform(corner, _worldToView);
            if (v.Z >= -1e-4f)
            {
                continue;
            }

            float invDepth = -1f / v.Z;
            float ndcX = v.X * invDepth / _tanHalfFovX;
            float ndcY = v.Y * invDepth / _tanHalfFovY;
            anyInFront = true;
            minX = Math.Min(minX, ndcX);
            maxX = Math.Max(maxX, ndcX);
            minY = Math.Min(minY, ndcY);
            maxY = Math.Max(maxY, ndcY);
        }

        if (!anyInFront)
        {
            x0 = y0 = x1 = y1 = 0;
            return false;
        }

        // Rows run top-down (row 0 at NDC +1); the one-cell expansion keeps the touched set conservative.
        x0 = Math.Clamp((int)MathF.Floor((minX + 1f) * 0.5f * _resolutionX) - 1, 0, _resolutionX - 1);
        x1 = Math.Clamp((int)MathF.Ceiling((maxX + 1f) * 0.5f * _resolutionX), 0, _resolutionX - 1);
        y0 = Math.Clamp((int)MathF.Floor((1f - maxY) * 0.5f * _resolutionY) - 1, 0, _resolutionY - 1);
        y1 = Math.Clamp((int)MathF.Ceiling((1f - minY) * 0.5f * _resolutionY), 0, _resolutionY - 1);
        return true;
    }

    /// <summary>The greatest entry distance sampled over one cell, or false when any sample ray misses
    /// the bounds — the cell is stamped only when the whole cell is covered (see class remarks).</summary>
    private bool TryCellDepth(int x, int y, in BoundingBox bounds, out float depth)
    {
        depth = 0f;
        if (!TryEntry(CornerRay(x, y), bounds, out float entry))
        {
            return false;
        }

        depth = entry;
        if (!TryEntry(CornerRay(x + 1, y), bounds, out entry))
        {
            return false;
        }

        depth = Math.Max(depth, entry);
        if (!TryEntry(CornerRay(x, y + 1), bounds, out entry))
        {
            return false;
        }

        depth = Math.Max(depth, entry);
        if (!TryEntry(CornerRay(x + 1, y + 1), bounds, out entry))
        {
            return false;
        }

        depth = Math.Max(depth, entry);
        if (!TryEntry(_centreRays[y * _resolutionX + x], bounds, out entry))
        {
            return false;
        }

        depth = Math.Max(depth, entry);
        return true;
    }

    /// <summary>Entry distance of a unit ray from the eye into the bounds (slab test; the eye being
    /// outside the bounds is the caller's concern — see <see cref="Stamp"/>).</summary>
    private bool TryEntry(Vector3 direction, in BoundingBox bounds, out float entry)
    {
        float tMin = 0f;
        float tMax = float.PositiveInfinity;
        if (!Slab(direction.X, _eye.X, bounds.Min.X, bounds.Max.X, ref tMin, ref tMax)
            || !Slab(direction.Y, _eye.Y, bounds.Min.Y, bounds.Max.Y, ref tMin, ref tMax)
            || !Slab(direction.Z, _eye.Z, bounds.Min.Z, bounds.Max.Z, ref tMin, ref tMax))
        {
            entry = 0f;
            return false;
        }

        entry = tMin;
        return true;

        static bool Slab(float direction, float origin, float min, float max, ref float tMin, ref float tMax)
        {
            if (Math.Abs(direction) < 1e-8f)
            {
                return origin >= min && origin <= max;
            }

            float inv = 1f / direction;
            float t1 = (min - origin) * inv;
            float t2 = (max - origin) * inv;
            if (t1 > t2)
            {
                (t1, t2) = (t2, t1);
            }

            tMin = Math.Max(tMin, t1);
            tMax = Math.Min(tMax, t2);
            return tMax >= tMin;
        }
    }
}
