using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

public sealed partial class Terrain : Component
{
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

    /// <summary>Destroys generated chunks without touching the Terrain component itself.</summary>
    internal void DestroyGeneratedChunks()
    {
        DestroyChunks();
    }

    private bool ChunksAreAlive() =>
        _chunkMeshes.Count == _chunks.Count && _chunks.All(chunk => !chunk.IsDestroyed);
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
}
