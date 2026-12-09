using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

public sealed partial class Terrain : Component
{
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
}
