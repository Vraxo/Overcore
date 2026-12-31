using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Utils;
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
    internal readonly List<GameObject> _chunks = [];
    internal readonly List<TerrainMeshChunk> _chunkMeshes = [];
    internal readonly List<int> _columnSampleStarts = [];
    internal readonly List<int> _rowSampleStarts = [];
    internal readonly List<int> _columnCells = [];
    internal readonly List<int> _rowCells = [];

    /// <summary>The texture a terrain shows until it is given one.</summary>
    private const string DefaultTextureName = "White";

    internal TerrainData? _data;
    internal Material _material = new(null, DefaultTextureName);
    internal float _chunkSize = 64f;
    internal bool _generateCollider = true;
    internal bool _castShadows = true;
    internal int _chunkLayer;
    internal int _builtRevision = -1;
    internal bool _built;
    internal Matrix4x4 _lastWorldMatrix = Matrix4x4.Identity;
    internal bool _hasWorldMatrix;

    internal TerrainChunkManager ChunkManager { get; }
    internal TerrainSampler Sampler { get; }
    internal TerrainRuntimeBridge RuntimeBridge { get; }
    internal TerrainTransformSync TransformSync { get; }

    public Terrain()
    {
        ChunkManager = new TerrainChunkManager(this);
        Sampler = new TerrainSampler(this);
        RuntimeBridge = new TerrainRuntimeBridge(this);
        TransformSync = new TerrainTransformSync(this);
    }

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
            ChunkManager.ApplyChunkSettings();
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

    /// <summary>
    /// What every chunk is drawn with: textures, tiling, colour and optionally a custom shader. Unity's
    /// <c>Terrain.materialTemplate</c>. The chunks share it, so a change to it shows on all of them at once, and its
    /// UVs run from 0 to 1 across the whole terrain.
    /// </summary>
    [HideInInspector]
    public Material Material
    {
        get => _material;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_material, value))
            {
                return;
            }

            _material = value;
            ChunkManager.ApplyChunkSettings();
        }
    }

    // The material's everyday controls, for the inspector. They are views of Material, which is what a scene saves.

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string BaseColorTextureName
    {
        get => _material.TextureName;
        set
        {
            _material.TextureName = string.IsNullOrWhiteSpace(value) ? DefaultTextureName : value;
            _material.TextureData = null;
            _material.Texture = null;
        }
    }

    /// <summary>How many times the textures repeat across the whole terrain.</summary>
    public Vector2 TextureTiling
    {
        get => _material.TextureTiling;
        set => _material.TextureTiling = value;
    }

    public Vector2 TextureOffset
    {
        get => _material.TextureOffset;
        set => _material.TextureOffset = value;
    }

    [ColorUsage]
    public Vector4 BaseColorFactor
    {
        get => _material.BaseColorFactor;
        set => _material.BaseColorFactor = value;
    }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string NormalTextureName
    {
        get => _material.NormalTextureName;
        set
        {
            _material.NormalTextureName = value;
            _material.NormalTextureData = null;
            _material.NormalTexture = null;
        }
    }

    [Range(0f, 1f, 0.01f)]
    public float MetallicFactor
    {
        get => _material.MetallicFactor;
        set => _material.MetallicFactor = value;
    }

    [Range(0.04f, 1f, 0.01f)]
    public float RoughnessFactor
    {
        get => _material.RoughnessFactor;
        set => _material.RoughnessFactor = value;
    }

    [DragDropTarget("ASSET_PATH_SHADER")]
    public string ShaderName
    {
        get => _material.ShaderName;
        set => _material.ShaderName = value ?? string.Empty;
    }

    /// <summary>The names above, which serialization leaves out in favour of the material itself.</summary>
    internal static readonly string[] MaterialViewNames =
    [
        nameof(BaseColorTextureName), nameof(TextureTiling), nameof(TextureOffset), nameof(BaseColorFactor),
        nameof(NormalTextureName), nameof(MetallicFactor), nameof(RoughnessFactor), nameof(ShaderName)
    ];

    /// <summary>The generated chunks in row-major order. Empty until the terrain is built.</summary>
    public IReadOnlyList<TerrainMeshChunk> Chunks
    {
        get
        {
            EnsureBuilt();
            return _chunkMeshes.ToArray();
        }
    }

    /// <summary>
    /// The generated chunk objects, row-major like <see cref="Chunks"/>. The chunks live outside the
    /// scene graph (the runtime bridge appends them to the frame's submission list), so a bake that
    /// walks scene objects — <c>Overcore.Navigation.NavMeshSurface.BuildNavMesh</c> — needs them handed
    /// to it directly. Empty until the terrain is built.
    /// </summary>
    public IReadOnlyList<GameObject> ChunkObjects
    {
        get
        {
            EnsureBuilt();
            return _chunks;
        }
    }

    /// <summary>Number of generated chunks along X.</summary>
    public int ChunkCountX { get; internal set; }

    /// <summary>Number of generated chunks along Z.</summary>
    public int ChunkCountZ { get; internal set; }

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

            return TerrainTransformSync.TransformBounds(_data.LocalBounds, Transform.GetModelMatrix());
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
        ChunkManager.SetChunksActive(true);
        TerrainRuntime.InvalidateRenderObjects();
    }
    public override void OnDisable()
    {
        ChunkManager.SetChunksActive(false);
        TerrainRuntime.Unregister(this);
        TerrainRuntime.InvalidateRenderObjects();
    }
    public override void OnDestroy()
    {
        TerrainRuntime.Unregister(this);
        ChunkManager.DestroyChunks();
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

    internal void Invalidate()
    {
        _built = false;
        if (GameObject is not null && HasAwoken && !IsDestroyed)
        {
            EnsureBuilt();
        }
    }
    internal void EnsureBuilt()
    {
        if (GameObject is null || IsDestroyed)
        {
            return;
        }

        if (_data is null)
        {
            if (_chunks.Count > 0)
            {
                ChunkManager.DestroyChunks();
            }

            return;
        }

        if (!_built || _builtRevision != _data.Revision || !ChunkManager.ChunksAreAlive())
        {
            ChunkManager.BuildChunks();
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
                ChunkManager.DestroyChunks();
            }

            return;
        }

        if (!_built || _builtRevision != _data.Revision || !ChunkManager.ChunksAreAlive())
        {
            ChunkManager.BuildChunks();
            return;
        }

        bool activeChanged = false;
        if (!ShouldRender)
        {
            if (_chunks.Any(chunk => chunk.ActiveSelf))
            {
                ChunkManager.SetChunksActive(false);
                activeChanged = true;
            }
        }
        else if (_chunks.Any(chunk => !chunk.ActiveSelf))
        {
            ChunkManager.SetChunksActive(true);
            activeChanged = true;
        }

        if (activeChanged)
        {
            TerrainRuntime.InvalidateRenderObjects();
        }

        TransformSync.SyncWorldTransform();
        TerrainRuntime.SyncPhysics();
    }

    // ---- Query facade -----------------------------------------------------------------------------------------

    /// <summary>Samples the terrain height at a world-space XZ position.</summary>
    public float GetHeight(Vector3 worldPosition) => Sampler.GetHeight(worldPosition);

    /// <summary>Samples the terrain height at a world-space XZ position.</summary>
    public float GetHeight(float worldX, float worldZ) => Sampler.GetHeight(worldX, worldZ);

    /// <summary>Samples the terrain's outward normal at a world-space XZ position.</summary>
    public Vector3 GetNormal(Vector3 worldPosition) => Sampler.GetNormal(worldPosition);

    /// <summary>True when the given world-space XZ point is inside the terrain footprint.</summary>
    public bool Contains(float worldX, float worldZ) => Sampler.Contains(worldX, worldZ);

    /// <summary>True when the given world-space XZ point is inside the terrain footprint.</summary>
    public bool Contains(Vector3 worldPosition) => Sampler.Contains(worldPosition);

    /// <summary>Returns the chunk at the given chunk coordinates, or null when out of range.</summary>
    public TerrainMeshChunk? GetChunk(int x, int z) => Sampler.GetChunk(x, z);

    /// <summary>Returns the chunk under a world-space point, or null when outside the terrain.</summary>
    public TerrainMeshChunk? GetChunkAt(Vector3 worldPosition) => Sampler.GetChunkAt(worldPosition);

    // ---- Runtime bridge facade --------------------------------------------------------------------------------

    internal bool OwnsChunk(GameObject chunk) => RuntimeBridge.OwnsChunk(chunk);
    internal void AppendRenderObjects(List<GameObject> destination) => RuntimeBridge.AppendRenderObjects(destination);
    internal void EnsureRuntimePresence() => RuntimeBridge.EnsureRuntimePresence();
    internal void SuspendForSceneChange() => RuntimeBridge.SuspendForSceneChange();
    internal void SyncPhysicsRegistration(PhysicsSystem? world, bool physicsEnabled) => RuntimeBridge.SyncPhysicsRegistration(world, physicsEnabled);
    internal void DestroyGeneratedChunks() => ChunkManager.DestroyGeneratedChunks();
}
