using System.Numerics;
using Veldrid;

namespace Overcore.Components;

/// <summary>A contiguous index range in a mesh and the material slot that shades it.</summary>
public readonly record struct MeshSubmesh(int IndexStart, int IndexCount, int MaterialIndex = 0);

/// <summary>A submesh's local-space bounds as a sphere: <see cref="Center"/> and the distance from it to the farthest
/// corner, <see cref="Radius"/>.</summary>
public readonly record struct SubmeshBounds(Vector3 Center, float Radius);

public class Mesh
{
    public Vertex[] Vertices { get; }
    public uint[] Indices { get; }
    public IReadOnlyList<MeshSubmesh> Submeshes { get; }
    public BoundingBox AABB { get; }
    private readonly List<MorphTarget> _morphTargets = [];
    private readonly Dictionary<MeshSubmesh, Vector3> _submeshBoundsCenters = [];
    private readonly Dictionary<MeshSubmesh, SubmeshBounds> _submeshBounds = [];

    public Mesh(Vertex[] vertices, uint[] indices, IReadOnlyList<MeshSubmesh>? submeshes = null)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(indices);

        Vertices = vertices;
        Indices = indices;
        Submeshes = submeshes is { Count: > 0 }
            ? submeshes.ToArray()
            : indices.Length > 0
                ? new[] { new MeshSubmesh(0, indices.Length) }
                : Array.Empty<MeshSubmesh>();
        AABB = CalculateAABB();
    }

    /// <summary>
    /// The mesh's morph targets (blend shapes), in weight order — the order the weights on its
    /// <see cref="SkinnedMesh"/> address them by. Empty for a mesh with no shapes.
    /// </summary>
    public IReadOnlyList<MorphTarget> MorphTargets => _morphTargets;

    /// <summary>Appends a morph target; its index is its weight index and never changes.</summary>
    public int AddMorphTarget(MorphTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _morphTargets.Add(target);
        return _morphTargets.Count - 1;
    }

    /// <summary>
    /// True when the mesh has fewer than 65,536 vertices, so its indices fit in a 16-bit buffer — the choice a
    /// backend makes between <c>UnsignedShort</c> and <c>UnsignedInt</c> draw calls.
    /// </summary>
    /// <remarks>
    /// Indices are 32-bit because a character routinely passes 65,535 vertices once it is split into UV seams;
    /// a <c>ushort</c> index array wrapped silently at that point and drew garbage. Small meshes still take the
    /// narrow path, so nothing that fits in 16 bits pays for the width.
    /// </remarks>
    public bool UsesSixteenBitIndices => Vertices.Length <= ushort.MaxValue + 1;

    /// <summary>Returns a submesh's local-space bounds center for depth-sorted transparent drawing.</summary>
    public Vector3 GetSubmeshBoundsCenter(MeshSubmesh submesh)
    {
        if (_submeshBoundsCenters.TryGetValue(submesh, out Vector3 cachedCenter))
            return cachedCenter;
        if (submesh.IndexCount == 0)
        {
            _submeshBoundsCenters[submesh] = Vector3.Zero;
            return Vector3.Zero;
        }
        if (submesh.IndexStart < 0 || submesh.IndexCount < 0 || submesh.IndexStart > Indices.Length - submesh.IndexCount)
            throw new ArgumentOutOfRangeException(nameof(submesh), "Submesh index range is outside the mesh index buffer.");

        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        bool found = false;
        int end = submesh.IndexStart + submesh.IndexCount;
        for (int i = submesh.IndexStart; i < end; i++)
        {
            uint index = Indices[i];
            if (index >= (uint)Vertices.Length)
                throw new InvalidDataException($"Mesh index {index} is outside the vertex buffer.");
            Vector3 position = Vertices[(int)index].Position;
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
            found = true;
        }

        Vector3 center = found ? (min + max) * 0.5f : Vector3.Zero;
        _submeshBoundsCenters[submesh] = center;
        return center;
    }

    /// <summary>
    /// A submesh's local-space bounds as a sphere: the centre and the distance from it to the farthest of its eight
    /// box corners. What <see cref="Overcore.Rendering.Culling.ViewCuller.IsSubmeshVisible"/> tests, and cached for the
    /// same reason the centre is — a renderer asks every submesh every frame and the answer cannot change, because a
    /// <see cref="Mesh"/> is immutable once built.
    /// </summary>
    /// <param name="submesh">The range to measure.</param>
    /// <returns>The centre; the radius is zero for an empty range and a degenerate submesh.</returns>
    public SubmeshBounds GetSubmeshBounds(MeshSubmesh submesh)
    {
        if (_submeshBounds.TryGetValue(submesh, out SubmeshBounds cached))
        {
            return cached;
        }

        if (submesh.IndexCount == 0)
        {
            _submeshBounds[submesh] = new SubmeshBounds(Vector3.Zero, 0f);
            return _submeshBounds[submesh];
        }

        if (submesh.IndexStart < 0 || submesh.IndexCount < 0 || submesh.IndexStart > Indices.Length - submesh.IndexCount)
            throw new ArgumentOutOfRangeException(nameof(submesh), "Submesh index range is outside the mesh index buffer.");

        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        bool found = false;
        int end = submesh.IndexStart + submesh.IndexCount;
        for (int i = submesh.IndexStart; i < end; i++)
        {
            uint index = Indices[i];
            if (index >= (uint)Vertices.Length)
                throw new InvalidDataException($"Mesh index {index} is outside the vertex buffer.");
            Vector3 position = Vertices[(int)index].Position;
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
            found = true;
        }

        Vector3 center = found ? (min + max) * 0.5f : Vector3.Zero;
        float radius = found ? (max - min).Length() * 0.5f : 0f;

        // The centre cache stays the authority for depth sorting; this one is set from the same measurement so the
        // two never disagree about where a submesh is.
        _submeshBoundsCenters[submesh] = center;
        _submeshBounds[submesh] = new SubmeshBounds(center, radius);

        return _submeshBounds[submesh];
    }

    private BoundingBox CalculateAABB()
    {
        if (Vertices.Length == 0)
        {
            return new() 
            { 
                Min = Vector3.Zero, 
                Max = Vector3.Zero 
            };
        }

        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);

        foreach (Vertex vertex in Vertices)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }

        return new()
        {
            Min = min,
            Max = max
        };
    }

    public static Mesh CreateCube()
    {
        Vertex[] vertices =
        {
            // Top (+Y)
            new(new(-0.5f, +0.5f, -0.5f), new(0, 1, 0), RgbaFloat.White, new(0, 0)),
            new(new(+0.5f, +0.5f, -0.5f), new(0, 1, 0), RgbaFloat.White, new(1, 0)),
            new(new(+0.5f, +0.5f, +0.5f), new(0, 1, 0), RgbaFloat.White, new(1, 1)),
            new(new(-0.5f, +0.5f, +0.5f), new(0, 1, 0), RgbaFloat.White, new(0, 1)),
            // Bottom (-Y)
            new(new(-0.5f, -0.5f, +0.5f), new(0, -1, 0), RgbaFloat.White, new(0, 0)),
            new(new(+0.5f, -0.5f, +0.5f), new(0, -1, 0), RgbaFloat.White, new(1, 0)),
            new(new(+0.5f, -0.5f, -0.5f), new(0, -1, 0), RgbaFloat.White, new(1, 1)),
            new(new(-0.5f, -0.5f, -0.5f), new(0, -1, 0), RgbaFloat.White, new(0, 1)),
            // Left (-X)
            new(new(-0.5f, +0.5f, -0.5f), new(-1, 0, 0), RgbaFloat.White, new(0, 0)),
            new(new(-0.5f, +0.5f, +0.5f), new(-1, 0, 0), RgbaFloat.White, new(1, 0)),
            new(new(-0.5f, -0.5f, +0.5f), new(-1, 0, 0), RgbaFloat.White, new(1, 1)),
            new(new(-0.5f, -0.5f, -0.5f), new(-1, 0, 0), RgbaFloat.White, new(0, 1)),
            // Right (+X)
            new(new(+0.5f, +0.5f, +0.5f), new(1, 0, 0), RgbaFloat.White, new(0, 0)),
            new(new(+0.5f, +0.5f, -0.5f), new(1, 0, 0), RgbaFloat.White, new(1, 0)),
            new(new(+0.5f, -0.5f, -0.5f), new(1, 0, 0), RgbaFloat.White, new(1, 1)),
            new(new(+0.5f, -0.5f, +0.5f), new(1, 0, 0), RgbaFloat.White, new(0, 1)),
            // Front (+Z)
            new(new(-0.5f, +0.5f, +0.5f), new(0, 0, 1), RgbaFloat.White, new(0, 0)),
            new(new(+0.5f, +0.5f, +0.5f), new(0, 0, 1), RgbaFloat.White, new(1, 0)),
            new(new(+0.5f, -0.5f, +0.5f), new(0, 0, 1), RgbaFloat.White, new(1, 1)),
            new(new(-0.5f, -0.5f, +0.5f), new(0, 0, 1), RgbaFloat.White, new(0, 1)),
            // Back (-Z)
            new(new(+0.5f, +0.5f, -0.5f), new(0, 0, -1), RgbaFloat.White, new(0, 0)),
            new(new(-0.5f, +0.5f, -0.5f), new(0, 0, -1), RgbaFloat.White, new(1, 0)),
            new(new(-0.5f, -0.5f, -0.5f), new(0, 0, -1), RgbaFloat.White, new(1, 1)),
            new(new(+0.5f, -0.5f, -0.5f), new(0, 0, -1), RgbaFloat.White, new(0, 1)),
        };

        uint[] indices =
        {
            0,1,2, 0,2,3,
            4,5,6, 4,6,7,
            8,9,10, 8,10,11,
            12,13,14, 12,14,15,
            16,17,18, 16,18,19,
            20,21,22, 20,22,23,
        };

        return new(vertices, indices);
    }

    public static Mesh CreatePlane(float size)
    {
        float halfSize = size * 0.5f;
        var normal = new Vector3(0, 1, 0);
        Vertex[] vertices =
        {
            new(new(-halfSize, 0, +halfSize), normal, RgbaFloat.White, new(0, 0)), // 0 (top-left)
            new(new(+halfSize, 0, +halfSize), normal, RgbaFloat.White, new(1, 0)), // 1 (top-right)
            new(new(+halfSize, 0, -halfSize), normal, RgbaFloat.White, new(1, 1)), // 2 (bottom-right)
            new(new(-halfSize, 0, -halfSize), normal, RgbaFloat.White, new(0, 1))  // 3 (bottom-left)
        };

        // Reversed winding order to be visible with existing pipeline state.
        // The original order (0,1,2) was being culled.
        uint[] indices =
        {
            0,2,1, 0,3,2
        };

        return new(vertices, indices);
    }
}