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

    /// <summary>
    /// A flat quad in the XY plane facing +Z, centred on the origin — the geometry sprites and
    /// billboards are made of. <paramref name="size"/> is the full width and height.
    /// </summary>
    public static Mesh CreateQuad(float size = 1f)
    {
        if (!float.IsFinite(size) || size <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "Quad size must be positive and finite.");
        }

        float half = size * 0.5f;
        var normal = new Vector3(0, 0, 1);
        Vertex[] vertices =
        {
            new(new(-half, -half, 0), normal, RgbaFloat.White, new(0, 0)),
            new(new(+half, -half, 0), normal, RgbaFloat.White, new(1, 0)),
            new(new(+half, +half, 0), normal, RgbaFloat.White, new(1, 1)),
            new(new(-half, +half, 0), normal, RgbaFloat.White, new(0, 1)),
        };

        // Same reversed winding as the plane: geometric normals end up opposite the vertex
        // normals, matching the cube and what the pipeline's culling expects.
        uint[] indices = { 0, 2, 1, 0, 3, 2 };

        return new(vertices, indices);
    }

    /// <summary>
    /// A UV sphere of the given radius (Unity's primitive sphere is radius 0.5), smooth-shaded
    /// with the seam duplicated so texture wraps cleanly. Pole rows collapse to points, so the
    /// triangles touching them are degenerate — they rasterise to nothing and only the ring
    /// bands carry surface.
    /// </summary>
    public static Mesh CreateSphere(float radius = 0.5f, int radialSegments = 24, int heightSegments = 16)
    {
        ValidatePrimitive(radius, radialSegments);
        if (heightSegments < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(heightSegments), heightSegments, "A sphere needs at least one height segment.");
        }

        List<LatheRing> profile = new(heightSegments + 1);
        for (int row = 0; row <= heightSegments; row++)
        {
            // Bottom pole to top pole so the profile ascends, as the lathe expects.
            float phi = MathF.PI - (MathF.PI * row / heightSegments);
            profile.Add(new LatheRing(radius * MathF.Sin(phi), radius * MathF.Cos(phi), MathF.Sin(phi), MathF.Cos(phi)));
        }

        return RevolveY(profile, radialSegments);
    }

    /// <summary>
    /// A cylinder along Y (Unity's primitive is radius 0.5, height 2). The side is smooth-shaded;
    /// the caps are flat fans, joined to the side by zero-height profile rows that carry the rim
    /// normals — the shading break sits exactly on the rim, where it belongs.
    /// </summary>
    public static Mesh CreateCylinder(float radius = 0.5f, float height = 2f, int radialSegments = 24)
    {
        ValidatePrimitive(radius, radialSegments);
        if (!float.IsFinite(height) || height <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Cylinder height must be positive and finite.");
        }

        float half = height * 0.5f;
        LatheRing[] profile =
        [
            new(0f, -half, 0f, -1f),
            new(radius, -half, 0f, -1f),
            new(radius, -half, 1f, 0f),
            new(radius, half, 1f, 0f),
            new(radius, half, 0f, 1f),
            new(0f, half, 0f, 1f),
        ];

        return RevolveY(profile, radialSegments);
    }

    /// <summary>A cone along Y: base at −height/2, apex at +height/2, capped at the base.</summary>
    public static Mesh CreateCone(float radius = 0.5f, float height = 1f, int radialSegments = 24)
    {
        ValidatePrimitive(radius, radialSegments);
        if (!float.IsFinite(height) || height <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Cone height must be positive and finite.");
        }

        float half = height * 0.5f;
        float slope = MathF.Sqrt((radius * radius) + (height * height));
        float normalRadial = height / slope;
        float normalUp = radius / slope;
        LatheRing[] profile =
        [
            new(0f, -half, 0f, -1f),
            new(radius, -half, 0f, -1f),
            new(radius, -half, normalRadial, normalUp),
            new(0f, half, normalRadial, normalUp),
        ];

        return RevolveY(profile, radialSegments);
    }

    /// <summary>
    /// A capsule along Y: a cylinder of <paramref name="cylinderHeight"/> between two hemispherical
    /// caps (Unity's primitive is radius 0.5 with a 1-unit cylinder section). Smooth-shaded
    /// throughout — the cap profile normals are the sphere normals, so the surface bends without
    /// a seam where cap meets side.
    /// </summary>
    public static Mesh CreateCapsule(
        float radius = 0.5f,
        float cylinderHeight = 1f,
        int radialSegments = 24,
        int capSegments = 8)
    {
        ValidatePrimitive(radius, radialSegments);
        if (!float.IsFinite(cylinderHeight) || cylinderHeight < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(cylinderHeight), cylinderHeight, "Capsule cylinder height must be zero or positive and finite.");
        }

        if (capSegments < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capSegments), capSegments, "A capsule needs at least one cap segment.");
        }

        float half = cylinderHeight * 0.5f;
        List<LatheRing> profile = new(capSegments * 2 + 2);

        // Bottom cap: pole (−π/2) up to its equator (0), centred at y = −half.
        for (int step = 0; step <= capSegments; step++)
        {
            float angle = -MathF.PI / 2f + (MathF.PI / 2f) * (step / (float)capSegments);
            profile.Add(new LatheRing(
                radius * MathF.Cos(angle),
                -half + (radius * MathF.Sin(angle)),
                MathF.Cos(angle),
                MathF.Sin(angle)));
        }

        // The top of the straight wall, with a purely radial normal so the wall shades flat
        // along its length instead of tilting into the top cap.
        profile.Add(new LatheRing(radius, half, 1f, 0f));

        // Top cap: equator (0) to the top pole (π/2), centred at y = +half.
        for (int step = 1; step <= capSegments; step++)
        {
            float angle = (MathF.PI / 2f) * (step / (float)capSegments);
            profile.Add(new LatheRing(
                radius * MathF.Cos(angle),
                half + (radius * MathF.Sin(angle)),
                MathF.Cos(angle),
                MathF.Sin(angle)));
        }

        return RevolveY(profile, radialSegments);
    }

    /// <summary>
    /// A torus around Y: <paramref name="majorRadius"/> to the tube centre,
    /// <paramref name="minorRadius"/> the tube radius — Lootopia's storm ring and pickup
    /// ring shape. <paramref name="tubularSegments"/> steps around the main circle,
    /// <paramref name="radialSegments"/> around the tube.
    /// </summary>
    public static Mesh CreateTorus(
        float majorRadius = 1f,
        float minorRadius = 0.25f,
        int tubularSegments = 64,
        int radialSegments = 16)
    {
        ValidatePrimitive(majorRadius, tubularSegments);
        if (!float.IsFinite(minorRadius) || minorRadius <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(minorRadius), minorRadius, "Torus tube radius must be positive and finite.");
        }

        if (radialSegments < 3)
        {
            throw new ArgumentOutOfRangeException(nameof(radialSegments), radialSegments, "A torus needs at least three radial segments.");
        }

        // The profile is the tube's circle, starting at its bottom and closing on itself;
        // revolved, the seam row coincides with the first and the surface is watertight.
        var profile = new List<LatheRing>(radialSegments + 1);
        for (int k = 0; k <= radialSegments; k++)
        {
            float theta = -MathF.PI / 2f + (MathF.Tau * k) / radialSegments;
            float cos = MathF.Cos(theta);
            float sin = MathF.Sin(theta);
            profile.Add(new LatheRing(
                majorRadius + (minorRadius * cos),
                minorRadius * sin,
                cos,
                sin));
        }

        return RevolveY(profile, tubularSegments);
    }

    private static void ValidatePrimitive(float radius, int radialSegments)
    {
        if (!float.IsFinite(radius) || radius <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "Primitive radius must be positive and finite.");
        }

        if (radialSegments < 3)
        {
            throw new ArgumentOutOfRangeException(nameof(radialSegments), radialSegments, "A primitive needs at least three radial segments.");
        }
    }

    /// <summary>One profile row of a lathe: where the surface sits, and which way it faces there.</summary>
    private readonly record struct LatheRing(float Radius, float Y, float NormalRadial, float NormalY);

    /// <summary>
    /// Revolves an ascending profile (bottom to top) around Y. The seam column is duplicated for
    /// clean UVs. Winding matches <see cref="CreateCube"/>: geometric normals oppose the vertex
    /// normals, which is what the pipeline's front-face convention expects (see CreatePlane).
    /// </summary>
    private static Mesh RevolveY(IReadOnlyList<LatheRing> profile, int radialSegments)
    {
        int columns = radialSegments + 1;
        int rows = profile.Count;
        Vertex[] vertices = new Vertex[columns * rows];
        for (int row = 0; row < rows; row++)
        {
            LatheRing ring = profile[row];
            float v = rows == 1 ? 0f : row / (float)(rows - 1);
            for (int column = 0; column < columns; column++)
            {
                float theta = (MathF.Tau * column) / radialSegments;
                float sin = MathF.Sin(theta);
                float cos = MathF.Cos(theta);
                vertices[(row * columns) + column] = new Vertex(
                    new Vector3(ring.Radius * sin, ring.Y, ring.Radius * cos),
                    new Vector3(ring.NormalRadial * sin, ring.NormalY, ring.NormalRadial * cos),
                    RgbaFloat.White,
                    new Vector2(column / (float)radialSegments, v));
            }
        }

        List<uint> indices = new((rows - 1) * radialSegments * 6);
        for (int row = 0; row < rows - 1; row++)
        {
            for (int column = 0; column < radialSegments; column++)
            {
                int a = (row * columns) + column;
                int b = a + columns;
                int c = a + 1;
                int d = b + 1;
                indices.Add((uint)a);
                indices.Add((uint)b);
                indices.Add((uint)c);
                indices.Add((uint)b);
                indices.Add((uint)d);
                indices.Add((uint)c);
            }
        }

        return new Mesh(vertices, indices.ToArray());
    }
}