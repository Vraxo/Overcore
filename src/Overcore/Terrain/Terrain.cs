using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

/// <summary>
/// A heightfield terrain, Unity's <c>Terrain</c>: owns the generated render and collision chunks for a
/// <see cref="TerrainData"/> asset and answers height queries in world space.
/// </summary>
/// <remarks>
/// <para>
/// Generated chunks are runtime implementation details. They are not in <see cref="Scene.GameObjects"/> and are
/// not transform children of the terrain, so hierarchy snapshots, scene saving, prefab saving and picking cannot
/// see them. <see cref="TerrainRuntime"/> submits them to the renderer and keeps their static colliders in the
/// physics world.
/// </para>
/// <para>
/// The <see cref="TerrainData"/> asset is the source of truth. After editing it, call <see cref="Rebuild"/> or let
/// the per-frame terrain sync notice its revision. A Terrain is not a <see cref="Script"/> and deliberately has no
/// ticking callback of its own.
/// </para>
/// </remarks>
public sealed class Terrain : Component
{
    private readonly List<GameObject> _chunks = [];
    private readonly List<TerrainMeshChunk> _chunkMeshes = [];
    private readonly List<int> _columnSampleStarts = [];
    private readonly List<int> _rowSampleStarts = [];
    private readonly List<int> _columnCells = [];
    private readonly List<int> _rowCells = [];

    private TerrainData? _data;
    private float _chunkSize = 64f;
    private bool _generateCollider = true;
    private bool _castShadows = true;
    private int _chunkLayer;
    private int _builtRevision = -1;
    private bool _built;
    private Matrix4x4 _lastWorldMatrix = Matrix4x4.Identity;
    private bool _hasWorldMatrix;

    /// <summary>The heightfield this terrain draws and collides with.</summary>
    public TerrainData? TerrainData
    {
        get => _data;
        set
        {
            if (ReferenceEquals(_data, value))
            {
                return;
            }

            _data = value;
            Invalidate();
        }
    }

    /// <summary>Target width and depth of each generated chunk, in terrain-local units.</summary>
    [Range(1f, 4096f, 1f)]
    public float ChunkSize
    {
        get => _chunkSize;
        set
        {
            value = Math.Clamp(value, 1f, 4096f);
            if (MathF.Abs(_chunkSize - value) < 0.0001f)
            {
                return;
            }

            _chunkSize = value;
            Invalidate();
        }
    }

    /// <summary>Whether chunks also generate static mesh collision, Unity's terrain collider.</summary>
    public bool GenerateCollider
    {
        get => _generateCollider;
        set
        {
            if (_generateCollider == value)
            {
                return;
            }

            _generateCollider = value;
            Invalidate();
        }
    }

    /// <summary>Whether generated chunk renderers cast shadows.</summary>
    public bool CastShadows
    {
        get => _castShadows;
        set
        {
            if (_castShadows == value)
            {
                return;
            }

            _castShadows = value;
            ApplyChunkSettings();
        }
    }

    /// <summary>Layer assigned to generated chunks, and therefore their colliders.</summary>
    [Range(0, 31, 1)]
    public int ChunkLayer
    {
        get => _chunkLayer;
        set
        {
            value = Math.Clamp(value, 0, 31);
            if (_chunkLayer == value)
            {
                return;
            }

            _chunkLayer = value;
            foreach (GameObject chunk in _chunks)
            {
                if (!chunk.IsDestroyed)
                {
                    chunk.Layer = value;
                }
            }
        }
    }

    /// <summary>The generated chunks in row-major order. Empty until the terrain is built.</summary>
    public IReadOnlyList<TerrainMeshChunk> Chunks
    {
        get
        {
            EnsureBuilt();
            return _chunkMeshes.ToArray();
        }
    }

    /// <summary>Number of generated chunks along X.</summary>
    public int ChunkCountX { get; private set; }

    /// <summary>Number of generated chunks along Z.</summary>
    public int ChunkCountZ { get; private set; }

    /// <summary>The terrain's world-space bounds, including its full vertical range.</summary>
    public BoundingBox WorldBounds
    {
        get
        {
            if (_data is null || GameObject is null)
            {
                Vector3 position = GameObject?.Transform.WorldPosition ?? Vector3.Zero;
                return new BoundingBox { Min = position, Max = position };
            }

            return TransformBounds(_data.LocalBounds, Transform.GetModelMatrix());
        }
    }

    /// <summary>The terrain's local-space bounds.</summary>
    public BoundingBox LocalBounds => _data?.LocalBounds ?? new BoundingBox
    {
        Min = Vector3.Zero,
        Max = Vector3.Zero
    };

    /// <summary>True while the terrain should contribute generated objects to the rendered frame.</summary>
    internal bool ShouldRender =>
        Enabled && !IsDestroyed && GameObject is { ActiveInHierarchy: true };

    public override void Awake()
    {
        EnsureBuilt();
    }

    public override void OnEnable()
    {
        EnsureBuilt();
        TerrainRuntime.Register(this);
        SetChunksActive(true);
        TerrainRuntime.InvalidateRenderObjects();
    }

    public override void OnDisable()
    {
        SetChunksActive(false);
        TerrainRuntime.Unregister(this);
        TerrainRuntime.InvalidateRenderObjects();
    }

    public override void OnDestroy()
    {
        TerrainRuntime.Unregister(this);
        DestroyChunks();
        TerrainRuntime.InvalidateRenderObjects();
    }

    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _chunks.Clear();
        _chunkMeshes.Clear();
        _columnSampleStarts.Clear();
        _rowSampleStarts.Clear();
        _columnCells.Clear();
        _rowCells.Clear();
        _built = false;
        _builtRevision = -1;
        _hasWorldMatrix = false;
        ChunkCountX = 0;
        ChunkCountZ = 0;
    }

    /// <summary>
    /// Rebuilds every chunk from the current <see cref="TerrainData"/>. Use after changing samples directly with
    /// <see cref="TerrainData.SetSample"/> when an immediate result is needed.
    /// </summary>
    public void Rebuild()
    {
        _built = false;
        _builtRevision = -1;
        EnsureBuilt();
    }

    /// <summary>
    /// Returns the terrain height at a world-space X/Z. Points outside the terrain clamp to its edge, matching
    /// the generated mesh and heightfield samples.
    /// </summary>
    public float GetHeight(Vector3 worldPosition) => GetHeight(worldPosition.X, worldPosition.Z);

    /// <summary>
    /// Returns the terrain height at a world-space X/Z. Points outside the terrain clamp to its edge.
    /// </summary>
    public float GetHeight(float worldX, float worldZ)
    {
        if (TrySampleSurface(worldX, worldZ, out float surfaceY, out _))
        {
            return surfaceY;
        }

        if (_data is null || GameObject is null)
        {
            return GameObject?.Transform.WorldPosition.Y ?? 0f;
        }

        // Outside the footprint the query clamps to the edge, matching the heightfield sampler and the generated
        // skirt-free mesh. The clamp happens before the transform so a rotated terrain reports its edge height.
        Matrix4x4 model = Transform.GetModelMatrix();
        if (!Matrix4x4.Invert(model, out Matrix4x4 inverse))
        {
            return Transform.WorldPosition.Y;
        }

        Vector3 local = Vector3.Transform(new Vector3(worldX, 0f, worldZ), inverse);
        float x = Math.Clamp(local.X, 0f, _data.WorldSize.X);
        float z = Math.Clamp(local.Z, 0f, _data.WorldSize.Z);
        return Vector3.Transform(new Vector3(x, _data.GetHeightLocal(x, z), z), model).Y;
    }

    /// <summary>
    /// The terrain's upward surface normal at a world-space X/Z, from the same central-difference filter as the
    /// mesh normals.
    /// </summary>
    public Vector3 GetNormal(Vector3 worldPosition)
    {
        if (TrySampleSurface(worldPosition.X, worldPosition.Z, out _, out Vector3 surfaceNormal))
        {
            return surfaceNormal;
        }

        if (_data is null || GameObject is null)
        {
            return Vector3.UnitY;
        }

        // Outside the footprint, report the normal the clamped heightfield would have. Sampling GetHeight keeps the
        // fallback consistent with the edge-height semantics above.
        float step = MathF.Max(0.001f, MathF.Min(_data.CellSizeX, _data.CellSizeZ));
        float left = GetHeight(worldPosition.X - step, worldPosition.Z);
        float right = GetHeight(worldPosition.X + step, worldPosition.Z);
        float down = GetHeight(worldPosition.X, worldPosition.Z - step);
        float up = GetHeight(worldPosition.X, worldPosition.Z + step);
        Vector3 normal = Vector3.Cross(
            new Vector3(0f, up - down, 2f * step),
            new Vector3(2f * step, right - left, 0f));
        return normal.LengthSquared() > 1.0e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
    }

    /// <summary>True when a world-space X/Z falls inside the terrain's horizontal footprint.</summary>
    public bool Contains(float worldX, float worldZ)
    {
        // A vertical ray against the generated world-space triangles is the same footprint the renderer and
        // physics see, including a rotated or non-uniformly scaled terrain. Points outside it are outside.
        return TrySampleSurface(worldX, worldZ, out _, out _);
    }

    /// <summary>True when a world-space point is within the terrain's horizontal footprint.</summary>
    public bool Contains(Vector3 worldPosition) => Contains(worldPosition.X, worldPosition.Z);

    /// <summary>Returns a snapshot of the generated chunk at a chunk-grid coordinate, or null when out of range.</summary>
    public TerrainMeshChunk? GetChunk(int x, int z)
    {
        EnsureBuilt();
        if (x < 0 || z < 0 || x >= ChunkCountX || z >= ChunkCountZ)
        {
            return null;
        }

        int index = (z * ChunkCountX) + x;
        return index >= 0 && index < _chunkMeshes.Count ? _chunkMeshes[index] : null;
    }

    /// <summary>
    /// Returns the chunk that owns a world-space X/Z, or null when the point is outside the terrain.
    /// </summary>
    public TerrainMeshChunk? GetChunkAt(Vector3 worldPosition)
    {
        EnsureBuilt();
        if (_data is null || GameObject is null || _chunks.Count == 0)
        {
            return null;
        }

        Matrix4x4 model = Transform.GetModelMatrix();
        float bestDistance = float.MaxValue;
        int bestChunk = -1;
        for (int index = 0; index < _chunks.Count && index < _chunkMeshes.Count; index++)
        {
            if (_chunks[index].IsDestroyed)
            {
                continue;
            }

            if (RaycastChunk(
                    _chunkMeshes[index], model, worldPosition.X, worldPosition.Z,
                    out float distance, out _) && distance < bestDistance)
            {
                bestDistance = distance;
                bestChunk = index;
            }
        }

        return bestChunk >= 0 ? _chunkMeshes[bestChunk] : null;
    }

    internal bool OwnsChunk(GameObject chunk) => _chunks.Contains(chunk);

    /// <summary>Appends the generated objects that should be submitted for rendering this frame.</summary>
    internal void AppendRenderObjects(List<GameObject> destination)
    {
        foreach (GameObject chunk in _chunks)
        {
            if (!chunk.IsDestroyed && chunk.ActiveInHierarchy)
            {
                destination.Add(chunk);
            }
        }
    }

    /// <summary>
    /// Builds and registers the runtime objects when an editor shows a scene without starting its components.
    /// Safe to call repeatedly.
    /// </summary>
    internal void EnsureRuntimePresence()
    {
        if (!ShouldRender)
        {
            return;
        }

        EnsureBuilt();
        TerrainRuntime.Register(this);
    }

    /// <summary>Destroys generated chunks without touching the Terrain component itself.</summary>
    internal void DestroyGeneratedChunks()
    {
        DestroyChunks();
    }

    /// <summary>
    /// Removes generated objects when this terrain's authored object has left the active scene. The component is
    /// not destroyed here: an editor may still hold a reference while a scene is being swapped.
    /// </summary>
    internal void SuspendForSceneChange()
    {
        SetChunksActive(false);
        DestroyChunks();
    }

    /// <summary>
    /// Registers or unregisters generated colliders against the physics world that owns them. A collider may have
    /// been registered to a world that has since been replaced (editor play/stop, scene switch), so ownership is
    /// explicit rather than inferred from the current active world.
    /// </summary>
    internal void SyncPhysicsRegistration(PhysicsSystem? world, bool physicsEnabled)
    {
        bool sceneStarted = GameObject?.scene?.IsStarted == true;
        bool shouldBeRegistered = world is not null
            && physicsEnabled
            && _generateCollider
            && ShouldRender
            && sceneStarted;

        foreach (GameObject chunkObject in _chunks)
        {
            if (chunkObject.IsDestroyed)
            {
                continue;
            }

            MeshCollider? collider = chunkObject.GetComponent<MeshCollider>();
            if (collider is null)
            {
                continue;
            }

            bool registeredHere = collider.IsRegistered
                && ReferenceEquals(collider.RegisteredWorld, world);
            bool shouldRun = shouldBeRegistered && chunkObject.ActiveInHierarchy;

            if (!shouldRun || !registeredHere)
            {
                if (collider.IsRegistered)
                {
                    collider.UnregisterFromWorld();
                }

                if (!shouldRun)
                {
                    continue;
                }
            }

            if (!collider.IsRegistered)
            {
                collider.RegisterTo(world!);
            }
        }
    }

    /// <summary>Rebuilds dirty source data and keeps generated chunk transforms aligned with the terrain.</summary>
    internal void SyncDirtyData()
    {
        if (GameObject is null || IsDestroyed)
        {
            return;
        }

        if (_data is null)
        {
            if (_chunks.Count > 0)
            {
                DestroyChunks();
            }

            return;
        }

        if (!_built || _builtRevision != _data.Revision || !ChunksAreAlive())
        {
            BuildChunks();
            return;
        }

        bool activeChanged = false;
        if (!ShouldRender)
        {
            if (_chunks.Any(chunk => chunk.ActiveSelf))
            {
                SetChunksActive(false);
                activeChanged = true;
            }
        }
        else if (_chunks.Any(chunk => !chunk.ActiveSelf))
        {
            SetChunksActive(true);
            activeChanged = true;
        }

        if (activeChanged)
        {
            TerrainRuntime.InvalidateRenderObjects();
        }

        SyncWorldTransform();
        TerrainRuntime.SyncPhysics();
    }

    private void EnsureBuilt()
    {
        if (GameObject is null || IsDestroyed)
        {
            return;
        }

        if (_data is null)
        {
            if (_chunks.Count > 0)
            {
                DestroyChunks();
            }

            return;
        }

        if (!_built || _builtRevision != _data.Revision || !ChunksAreAlive())
        {
            BuildChunks();
        }
    }

    private void BuildChunks()
    {
        DestroyChunks();
        if (_data is null || GameObject is null || IsDestroyed)
        {
            return;
        }

        int cellsX = _data.CellCountX;
        int cellsZ = _data.CellCountZ;
        float sizeX = _data.WorldSize.X;
        float sizeZ = _data.WorldSize.Z;
        ChunkCountX = Math.Max(1, (int)MathF.Ceiling(sizeX / MathF.Max(1f, _chunkSize)));
        ChunkCountZ = Math.Max(1, (int)MathF.Ceiling(sizeZ / MathF.Max(1f, _chunkSize)));
        ChunkCountX = Math.Min(ChunkCountX, cellsX);
        ChunkCountZ = Math.Min(ChunkCountZ, cellsZ);

        Distribute(cellsX, ChunkCountX, _columnSampleStarts, _columnCells);
        Distribute(cellsZ, ChunkCountZ, _rowSampleStarts, _rowCells);

        for (int z = 0; z < ChunkCountZ; z++)
        {
            for (int x = 0; x < ChunkCountX; x++)
            {
                int sampleX = _columnSampleStarts[x];
                int sampleZ = _rowSampleStarts[z];
                TerrainMeshChunk chunk = new(
                    _data,
                    x,
                    z,
                    sampleX,
                    sampleZ,
                    _columnCells[x] + 1,
                    _rowCells[z] + 1);
                _chunkMeshes.Add(chunk);

                GameObject chunkObject = new($"{GameObject.Name} Chunk {x},{z}")
                {
                    Layer = _chunkLayer
                };
                chunkObject.SetActiveWithoutNotification(false);
                TerrainChunkRenderer chunkRenderer = new()
                {
                    Chunk = chunk,
                    CastShadows = _castShadows
                };
                chunkObject.AddComponent(chunkRenderer);
                chunkObject.AddComponent(new MeshRenderer
                {
                    Mesh = chunk.Mesh,
                    MeshName = string.Empty,
                    Material = new Material(null, "White"),
                    CastShadows = _castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off
                });
                if (_generateCollider)
                {
                    chunkObject.AddComponent(new MeshCollider
                    {
                        SharedMesh = chunk.Mesh,
                        UseRenderMesh = false,
                        Convex = false,
                        CookingOptions = MeshColliderCookingOptions.CookForFasterSimulation |
                                         MeshColliderCookingOptions.EnableMeshCleaning |
                                         MeshColliderCookingOptions.UseFastMidphase,
                        SubmeshMask = ~0
                    });
                }

                SyncChunkTransform(chunkObject);
                chunkObject.SetActive(ShouldRender);
                _chunks.Add(chunkObject);
            }
        }

        _built = true;
        _builtRevision = _data.Revision;
        _hasWorldMatrix = false;
        SyncWorldTransform();
        TerrainRuntime.InvalidateRenderObjects();
        TerrainRuntime.SyncPhysics();
    }

    private void DestroyChunks()
    {
        foreach (GameObject chunk in _chunks)
        {
            if (!chunk.IsDestroyed)
            {
                GameObject.DestroyImmediate(chunk);
            }
        }

        _chunks.Clear();
        _chunkMeshes.Clear();
        _columnSampleStarts.Clear();
        _rowSampleStarts.Clear();
        _columnCells.Clear();
        _rowCells.Clear();
        ChunkCountX = 0;
        ChunkCountZ = 0;
        _built = false;
        _builtRevision = -1;
        _hasWorldMatrix = false;
        TerrainRuntime.InvalidateRenderObjects();
    }

    private bool ChunksAreAlive() =>
        _chunkMeshes.Count == _chunks.Count && _chunks.All(chunk => !chunk.IsDestroyed);

    private void Invalidate()
    {
        _built = false;
        if (GameObject is not null && HasAwoken && !IsDestroyed)
        {
            EnsureBuilt();
        }
    }

    private void ApplyChunkSettings()
    {
        foreach (GameObject chunk in _chunks)
        {
            if (chunk.IsDestroyed)
            {
                continue;
            }

            if (chunk.GetComponent<TerrainChunkRenderer>() is { } chunkRenderer)
            {
                chunkRenderer.CastShadows = _castShadows;
            }

            if (chunk.GetComponent<MeshRenderer>() is { } renderer)
            {
                renderer.CastShadows = _castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }
        }
    }

    private void SetChunksActive(bool active)
    {
        foreach (GameObject chunk in _chunks)
        {
            if (!chunk.IsDestroyed && chunk.ActiveSelf != active)
            {
                chunk.SetActive(active);
            }
        }
    }

    private void SyncWorldTransform()
    {
        if (GameObject is null)
        {
            return;
        }

        Matrix4x4 world = Transform.GetModelMatrix();
        if (_hasWorldMatrix && world.Equals(_lastWorldMatrix))
        {
            return;
        }

        _lastWorldMatrix = world;
        _hasWorldMatrix = true;
        foreach (GameObject chunk in _chunks)
        {
            if (!chunk.IsDestroyed)
            {
                SyncChunkTransform(chunk);
            }
        }

        if (IsActive)
        {
            TerrainRuntime.SyncPhysics();
        }
    }

    private void SyncChunkTransform(GameObject chunk)
    {
        Transform transform = Transform;
        transform.GetWorldTransform(out Vector3 position, out Quaternion rotation, out Vector3 scale);
        chunk.Transform.Position = position;
        chunk.Transform.Rotation = rotation;
        chunk.Transform.Scale = scale;
    }

    /// <summary>
    /// Finds where the world-space vertical line through X/Z meets the generated terrain triangles. The test is
    /// deliberately two-sided and happens in world space: the mesh's authored winding faces local +Y, so a terrain
    /// turned upside down (or an overhang) is still a surface a query can find, and the returned normal keeps the
    /// authored local-up orientation rather than flipping with the ray.
    /// </summary>
    private bool TrySampleSurface(float worldX, float worldZ, out float worldY, out Vector3 worldNormal)
    {
        worldY = 0f;
        worldNormal = Vector3.UnitY;
        if (_data is null || GameObject is null)
        {
            return false;
        }

        EnsureBuilt();
        if (_chunkMeshes.Count == 0)
        {
            return false;
        }

        BoundingBox bounds = WorldBounds;
        float margin = MathF.Max(1f, bounds.Max.Y - bounds.Min.Y + 1f);
        Vector3 origin = new(worldX, bounds.Max.Y + margin, worldZ);
        Vector3 direction = -Vector3.UnitY;
        float maxDistance = (bounds.Max.Y - bounds.Min.Y) + (2f * margin);
        Matrix4x4 model = Transform.GetModelMatrix();

        bool hit = false;
        float best = maxDistance;
        Vector3 bestNormal = Vector3.UnitY;
        for (int index = 0; index < _chunkMeshes.Count; index++)
        {
            if (index < _chunks.Count && _chunks[index].IsDestroyed)
            {
                continue;
            }

            if (RaycastChunk(
                    _chunkMeshes[index], model, origin, direction, best,
                    out float distance, out Vector3 normal) && distance <= best)
            {
                hit = true;
                best = distance;
                bestNormal = normal;
            }
        }

        if (!hit)
        {
            return false;
        }

        worldY = origin.Y - best;
        worldNormal = bestNormal;
        return true;
    }

    /// <summary>
    /// Intersects one chunk's triangles, transformed into world space by <paramref name="model"/>, with a
    /// world-space ray. Both windings are tested so the query is a surface query rather than Bepu's one-sided
    /// physics ray; the reported normal follows the authored triangle order.
    /// </summary>
    private static bool RaycastChunk(
        TerrainMeshChunk chunk,
        Matrix4x4 model,
        float worldX,
        float worldZ,
        out float distance,
        out Vector3 worldNormal)
    {
        distance = 0f;
        worldNormal = Vector3.UnitY;
        BoundingBox worldBounds = TransformBounds(chunk.LocalBounds, model);
        if (worldX < worldBounds.Min.X || worldX > worldBounds.Max.X ||
            worldZ < worldBounds.Min.Z || worldZ > worldBounds.Max.Z)
        {
            return false;
        }

        Vector3 origin = new(worldX, worldBounds.Max.Y + 1f, worldZ);
        Vector3 direction = -Vector3.UnitY;
        float maxDistance = (worldBounds.Max.Y - worldBounds.Min.Y) + 2f;
        return RaycastChunk(chunk, model, origin, direction, maxDistance, out distance, out worldNormal);
    }

    private static bool RaycastChunk(
        TerrainMeshChunk chunk,
        Matrix4x4 model,
        Vector3 worldOrigin,
        Vector3 worldDirection,
        float maxDistance,
        out float distance,
        out Vector3 worldNormal)
    {
        distance = 0f;
        worldNormal = Vector3.UnitY;

        Vertex[] vertices = chunk.Mesh.Vertices;
        uint[] indices = chunk.Mesh.Indices;
        bool hit = false;
        float best = maxDistance;
        Vector3 bestNormal = Vector3.UnitY;
        for (int index = 0; index + 2 < indices.Length; index += 3)
        {
            Vector3 a = Vector3.Transform(vertices[indices[index]].Position, model);
            Vector3 b = Vector3.Transform(vertices[indices[index + 1]].Position, model);
            Vector3 c = Vector3.Transform(vertices[indices[index + 2]].Position, model);

            bool front = RayTriangle(worldOrigin, worldDirection, a, b, c, out float frontT);
            bool back = RayTriangle(worldOrigin, worldDirection, a, c, b, out float backT);
            if (!front && !back)
            {
                continue;
            }

            bool useFront = front && (!back || frontT <= backT);
            float t = useFront ? frontT : backT;
            if (t < 0f || t > best)
            {
                continue;
            }

            hit = true;
            best = t;

            // Report the normal of the authored winding, whichever side of the surface the ray came from.
            Vector3 geometric = useFront
                ? Vector3.Cross(c - a, b - a)
                : Vector3.Cross(b - a, c - a);
            bestNormal = geometric.LengthSquared() > 1.0e-20f
                ? Vector3.Normalize(geometric)
                : Vector3.UnitY;
        }

        if (!hit)
        {
            return false;
        }

        distance = best;
        worldNormal = bestNormal;
        return true;
    }

    /// <summary>Bepu's one-sided clockwise-front triangle test, parameterized so winding is explicit.</summary>
    private static bool RayTriangle(
        Vector3 origin,
        Vector3 direction,
        Vector3 a,
        Vector3 b,
        Vector3 c,
        out float distance)
    {
        distance = 0f;
        Vector3 ab = b - a;
        Vector3 ac = c - a;
        Vector3 normal = Vector3.Cross(ac, ab);
        float denominator = -Vector3.Dot(direction, normal);
        if (denominator <= 0f)
        {
            return false;
        }

        Vector3 ao = origin - a;
        float t = Vector3.Dot(ao, normal);
        if (t < 0f)
        {
            return false;
        }

        Vector3 aoxd = Vector3.Cross(ao, direction);
        float v = -Vector3.Dot(ac, aoxd);
        if (v < 0f || v > denominator)
        {
            return false;
        }

        float w = Vector3.Dot(ab, aoxd);
        if (w < 0f || v + w > denominator)
        {
            return false;
        }

        distance = t / denominator;
        return true;
    }

    private Vector3 WorldToLocal(Vector3 worldPosition)
    {
        if (GameObject is null)
        {
            return worldPosition;
        }

        Matrix4x4 model = Transform.GetModelMatrix();
        return Matrix4x4.Invert(model, out Matrix4x4 inverse)
            ? Vector3.Transform(worldPosition, inverse)
            : worldPosition - Transform.WorldPosition;
    }

    private static int FindCellOwner(
        IReadOnlyList<int> starts,
        IReadOnlyList<int> cells,
        float sample)
    {
        for (int index = 0; index < starts.Count; index++)
        {
            float start = starts[index];
            float end = start + cells[index];
            if (sample >= start && sample <= end)
            {
                return index;
            }
        }

        return starts.Count - 1;
    }

    private static void Distribute(int cells, int parts, List<int> starts, List<int> sizes)
    {
        starts.Clear();
        sizes.Clear();
        int baseCells = cells / parts;
        int extra = cells % parts;
        int sample = 0;
        for (int index = 0; index < parts; index++)
        {
            int count = baseCells + (index < extra ? 1 : 0);
            starts.Add(sample);
            sizes.Add(count);
            sample += count;
        }
    }

    private static BoundingBox TransformBounds(BoundingBox local, Matrix4x4 transform)
    {
        Vector3[] corners =
        [
            new(local.Min.X, local.Min.Y, local.Min.Z),
            new(local.Max.X, local.Min.Y, local.Min.Z),
            new(local.Min.X, local.Max.Y, local.Min.Z),
            new(local.Min.X, local.Min.Y, local.Max.Z),
            new(local.Max.X, local.Max.Y, local.Min.Z),
            new(local.Max.X, local.Max.Y, local.Max.Z),
            new(local.Min.X, local.Max.Y, local.Max.Z),
            new(local.Max.X, local.Max.Y, local.Max.Z)
        ];
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Vector3 corner in corners)
        {
            Vector3 world = Vector3.Transform(corner, transform);
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
        }

        return new BoundingBox { Min = min, Max = max };
    }
}
