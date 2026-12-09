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
public sealed partial class Terrain : Component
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

    private void Invalidate()
    {
        _built = false;
        if (GameObject is not null && HasAwoken && !IsDestroyed)
        {
            EnsureBuilt();
        }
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
}
