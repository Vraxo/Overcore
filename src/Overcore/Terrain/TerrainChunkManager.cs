using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

internal sealed class TerrainChunkManager
{
    private readonly Terrain _terrain;
    internal TerrainChunkManager(Terrain terrain) { _terrain = terrain; }

    private bool Enabled => _terrain.Enabled;
    private bool IsDestroyed => _terrain.IsDestroyed;
    private bool HasAwoken => _terrain.HasAwoken;

    internal void BuildChunks()
    {
        DestroyChunks();
        if (_terrain._data is null || _terrain.GameObject is null || IsDestroyed)
        {
            return;
        }

        int cellsX = _terrain._data.CellCountX;
        int cellsZ = _terrain._data.CellCountZ;
        float sizeX = _terrain._data.WorldSize.X;
        float sizeZ = _terrain._data.WorldSize.Z;
        _terrain.ChunkCountX = Math.Max(1, (int)MathF.Ceiling(sizeX / MathF.Max(1f, _terrain._chunkSize)));
        _terrain.ChunkCountZ = Math.Max(1, (int)MathF.Ceiling(sizeZ / MathF.Max(1f, _terrain._chunkSize)));
        _terrain.ChunkCountX = Math.Min(_terrain.ChunkCountX, cellsX);
        _terrain.ChunkCountZ = Math.Min(_terrain.ChunkCountZ, cellsZ);

        Distribute(cellsX, _terrain.ChunkCountX, _terrain._columnSampleStarts, _terrain._columnCells);
        Distribute(cellsZ, _terrain.ChunkCountZ, _terrain._rowSampleStarts, _terrain._rowCells);

        for (int z = 0; z < _terrain.ChunkCountZ; z++)
        {
            for (int x = 0; x < _terrain.ChunkCountX; x++)
            {
                int sampleX = _terrain._columnSampleStarts[x];
                int sampleZ = _terrain._rowSampleStarts[z];
                TerrainMeshChunk chunk = new(
                    _terrain._data,
                    x,
                    z,
                    sampleX,
                    sampleZ,
                    _terrain._columnCells[x] + 1,
                    _terrain._rowCells[z] + 1);
                _terrain._chunkMeshes.Add(chunk);

                GameObject chunkObject = new($"{_terrain.GameObject!.Name} Chunk {x},{z}")
                {
                    Layer = _terrain._chunkLayer
                };
                chunkObject.SetActiveWithoutNotification(false);
                TerrainChunkRenderer chunkRenderer = new()
                {
                    Chunk = chunk,
                    CastShadows = _terrain._castShadows
                };
                chunkObject.AddComponent(chunkRenderer);
                chunkObject.AddComponent(new MeshRenderer
                {
                    Mesh = chunk.Mesh,
                    MeshName = string.Empty,
                    Material = _terrain._material,
                    CastShadows = _terrain._castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off
                });
                if (_terrain._generateCollider)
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

                _terrain.TransformSync.SyncChunkTransform(chunkObject);
                chunkObject.SetActive(_terrain.ShouldRender);
                _terrain._chunks.Add(chunkObject);
            }
        }

        _terrain._built = true;
        _terrain._builtRevision = _terrain._data.Revision;
        _terrain._hasWorldMatrix = false;
        _terrain.TransformSync.SyncWorldTransform();
        TerrainRuntime.InvalidateRenderObjects();
        TerrainRuntime.SyncPhysics();
    }

    internal void DestroyChunks()
    {
        foreach (GameObject chunk in _terrain._chunks)
        {
            if (!chunk.IsDestroyed)
            {
                GameObject.DestroyImmediate(chunk);
            }
        }

        _terrain._chunks.Clear();
        _terrain._chunkMeshes.Clear();
        _terrain._columnSampleStarts.Clear();
        _terrain._rowSampleStarts.Clear();
        _terrain._columnCells.Clear();
        _terrain._rowCells.Clear();
        _terrain.ChunkCountX = 0;
        _terrain.ChunkCountZ = 0;
        _terrain._built = false;
        _terrain._builtRevision = -1;
        _terrain._hasWorldMatrix = false;
        TerrainRuntime.InvalidateRenderObjects();
    }

    /// <summary>Destroys generated chunks without touching the Terrain component itself.</summary>
    internal void DestroyGeneratedChunks()
    {
        DestroyChunks();
    }

    internal bool ChunksAreAlive() =>
        _terrain._chunkMeshes.Count == _terrain._chunks.Count && _terrain._chunks.All(chunk => !chunk.IsDestroyed);
    internal void ApplyChunkSettings()
    {
        foreach (GameObject chunk in _terrain._chunks)
        {
            if (chunk.IsDestroyed)
            {
                continue;
            }

            if (chunk.GetComponent<TerrainChunkRenderer>() is { } chunkRenderer)
            {
                chunkRenderer.CastShadows = _terrain._castShadows;
            }

            if (chunk.GetComponent<MeshRenderer>() is { } renderer)
            {
                renderer.Material = _terrain._material;
                renderer.CastShadows = _terrain._castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }
        }
    }

    internal void SetChunksActive(bool active)
    {
        foreach (GameObject chunk in _terrain._chunks)
        {
            if (!chunk.IsDestroyed && chunk.ActiveSelf != active)
            {
                chunk.SetActive(active);
            }
        }
    }

    internal static void Distribute(int cells, int parts, List<int> starts, List<int> sizes)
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
}
