using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Rendering.Pipeline;

/// <summary>
/// Forward+ tile assignment, CPU side (docs/render-pipeline.md §4.3): which local lights each screen tile must
/// evaluate, decided once per frame from the camera, the light list and the visible geometry — arithmetic only,
/// no GPU, so the gate tests pin it exactly. The executors (increment 3b) upload <see cref="PackLights"/> as the
/// light table and this assignment as the tile lists; neither backend re-derives either.
/// </summary>
/// <remarks>
/// <para>
/// Tiles are 16×16 px. A light is assigned to a tile when its range sphere — the radius at which the shaders'
/// falloff reaches exactly zero, so assignment and shading agree about where a light ends — intersects the tile's
/// frustum slice (four side planes through the eye, near and far) <em>and</em> the light's depth range overlaps
/// the tile's depth range. The depth ranges come from the visible geometry spheres the caller supplies (the
/// render list's submesh bounds, transformed): the CPU stand-in for the §4.4 prepass's per-pixel depths, exact
/// enough to drop the lamp behind the building and conservative everywhere else — a sphere that merely overlaps
/// the tile widens its range, never narrows it. When the graph lands (increment 4) the prepass replaces the
/// spheres behind the same assignment shape; until then a tile with no geometry in it gets no lights, because
/// there is nothing in it to shade.
/// </para>
/// <para>
/// Nothing truncates silently. The one budget — table capacity — is applied by coverage then intensity
/// (§4.3's ordering key), dropped lights are counted on the assignment for the caller to log, and there is no
/// per-type cap left to delete in a shader: the 4+4 constants die with the receivers in increment 3b, which is
/// also where the directional light keeps its single-slot treatment (one directional, §4.3, is the contract).
/// Spot cones are not culled here: assignment uses the range sphere whole, the shader's cone test stays exact.
/// </para>
/// <para>
/// Row 0 of the grid is the top of the screen (NDC y = +1). Tile light lists index <em>table slots</em> —
/// positions in <see cref="TileAssignment.SurvivingLights"/> — not the caller's original light list, so the
/// receiver packs the table in surviving order and the tile lists index it directly.
/// </para>
/// </remarks>
public static class ForwardPlus
{
    /// <summary>Tile edge length in pixels; 16 is the size the assignment costs and the shader loops stay flat at.</summary>
    public const int TileSizePixels = 16;

    /// <summary>Light-table capacity the budget enforces by default. 512 locals is far past any authored POI; the
    /// cap exists so a pathological scene degrades by the stated ordering key instead of by memory.</summary>
    public const int DefaultLightBudget = 512;

    /// <summary>Float4 rows per light in the packed table: position+range, colour+intensity, direction+cosOuter,
    /// and the lanes row (cosInner, shadow slot, type, spare).</summary>
    public const int RowsPerLight = 4;

    /// <summary>The camera in the terms assignment needs: an orthonormal basis, the vertical tangent, aspect, and
    /// the clip depths. <see cref="FromViewProjection"/> builds one from the matrices a renderer already holds.</summary>
    /// <param name="Eye">World-space eye position.</param>
    /// <param name="Right">Camera-right unit vector in world space.</param>
    /// <param name="Up">Camera-up unit vector in world space.</param>
    /// <param name="Forward">Camera-forward unit vector in world space (where the camera looks).</param>
    /// <param name="TanHalfVerticalFov">tan(vertical FOV ÷ 2); the same number <c>ViewCuller.TanHalfVerticalFov</c> carries.</param>
    /// <param name="Aspect">Viewport width ÷ height.</param>
    /// <param name="NearPlane">Near clip depth along <paramref name="Forward"/>.</param>
    /// <param name="FarPlane">Far clip depth along <paramref name="Forward"/>.</param>
    public readonly record struct CameraBasis(
        Vector3 Eye,
        Vector3 Right,
        Vector3 Up,
        Vector3 Forward,
        float TanHalfVerticalFov,
        float Aspect,
        float NearPlane,
        float FarPlane)
    {
        internal float TanHalfHorizontalFov => TanHalfVerticalFov * Aspect;
    }

    /// <summary>One local light as assignment sees it: where it is, how far it reaches, how hard the budget fight
    /// goes, and which layers it lights. Colour, cone and shadow data stay with <see cref="PackLights"/>, which
    /// reads the <see cref="Light"/> itself.</summary>
    /// <param name="Position">World-space light position (the transform's, for spot and point alike).</param>
    /// <param name="Range">Falloff reach: zero contribution at and beyond this distance from the position.</param>
    /// <param name="Intensity">Authored intensity; the budget's tiebreak after coverage.</param>
    /// <param name="CullingMask">Layers the light affects; assignment drops the light entirely when it meets none
    /// of the camera's (§4.3: the mask becomes per-light data, tested here rather than at gather time).</param>
    public readonly record struct TileLight(
        Vector3 Position,
        float Range,
        float Intensity,
        LayerMask CullingMask);

    /// <summary>A visible geometry sphere for tile depth ranges: world centre and radius (a submesh bound,
    /// transformed). Conservative by construction — the tile range it widens is the range the sphere touches.</summary>
    /// <param name="Center">World-space centre.</param>
    /// <param name="Radius">World-space radius.</param>
    public readonly record struct TileGeometrySphere(Vector3 Center, float Radius);

    /// <summary>One frame's assignment: the surviving light table's order, the flattened tile lists indexing it,
    /// and the per-tile depth ranges that were used. Empty tiles report a (+∞, −∞) depth range — the inversion is
    /// the sentinel, and no light is ever assigned through it.</summary>
    public sealed class TileAssignment
    {
        internal TileAssignment(int cols, int rows)
        {
            Cols = cols;
            Rows = rows;
            TileOffsets = new int[cols * rows + 1];
            TileDepthRanges = new Vector2[cols * rows];
            for (int i = 0; i < TileDepthRanges.Length; i++)
            {
                TileDepthRanges[i] = new Vector2(float.PositiveInfinity, float.NegativeInfinity);
            }
        }

        /// <summary>Tile columns across the viewport.</summary>
        public int Cols { get; }

        /// <summary>Tile rows down the viewport; row 0 is the top of the screen.</summary>
        public int Rows { get; }

        /// <summary>Original light-list indices that survived mask and budget, ascending — the light table's order.</summary>
        public int[] SurvivingLights { get; internal set; } = [];

        /// <summary>Lights the budget dropped after the camera-mask filter. The caller logs this; assignment never drops silently (§4.3).</summary>
        public int DroppedByBudget { get; internal set; }

        /// <summary>Flattened tile lists: tile <c>t</c> owns <c>LightIndices[TileOffsets[t]..TileOffsets[t+1]]</c>,
        /// table-slot indices in ascending order.</summary>
        public int[] LightIndices { get; internal set; } = [];

        /// <summary>Start offset of each tile's list in <see cref="LightIndices"/>, plus a final total. Length
        /// <c>Cols × Rows + 1</c>.</summary>
        public int[] TileOffsets { get; }

        /// <summary>Per-tile (min, max) view-depth range of the visible geometry, clamped to [near, far];
        /// (+∞, −∞) where no geometry touched the tile.</summary>
        public Vector2[] TileDepthRanges { get; }

        /// <summary>Total (tile, light) pairs assigned — the receiver loop's true size.</summary>
        public int TotalAssignments => LightIndices.Length;

        /// <summary>The table slots tile <paramref name="tileIndex"/> (row-major, row 0 at the top) evaluates.</summary>
        public ReadOnlySpan<int> TileLights(int tileIndex) =>
            LightIndices.AsSpan(TileOffsets[tileIndex], TileOffsets[tileIndex + 1] - TileOffsets[tileIndex]);
    }

    /// <summary>Grid dimensions for a viewport: whole 16 px tiles, the partial edge tiles counting as tiles.</summary>
    public static (int Cols, int Rows) GridDimensions(int viewportWidth, int viewportHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(viewportWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(viewportHeight);
        return (
            Math.Max(1, (viewportWidth + TileSizePixels - 1) / TileSizePixels),
            Math.Max(1, (viewportHeight + TileSizePixels - 1) / TileSizePixels));
    }

    /// <summary>
    /// Derives the assignment basis from the view and projection matrices a renderer already holds, so the tile
    /// frustum is the drawn frustum — the <c>docs/culling.md</c> §2 rule that culling and drawing share one
    /// projection, extended to tiles. Basis vectors are rows of the inverse view (row-vector convention); the
    /// tangents are read back out of the projection's scale terms.
    /// </summary>
    public static CameraBasis FromViewProjection(Matrix4x4 view, Matrix4x4 projection, float nearPlane, float farPlane)
    {
        Matrix4x4.Invert(view, out Matrix4x4 inverse);
        var right = Vector3.Normalize(new Vector3(inverse.M11, inverse.M12, inverse.M13));
        var up = Vector3.Normalize(new Vector3(inverse.M21, inverse.M22, inverse.M23));
        var forward = Vector3.Normalize(new Vector3(-inverse.M31, -inverse.M32, -inverse.M33));
        var eye = new Vector3(inverse.M41, inverse.M42, inverse.M43);

        // CreatePerspectiveFieldOfView stores 1/tan(fov/2) in M22 and 1/(tan·aspect) in M11.
        float tanHalfVerticalFov = 1f / projection.M22;
        float aspect = projection.M22 / projection.M11;
        return new CameraBasis(eye, right, up, forward, tanHalfVerticalFov, aspect, nearPlane, farPlane);
    }

    /// <summary>
    /// Near and far clip depths read back out of a perspective projection's depth terms
    /// (M33 = far/(near−far), M43 = near·far/(near−far), so near = M43/M33 and far follows). Receivers take clip
    /// depths from the projection they already hold instead of growing a new parameter through every render
    /// signature. Perspective only — an orthographic projection's depth terms encode a different range.
    /// </summary>
    public static (float Near, float Far) ClipPlanes(Matrix4x4 projection)
    {
        float near = projection.M43 / projection.M33;
        float far = projection.M33 * near / (projection.M33 + 1f);
        return (near, far);
    }

    /// <summary>Largest axis scale in a model matrix (row-vector: the lengths of the three basis rows) — what a
    /// local radius becomes in the world under the model's worst axis, which is the conservative choice.</summary>
    public static float MaxAxisScale(Matrix4x4 model)
    {
        float x = new Vector3(model.M11, model.M12, model.M13).Length();
        float y = new Vector3(model.M21, model.M22, model.M23).Length();
        float z = new Vector3(model.M31, model.M32, model.M33).Length();
        return Math.Max(x, Math.Max(y, z));
    }

    /// <summary>World-space bounding sphere of a mesh AABB under a model matrix (the world box's centre and half
    /// diagonal) — the whole-mesh sphere for geometry the render list did not submit (skinned, transparent),
    /// whose tiles still need a depth range.</summary>
    public static TileGeometrySphere WorldSphere(Mesh mesh, Matrix4x4 model)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        (Vector3 min, Vector3 max) = Culling.Frustum.WorldBounds(mesh.AABB, model);
        return new TileGeometrySphere((min + max) * 0.5f, (max - min).Length() * 0.5f);
    }

    /// <summary>
    /// The geometry spheres the visible list contributes: one per submitted instance, at the instance's world
    /// centre (the submesh centre, already computed) with the submesh radius scaled by the model's largest axis.
    /// </summary>
    public static List<TileGeometrySphere> GeometrySpheres(RenderList list)
    {
        ArgumentNullException.ThrowIfNull(list);

        var spheres = new List<TileGeometrySphere>(list.TotalInstances);
        foreach (RenderRun run in list.Runs)
        {
            float localRadius = run.Mesh.GetSubmeshBounds(run.Submesh).Radius;
            foreach (RenderInstance instance in run.Instances)
            {
                spheres.Add(new TileGeometrySphere(
                    instance.WorldCenter, localRadius * MaxAxisScale(instance.Model)));
            }
        }

        return spheres;
    }

    /// <summary>
    /// Per-light shadow slots for the packed table, in the numbering the receivers' shadow arrays use: each
    /// light's index within its type as the shadow frame recorded it (<see cref="Shadows.LocalShadowLight.LightIndex"/>),
    /// or <see cref="NoShadowSlot"/> when the frame gave it no local shadow map. Matched by reference, so the slot
    /// a light packs is the slot its shadow was rendered into, whatever order either side enumerated the lights in.
    /// </summary>
    public static int[] ResolveShadowSlots(IReadOnlyList<Light> lights, Shadows.ShadowFrame frame)
    {
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(frame);

        var slots = new int[lights.Count];
        for (int i = 0; i < lights.Count; i++)
        {
            int slot = NoShadowSlot;
            foreach (Shadows.LocalShadowLight local in frame.LocalLights)
            {
                if (ReferenceEquals(local.Light, lights[i]))
                {
                    slot = local.LightIndex;
                    break;
                }
            }

            slots[i] = slot;
        }

        return slots;
    }

    /// <summary>
    /// One frame's tiled lights, end to end: active locals gathered, mask and budget applied by
    /// <see cref="Assign"/>, survivors packed by <see cref="PackLights"/> in table order with shadow slots
    /// resolved. Both receivers call this and upload what comes back; neither re-derives mask, budget or slots.
    /// The directional light is not looked at here — it keeps its single slot in each backend's own upload.
    /// </summary>
    /// <param name="camera">The frame's camera basis.</param>
    /// <param name="viewportWidth">Viewport width in pixels.</param>
    /// <param name="viewportHeight">Viewport height in pixels.</param>
    /// <param name="cameraMask">Layers the camera draws.</param>
    /// <param name="lights">The frame's lights (any type, any state — filtering happens here).</param>
    /// <param name="geometry">Visible geometry spheres, list-submitted and excluded alike (see <see cref="GeometrySpheres"/>).</param>
    /// <param name="shadows">The frame's shadow frame, for slot resolution.</param>
    /// <param name="encodeBakeFlags">The intensity sign convention of the receiving program family (see <see cref="PackLights"/>).</param>
    public static (TileAssignment Assignment, Vector4[] PackedRows) BuildTiledLights(
        CameraBasis camera,
        int viewportWidth,
        int viewportHeight,
        LayerMask cameraMask,
        IReadOnlyList<Light> lights,
        IReadOnlyList<TileGeometrySphere> geometry,
        Shadows.ShadowFrame shadows,
        bool encodeBakeFlags)
    {
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(shadows);

        var locals = new List<Light>();
        var tileLights = new List<TileLight>();
        foreach (Light light in lights)
        {
            if (!light.Enabled || light.GameObject is not { ActiveInHierarchy: true }
                || light.Type == LightType.Directional)
            {
                continue;
            }

            locals.Add(light);
            tileLights.Add(new TileLight(
                light.Transform.WorldPosition, light.Range, MathF.Abs(light.Intensity), light.CullingMask));
        }

        TileAssignment assignment = Assign(camera, viewportWidth, viewportHeight, cameraMask, tileLights, geometry);
        var table = new Light[assignment.SurvivingLights.Length];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = locals[assignment.SurvivingLights[i]];
        }

        Vector4[] packed = PackLights(table, ResolveShadowSlots(table, shadows), encodeBakeFlags);
        return (assignment, packed);
    }

    /// <summary>
    /// Shadow slot of a packed light, in the numbering the receivers' shadow arrays already use: the index
    /// within its own type's array (points and spots are separate spaces, as <c>LocalShadowFactor(type, index)</c>
    /// expects), or −1 when the light casts no local shadow this frame.
    /// </summary>
    public const int NoShadowSlot = -1;

    /// <summary>
    /// Packs the surviving lights into the table the receivers upload: <see cref="RowsPerLight"/> Float4 rows per
    /// light, in table order. Row 0 is position+range, row 1 colour+intensity, row 2 spot direction+cos(outer
    /// cone) (zero for points), row 3 spot cos(inner cone), shadow slot, type (0 point, 1 spot), spare. Intensity
    /// follows the current upload convention exactly: absolute value, negated when
    /// <paramref name="encodeBakeFlags"/> and the light contributes to lightmaps (the sign is the bake flag both
    /// shaders already read).
    /// </summary>
    /// <param name="lights">Point and spot lights in table order. Directional lights are not table entries (§4.3
    /// keeps the single directional slot) and are rejected rather than packed wrong.</param>
    /// <param name="shadowSlots">Per light, its <see cref="NoShadowSlot"/> or its index within its type's shadow array.</param>
    /// <param name="encodeBakeFlags">Whether the negative-intensity bake convention applies (the static program's).</param>
    public static Vector4[] PackLights(IReadOnlyList<Light> lights, IReadOnlyList<int> shadowSlots, bool encodeBakeFlags)
    {
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(shadowSlots);
        if (shadowSlots.Count != lights.Count)
        {
            throw new ArgumentException("Shadow slots are per light; the counts must agree.", nameof(shadowSlots));
        }

        var rows = new Vector4[lights.Count * RowsPerLight];
        for (int i = 0; i < lights.Count; i++)
        {
            Light light = lights[i];
            if (light.Type == LightType.Directional)
            {
                throw new InvalidOperationException(
                    "Directional lights have no table row: the single directional slot is uploaded separately (§4.3).");
            }

            Transform transform = light.Transform;
            float intensity = MathF.Abs(light.Intensity);
            if (encodeBakeFlags && light.ContributeToLightmap)
            {
                intensity = -intensity;
            }

            int row = i * RowsPerLight;
            rows[row] = new Vector4(transform.WorldPosition, light.Range);
            rows[row + 1] = new Vector4(light.Color, intensity);
            if (light.Type == LightType.Spot)
            {
                float inner = MathF.Cos(light.InnerConeAngle * (MathF.PI / 180f));
                float outer = MathF.Cos(light.OuterConeAngle * (MathF.PI / 180f));
                rows[row + 2] = new Vector4(transform.Forward, outer);
                rows[row + 3] = new Vector4(inner, shadowSlots[i], 1f, 0f);
            }
            else
            {
                rows[row + 2] = Vector4.Zero;
                rows[row + 3] = new Vector4(0f, shadowSlots[i], 0f, 0f);
            }
        }

        return rows;
    }

    /// <summary>
    /// A light sphere's approximate share of the screen, used only as the budget's ordering key: the squared
    /// relative radius (projected disc area against the screen's half-height), clamped to [0, 1]. A sphere that
    /// reaches the eye covers effectively everything and reports 1.
    /// </summary>
    public static float ScreenCoverage(Vector3 center, float radius, CameraBasis camera)
    {
        float depth = Vector3.Dot(center - camera.Eye, camera.Forward);
        if (depth <= radius)
        {
            return 1f;
        }

        float relative = radius / (depth * camera.TanHalfVerticalFov);
        return Math.Clamp(relative * relative, 0f, 1f);
    }

    /// <summary>
    /// The budget, applied in the open: when more lights survive the camera mask than the table holds, the
    /// survivors are the highest by (screen coverage, then intensity, then lowest original index) — the §4.3
    /// ordering — returned in ascending original order so tile lists stay deterministic. The caller logs the
    /// drop count from <see cref="TileAssignment.DroppedByBudget"/>; nothing here truncates silently.
    /// </summary>
    /// <param name="lights">The candidate lights (already mask-filtered by the caller, or the whole list).</param>
    /// <param name="camera">The frame's camera basis, for coverage.</param>
    /// <param name="budget">Table capacity; at or above the candidate count every candidate survives.</param>
    /// <returns>Surviving indices into <paramref name="lights"/>, ascending.</returns>
    public static int[] SelectWithinBudget(IReadOnlyList<TileLight> lights, CameraBasis camera, int budget)
    {
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentOutOfRangeException.ThrowIfNegative(budget);

        var candidates = new int[lights.Count];
        for (int i = 0; i < candidates.Length; i++)
        {
            candidates[i] = i;
        }

        return SelectWithinBudget(candidates, lights, camera, budget);
    }

    private static int[] SelectWithinBudget(
        IReadOnlyList<int> candidates, IReadOnlyList<TileLight> lights, CameraBasis camera, int budget)
    {
        if (candidates.Count <= budget)
        {
            return [.. candidates];
        }

        var ranked = new (int Index, float Coverage, float Intensity)[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            int index = candidates[i];
            TileLight light = lights[index];
            ranked[i] = (index, ScreenCoverage(light.Position, light.Range, camera), light.Intensity);
        }

        Array.Sort(ranked, static (a, b) =>
        {
            int byCoverage = b.Coverage.CompareTo(a.Coverage);
            if (byCoverage != 0) return byCoverage;
            int byIntensity = b.Intensity.CompareTo(a.Intensity);
            if (byIntensity != 0) return byIntensity;
            return a.Index.CompareTo(b.Index);
        });

        var survivors = new int[budget];
        for (int i = 0; i < budget; i++)
        {
            survivors[i] = ranked[i].Index;
        }

        Array.Sort(survivors);
        return survivors;
    }

    /// <summary>
    /// The conservative tile range a sphere can touch: every tile <see cref="SphereOverlapsTile"/> accepts lies
    /// inside it, and tiles outside it are never plane-tested. Computed from the sphere's AABB corners projected
    /// to NDC (a linear-fractional map attains its extremes at vertices while they stay in front of the eye);
    /// a box crossing the eye plane reports the full axis. An empty result is encoded Min &gt; Max.
    /// </summary>
    public static (int MinCol, int MinRow, int MaxCol, int MaxRow) CandidateTileRange(
        CameraBasis camera, int cols, int rows, Vector3 center, float radius)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cols);
        ArgumentOutOfRangeException.ThrowIfNegative(rows);

        float tanX = camera.TanHalfHorizontalFov;
        float tanY = camera.TanHalfVerticalFov;
        float minNdcX = float.PositiveInfinity, maxNdcX = float.NegativeInfinity;
        float minNdcY = float.PositiveInfinity, maxNdcY = float.NegativeInfinity;
        bool crossesEyePlane = false;
        bool anyInFront = false;

        for (int corner = 0; corner < 8; corner++)
        {
            var offset = new Vector3(
                (corner & 1) == 0 ? -radius : radius,
                (corner & 2) == 0 ? -radius : radius,
                (corner & 4) == 0 ? -radius : radius);
            Vector3 relative = center + offset - camera.Eye;
            float z = Vector3.Dot(relative, camera.Forward);
            if (z <= 0f)
            {
                crossesEyePlane = true;
                continue;
            }

            anyInFront = true;
            float ndcX = Vector3.Dot(relative, camera.Right) / (z * tanX);
            float ndcY = Vector3.Dot(relative, camera.Up) / (z * tanY);
            minNdcX = Math.Min(minNdcX, ndcX);
            maxNdcX = Math.Max(maxNdcX, ndcX);
            minNdcY = Math.Min(minNdcY, ndcY);
            maxNdcY = Math.Max(maxNdcY, ndcY);
        }

        if (!anyInFront)
        {
            return (1, 1, 0, 0);
        }

        if (crossesEyePlane)
        {
            minNdcX = minNdcY = -1f;
            maxNdcX = maxNdcY = 1f;
        }

        int minCol = Math.Clamp((int)MathF.Floor((minNdcX + 1f) * 0.5f * cols), 0, cols - 1);
        int maxCol = Math.Clamp((int)MathF.Floor((maxNdcX + 1f) * 0.5f * cols), 0, cols - 1);
        int minRow = Math.Clamp((int)MathF.Floor((1f - maxNdcY) * 0.5f * rows), 0, rows - 1);
        int maxRow = Math.Clamp((int)MathF.Floor((1f - minNdcY) * 0.5f * rows), 0, rows - 1);
        return (minCol, minRow, maxCol, maxRow);
    }

    /// <summary>True when the sphere intersects tile (<paramref name="col"/>, <paramref name="row"/>)'s frustum
    /// slice: the four side planes through the eye, then near and far. This is the test assignment trusts;
    /// <see cref="CandidateTileRange"/> only decides where it is worth asking.</summary>
    public static bool SphereOverlapsTile(
        CameraBasis camera, int cols, int rows, int col, int row, Vector3 center, float radius)
    {
        (Vector3 left, Vector3 right, Vector3 bottom, Vector3 top) =
            TileSideNormals(camera, cols, rows, col, row);
        return SphereOverlapsTile(camera, center, radius, left, right, bottom, top);
    }

    private static bool SphereOverlapsTile(
        CameraBasis camera, Vector3 center, float radius,
        Vector3 left, Vector3 right, Vector3 bottom, Vector3 top)
    {
        Vector3 relative = center - camera.Eye;
        if (Vector3.Dot(relative, left) < -radius
            || Vector3.Dot(relative, right) < -radius
            || Vector3.Dot(relative, bottom) < -radius
            || Vector3.Dot(relative, top) < -radius)
        {
            return false;
        }

        float depth = Vector3.Dot(relative, camera.Forward);
        return depth >= camera.NearPlane - radius && depth <= camera.FarPlane + radius;
    }

    /// <summary>
    /// The frame's assignment. Mask first (a light meeting none of the camera's layers is gone, however bright),
    /// budget second (coverage, then intensity — counted, never silent), depth ranges from the geometry spheres,
    /// then per-light sphere tests against the tiles its candidate range allows, depth-gated by those ranges.
    /// </summary>
    /// <param name="camera">The frame's camera basis.</param>
    /// <param name="viewportWidth">Viewport width in pixels (tile grid columns).</param>
    /// <param name="viewportHeight">Viewport height in pixels (tile grid rows).</param>
    /// <param name="cameraMask">Layers the camera draws; lights reaching none of them are excluded.</param>
    /// <param name="lights">Every local light in the scene, in stable order — survivors are indices into this list.</param>
    /// <param name="geometry">Visible geometry spheres (the render list's submesh bounds) for tile depth ranges.</param>
    /// <param name="lightBudget">Table capacity; see <see cref="SelectWithinBudget"/>.</param>
    public static TileAssignment Assign(
        CameraBasis camera,
        int viewportWidth,
        int viewportHeight,
        LayerMask cameraMask,
        IReadOnlyList<TileLight> lights,
        IReadOnlyList<TileGeometrySphere> geometry,
        int lightBudget = DefaultLightBudget)
    {
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentOutOfRangeException.ThrowIfNegative(lightBudget);
        if (camera.TanHalfVerticalFov <= 0f || camera.Aspect <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(camera), "Assignment needs a real camera: positive tangent and aspect.");
        }

        (int cols, int rows) = GridDimensions(viewportWidth, viewportHeight);
        var assignment = new TileAssignment(cols, rows);

        var candidates = new List<int>();
        for (int i = 0; i < lights.Count; i++)
        {
            if ((lights[i].CullingMask.Value & cameraMask.Value) != 0)
            {
                candidates.Add(i);
            }
        }

        int[] survivors = SelectWithinBudget(candidates, lights, camera, lightBudget);
        assignment.SurvivingLights = survivors;
        assignment.DroppedByBudget = candidates.Count - survivors.Length;

        if (survivors.Length == 0 || geometry.Count == 0)
        {
            return assignment;
        }

        int tileCount = cols * rows;
        var sideNormals = new Vector3[tileCount * 4];
        for (int row = 0; row < rows; row++)
        {
            for (int col = 0; col < cols; col++)
            {
                int tile = row * cols + col;
                (sideNormals[tile * 4], sideNormals[tile * 4 + 1], sideNormals[tile * 4 + 2], sideNormals[tile * 4 + 3]) =
                    TileSideNormals(camera, cols, rows, col, row);
            }
        }

        // Tile depth ranges from the geometry: every sphere that touches the slice widens the range by its own
        // depth span. Conservative in the only direction that matters — a range can overstate, never understate.
        float[] depthMin = assignment.TileDepthRanges.Select(range => range.X).ToArray();
        float[] depthMax = assignment.TileDepthRanges.Select(range => range.Y).ToArray();
        foreach (TileGeometrySphere sphere in geometry)
        {
            (int minCol, int minRow, int maxCol, int maxRow) =
                CandidateTileRange(camera, cols, rows, sphere.Center, sphere.Radius);
            float depth = Vector3.Dot(sphere.Center - camera.Eye, camera.Forward);
            for (int row = minRow; row <= maxRow; row++)
            {
                for (int col = minCol; col <= maxCol; col++)
                {
                    int tile = row * cols + col;
                    if (!SphereOverlapsTile(camera, sphere.Center, sphere.Radius,
                            sideNormals[tile * 4], sideNormals[tile * 4 + 1], sideNormals[tile * 4 + 2], sideNormals[tile * 4 + 3]))
                    {
                        continue;
                    }

                    depthMin[tile] = Math.Min(depthMin[tile], depth - sphere.Radius);
                    depthMax[tile] = Math.Max(depthMax[tile], depth + sphere.Radius);
                }
            }
        }

        for (int tile = 0; tile < tileCount; tile++)
        {
            if (depthMax[tile] >= depthMin[tile])
            {
                assignment.TileDepthRanges[tile] = new Vector2(
                    Math.Clamp(depthMin[tile], camera.NearPlane, camera.FarPlane),
                    Math.Clamp(depthMax[tile], camera.NearPlane, camera.FarPlane));
            }
        }

        // Light assignment: survivors in table order; depth ranges gate before the plane tests run.
        var perTile = new List<int>?[tileCount];
        for (int slot = 0; slot < survivors.Length; slot++)
        {
            TileLight light = lights[survivors[slot]];
            (int minCol, int minRow, int maxCol, int maxRow) =
                CandidateTileRange(camera, cols, rows, light.Position, light.Range);
            float depth = Vector3.Dot(light.Position - camera.Eye, camera.Forward);
            float lightMin = depth - light.Range;
            float lightMax = depth + light.Range;

            for (int row = minRow; row <= maxRow; row++)
            {
                for (int col = minCol; col <= maxCol; col++)
                {
                    int tile = row * cols + col;
                    if (depthMax[tile] < depthMin[tile]
                        || lightMax < assignment.TileDepthRanges[tile].X
                        || lightMin > assignment.TileDepthRanges[tile].Y)
                    {
                        continue;
                    }

                    if (!SphereOverlapsTile(camera, light.Position, light.Range,
                            sideNormals[tile * 4], sideNormals[tile * 4 + 1], sideNormals[tile * 4 + 2], sideNormals[tile * 4 + 3]))
                    {
                        continue;
                    }

                    (perTile[tile] ??= []).Add(slot);
                }
            }
        }

        int total = perTile.Sum(tile => tile?.Count ?? 0);
        var indices = new int[total];
        int cursor = 0;
        for (int tile = 0; tile < tileCount; tile++)
        {
            assignment.TileOffsets[tile] = cursor;
            if (perTile[tile] is { } list)
            {
                list.CopyTo(indices, cursor);
                cursor += list.Count;
            }
        }

        assignment.TileOffsets[tileCount] = cursor;
        assignment.LightIndices = indices;
        return assignment;
    }

    private static (Vector3 Left, Vector3 Right, Vector3 Bottom, Vector3 Top) TileSideNormals(
        CameraBasis camera, int cols, int rows, int col, int row)
    {
        float tanX = camera.TanHalfHorizontalFov;
        float tanY = camera.TanHalfVerticalFov;
        float x0 = -1f + 2f * col / cols;
        float x1 = x0 + 2f / cols;
        float yTop = 1f - 2f * row / rows;
        float yBottom = yTop - 2f / rows;

        Vector3 Ray(float ndcX, float ndcY) =>
            camera.Forward + camera.Right * (ndcX * tanX) + camera.Up * (ndcY * tanY);

        Vector3 bottomLeft = Ray(x0, yBottom);
        Vector3 bottomRight = Ray(x1, yBottom);
        Vector3 topLeft = Ray(x0, yTop);
        Vector3 topRight = Ray(x1, yTop);
        Vector3 centerRay = Ray((x0 + x1) * 0.5f, (yTop + yBottom) * 0.5f);

        // Each side plane passes through the eye; its normal is the cross of the edge's two rays, oriented so the
        // tile's own centre ray sits on the positive side — handedness-proof, whatever the basis convention.
        Vector3 Orient(Vector3 normal) =>
            Vector3.Dot(normal, centerRay) >= 0f ? Vector3.Normalize(normal) : Vector3.Normalize(-normal);

        return (
            Orient(Vector3.Cross(bottomLeft, topLeft)),
            Orient(Vector3.Cross(topRight, bottomRight)),
            Orient(Vector3.Cross(bottomRight, bottomLeft)),
            Orient(Vector3.Cross(topLeft, topRight)));
    }
}
