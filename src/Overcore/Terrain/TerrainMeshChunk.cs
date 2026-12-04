using Overcore.Components;
using System.Numerics;
using Veldrid;

namespace Overcore.Terrain;

/// <summary>One generated piece of a terrain: its sample bounds and the mesh that covers them.</summary>
public sealed class TerrainMeshChunk
{
    internal TerrainMeshChunk(
        TerrainData data,
        int x,
        int z,
        int sampleX,
        int sampleZ,
        int sampleWidth,
        int sampleLength)
    {
        Data = data;
        X = x;
        Z = z;
        SampleX = sampleX;
        SampleZ = sampleZ;
        SampleWidth = sampleWidth;
        SampleLength = sampleLength;
        Mesh = TerrainMeshBuilder.Build(data, sampleX, sampleZ, sampleWidth, sampleLength);
    }

    /// <summary>The heightfield the chunk was cut from.</summary>
    public TerrainData Data { get; }

    /// <summary>Chunk column in the terrain's chunk grid.</summary>
    public int X { get; }

    /// <summary>Chunk row in the terrain's chunk grid.</summary>
    public int Z { get; }

    /// <summary>First height sample covered by this chunk.</summary>
    public int SampleX { get; }

    /// <summary>First height sample row covered by this chunk.</summary>
    public int SampleZ { get; }

    /// <summary>Number of samples across this chunk.</summary>
    public int SampleWidth { get; }

    /// <summary>Number of sample rows in this chunk.</summary>
    public int SampleLength { get; }

    /// <summary>The generated triangle mesh, in terrain-local space.</summary>
    public Mesh Mesh { get; }

    /// <summary>Mesh bounds in terrain-local space.</summary>
    public BoundingBox LocalBounds => Mesh.AABB;
}

/// <summary>
/// Builds terrain meshes from samples. Normals come from the heightfield's gradient, so a chunk's edge normals use
/// the samples of the neighbouring chunk and there are no seams in the shading.
/// </summary>
public static class TerrainMeshBuilder
{
    /// <summary>Builds a mesh for an inclusive range of height samples.</summary>
    /// <param name="data">The source heightfield.</param>
    /// <param name="sampleX">First sample along X.</param>
    /// <param name="sampleZ">First sample along Z.</param>
    /// <param name="sampleWidth">Number of samples along X, at least two.</param>
    /// <param name="sampleLength">Number of samples along Z, at least two.</param>
    public static Mesh Build(
        TerrainData data,
        int sampleX,
        int sampleZ,
        int sampleWidth,
        int sampleLength)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleWidth, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleLength, 2);
        if (sampleX < 0 || sampleZ < 0 || sampleX + sampleWidth > data.Width || sampleZ + sampleLength > data.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleX),
                $"Sample rectangle ({sampleX}, {sampleZ}, {sampleWidth}, {sampleLength}) is outside " +
                $"a {data.Width}×{data.Length} heightfield.");
        }

        int vertexCount = sampleWidth * sampleLength;
        int cellCountX = sampleWidth - 1;
        int cellCountZ = sampleLength - 1;
        float[] heights = data.CopyHeights();
        float sizeX = MathF.Max(0.001f, data.WorldSize.X);
        float sizeZ = MathF.Max(0.001f, data.WorldSize.Z);
        float heightScale = MathF.Max(0.001f, data.WorldSize.Y);
        float stepX = sizeX / data.CellCountX;
        float stepZ = sizeZ / data.CellCountZ;
        float originX = sampleX * stepX;
        float originZ = sampleZ * stepZ;

        Vertex[] vertices = new Vertex[vertexCount];
        for (int z = 0; z < sampleLength; z++)
        {
            for (int x = 0; x < sampleWidth; x++)
            {
                int index = (z * sampleWidth) + x;
                int sourceX = sampleX + x;
                int sourceZ = sampleZ + z;
                float localX = originX + (x * stepX);
                float localZ = originZ + (z * stepZ);
                float height = heights[(sourceZ * data.Width) + sourceX] * heightScale;

                // Central differences span the two neighbouring samples; the 2 cancels in the normalized normal.
                float left = SampleHeight(data, heights, sourceX - 1, sourceZ, heightScale);
                float right = SampleHeight(data, heights, sourceX + 1, sourceZ, heightScale);
                float down = SampleHeight(data, heights, sourceX, sourceZ - 1, heightScale);
                float up = SampleHeight(data, heights, sourceX, sourceZ + 1, heightScale);
                Vector3 normal = Vector3.Normalize(new Vector3(
                    (left - right) / stepX,
                    2f,
                    (down - up) / stepZ));

                vertices[index] = new Vertex(
                    new Vector3(localX, height, localZ),
                    normal,
                    RgbaFloat.White,
                    new Vector2(localX / sizeX, localZ / sizeZ));
            }
        }

        // Match Mesh.CreatePlane and Mesh.CreateCube: the engine treats clockwise as front-facing, so the geometric
        // cross product points opposite the authored +Y normal. Reversing this makes the terrain invisible.
        uint[] indices = new uint[cellCountX * cellCountZ * 6];
        int cursor = 0;
        for (int z = 0; z < cellCountZ; z++)
        {
            for (int x = 0; x < cellCountX; x++)
            {
                uint topLeft = (uint)((z * sampleWidth) + x);
                uint topRight = topLeft + 1;
                uint bottomLeft = (uint)(((z + 1) * sampleWidth) + x);
                uint bottomRight = bottomLeft + 1;
                indices[cursor++] = topLeft;
                indices[cursor++] = topRight;
                indices[cursor++] = bottomLeft;
                indices[cursor++] = topRight;
                indices[cursor++] = bottomRight;
                indices[cursor++] = bottomLeft;
            }
        }

        return new Mesh(vertices, indices);
    }

    private static float SampleHeight(TerrainData data, float[] heights, int x, int z, float heightScale)
    {
        x = Math.Clamp(x, 0, data.Width - 1);
        z = Math.Clamp(z, 0, data.Length - 1);
        return heights[(z * data.Width) + x] * heightScale;
    }
}
