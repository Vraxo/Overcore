using Overcore.Components;
using System.Numerics;

namespace Overcore.Rendering;

/// <summary>What one unwrap produced: how the mesh was split and how badly the flattening stretched it.</summary>
/// <param name="Charts">Charts packed into the atlas.</param>
/// <param name="CylindricalCharts">How many were unrolled around an axis instead of projected.</param>
/// <param name="MaxStretch">The worst edge stretched relative to the chart's mean scale — 1 is exact.</param>
/// <param name="MaxCompression">The worst edge compressed relative to that mean — 1 is exact.</param>
public readonly record struct LightmapUnwrapReport(int Charts, int CylindricalCharts, float MaxStretch, float MaxCompression);

/// <summary>
/// Builds lightmap UVs for a mesh that has none: split into charts at sharp edges, flatten each chart — unrolled
/// around a dominant axis when the chart is a developable ring, projected flat otherwise — and pack the charts into
/// the atlas with a gutter.
/// </summary>
/// <remarks>
/// <para>
/// This is the piece that stood between the template's lathe-built island and a baked lightmap. The per-triangle
/// fallback that preceded it gives every triangle its own cell, which is correct and useless: a 553 m circumference of
/// ground becomes thousands of 11.5 m cells, so the bake's occlusion is sampled per triangle rather than per surface
/// and the result is harlequin rather than shading.
/// </para>
/// <para>
/// **The cylindrical path is exact, and it is the one the island needs.** A chart whose face normals all lie close to
/// one plane is a surface of revolution about that plane's normal. Its angle is integrated along the mesh's own edges
/// rather than read from <c>atan2</c> per vertex: a per-vertex angle jumps by 2π at the branch cut, while a single
/// edge's angular step is small, so walking the chart gives one continuous angle — and the triangle that spans the
/// closing seam has its low corners lifted by 2π, which is exactly the cut an atlas needs. Arc length (θ · radius)
/// against height then has the same scale as the surface, so an unrolled ring bakes without stretch.
/// </para>
/// <para>
/// **Everything else is projected**, bucketed by dominant normal axis — which keeps each bucket's normals within about
/// 35°, and so bounds the distortion — and then grown into charts that cannot overlap: a triangle joins a chart only if
/// its projection is clear of everything already in it. That last rule is not decoration. A whole bucket projected at
/// once is silently wrong for any surface that doubles back on itself in that projection, and a helical ramp is the
/// cheapest example: two turns land on top of each other, two surfaces compete for the same texel, and the bake is
/// unreliable exactly where the light falls. None of this is conformal — least-squares conformal maps need a chart with
/// a boundary, which a closed chart does not have until it is cut — and <see cref="LightmapUnwrapReport"/> reports the
/// stretch so a caller can see it rather than guess.
/// </para>
/// </remarks>
public static class LightmapChartUnwrap
{
    /// <summary>Dihedral angle above which two triangles are different charts: 55° is Unity's default hard angle.</summary>
    private const float HardAngleCos = 0.573576436f;

    /// <summary>How far a chart's normals may tilt off the plane its axis is normal to, before it is not a ring.</summary>
    private const float CylinderNormalTolerance = 0.35f;

    /// <summary>Positions closer than this are the same vertex for chart adjacency.</summary>
    private const float WeldEpsilon = 1e-3f;

    /// <summary>
    /// Unwraps <paramref name="mesh"/> into lightmap UVs, one coordinate per index (so a seam can carry two). Returns
    /// false when the mesh cannot be unwrapped — no triangles, or charts that cannot be packed — leaving the caller to
    /// fall back.
    /// </summary>
    public static bool TryUnwrap(Mesh mesh, int resolution, int padding, out Vector2[] coordinates,
        out LightmapUnwrapReport report)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        coordinates = [];
        report = default;

        if (mesh.Indices.Length == 0 || mesh.Indices.Length % 3 != 0)
        {
            return false;
        }

        int triangles = mesh.Indices.Length / 3;
        int[] weld = WeldVertices(mesh);
        List<int>[] neighbours = BuildAdjacency(mesh, weld, triangles);
        int[] chartOfTriangle = BuildCharts(triangles, neighbours);
        int chartCount = chartOfTriangle.Length == 0 ? 0 : chartOfTriangle.Max() + 1;
        if (chartCount == 0)
        {
            return false;
        }

        List<Chart> charts = [];
        int cylindrical = 0;
        for (int component = 0; component < chartCount; component++)
        {
            List<int> members = [];
            for (int triangle = 0; triangle < triangles; triangle++)
            {
                if (chartOfTriangle[triangle] == component)
                {
                    members.Add(triangle);
                }
            }

            if (members.Count == 0)
            {
                continue;
            }

            List<Chart> flattened = TryFlattenAsRing(mesh, weld, members) is { } ring
                ? [ring]
                : FlattenByProjection(mesh, weld, members);

            foreach (Chart chart in flattened)
            {
                if (chart.Corners.Count == 0 || chart.Area3D <= 1e-9f)
                {
                    continue;
                }

                if (chart.Cylindrical)
                {
                    cylindrical++;
                }

                MeasureDistortion(chart);
                charts.Add(chart);
            }
        }

        if (charts.Count == 0)
        {
            return false;
        }

        // The atlas margin is the gutter in UV units, plus half a texel so a chart's edge lands inside a texel rather
        // than on the boundary between two.
        float margin = Math.Max(0f, padding + 0.5f) / Math.Max(1, resolution);
        if (!Pack(charts, margin))
        {
            return false;
        }

        coordinates = new Vector2[mesh.Indices.Length];
        float maxStretch = 1f;
        float maxCompression = 1f;
        foreach (Chart chart in charts)
        {
            foreach (ChartCorner corner in chart.Corners)
            {
                coordinates[corner.Index] = corner.Uv;
            }

            maxStretch = MathF.Max(maxStretch, chart.Stretch);
            maxCompression = MathF.Min(maxCompression, chart.Compression);
        }

        foreach (Vector2 uv in coordinates)
        {
            if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y) || uv.X < 0f || uv.X > 1f || uv.Y < 0f || uv.Y > 1f)
            {
                coordinates = [];
                return false;
            }
        }

        report = new LightmapUnwrapReport(charts.Count, cylindrical, maxStretch, maxCompression);
        return true;
    }

    // ---- chart segmentation -----------------------------------------------------------------------------------

    /// <summary>Maps every vertex to a position-welded id, so a duplicated seam vertex is one point for adjacency.</summary>
    private static int[] WeldVertices(Mesh mesh)
    {
        Dictionary<(long X, long Y, long Z), int> ids = [];
        int[] weld = new int[mesh.Vertices.Length];
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            Vector3 position = mesh.Vertices[i].Position;
            var key = (
                (long)MathF.Round(position.X / WeldEpsilon),
                (long)MathF.Round(position.Y / WeldEpsilon),
                (long)MathF.Round(position.Z / WeldEpsilon));
            if (!ids.TryGetValue(key, out int id))
            {
                id = ids.Count;
                ids[key] = id;
            }

            weld[i] = id;
        }

        return weld;
    }

    /// <summary>Every triangle sharing a smooth edge with each triangle.</summary>
    private static List<int>[] BuildAdjacency(Mesh mesh, int[] weld, int triangles)
    {
        Dictionary<(int Low, int High), List<int>> byEdge = [];
        for (int triangle = 0; triangle < triangles; triangle++)
        {
            int a = weld[(int)mesh.Indices[triangle * 3]];
            int b = weld[(int)mesh.Indices[triangle * 3 + 1]];
            int c = weld[(int)mesh.Indices[triangle * 3 + 2]];
            AddEdge(byEdge, a, b, triangle);
            AddEdge(byEdge, b, c, triangle);
            AddEdge(byEdge, c, a, triangle);
        }

        List<int>[] neighbours = new List<int>[triangles];
        for (int triangle = 0; triangle < triangles; triangle++)
        {
            neighbours[triangle] = [];
        }

        foreach (List<int> sharing in byEdge.Values)
        {
            for (int i = 0; i < sharing.Count; i++)
            {
                for (int j = i + 1; j < sharing.Count; j++)
                {
                    int first = sharing[i];
                    int second = sharing[j];
                    if (Vector3.Dot(FaceNormal(mesh, first), FaceNormal(mesh, second)) < HardAngleCos)
                    {
                        continue;
                    }

                    neighbours[first].Add(second);
                    neighbours[second].Add(first);
                }
            }
        }

        return neighbours;
    }

    private static void AddEdge(Dictionary<(int Low, int High), List<int>> byEdge, int first, int second, int triangle)
    {
        var key = first < second ? (first, second) : (second, first);
        if (!byEdge.TryGetValue(key, out List<int>? sharing))
        {
            sharing = [];
            byEdge[key] = sharing;
        }

        sharing.Add(triangle);
    }

    private static Vector3 FaceNormal(Mesh mesh, int triangle)
    {
        Vector3 a = PositionOf(mesh, triangle * 3);
        Vector3 b = PositionOf(mesh, triangle * 3 + 1);
        Vector3 c = PositionOf(mesh, triangle * 3 + 2);
        Vector3 normal = Vector3.Cross(b - a, c - a);
        return normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.Zero;
    }

    private static float FaceArea(Mesh mesh, int triangle)
    {
        Vector3 a = PositionOf(mesh, triangle * 3);
        Vector3 b = PositionOf(mesh, triangle * 3 + 1);
        Vector3 c = PositionOf(mesh, triangle * 3 + 2);
        return Vector3.Cross(b - a, c - a).Length() * 0.5f;
    }

    private static Vector3 PositionOf(Mesh mesh, int corner) => mesh.Vertices[(int)mesh.Indices[corner]].Position;

    /// <summary>Connected components of the smooth-adjacency graph: one id per triangle, densely numbered.</summary>
    private static int[] BuildCharts(int triangles, List<int>[] neighbours)
    {
        int[] chart = new int[triangles];
        Array.Fill(chart, -1);
        int next = 0;
        Stack<int> stack = new();
        for (int seed = 0; seed < triangles; seed++)
        {
            if (chart[seed] >= 0)
            {
                continue;
            }

            int id = next++;
            chart[seed] = id;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                int triangle = stack.Pop();
                foreach (int neighbour in neighbours[triangle])
                {
                    if (chart[neighbour] >= 0)
                    {
                        continue;
                    }

                    chart[neighbour] = id;
                    stack.Push(neighbour);
                }
            }
        }

        return chart;
    }

    // ---- flattening -------------------------------------------------------------------------------------------

    private readonly record struct ChartCorner(int Index, Vector2 Uv, Vector3 Position);

    private sealed class Chart
    {
        public List<ChartCorner> Corners { get; } = [];
        public bool Cylindrical { get; init; }
        public float Area3D { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public float Stretch { get; set; } = 1f;
        public float Compression { get; set; } = 1f;
    }

    /// <summary>
    /// The unroll, for a chart whose normals are perpendicular to one axis. Returns null when the chart is not a ring,
    /// so the caller projects it instead.
    /// </summary>
    private static Chart? TryFlattenAsRing(Mesh mesh, int[] weld, List<int> members)
    {
        Vector3 centroid = Vector3.Zero;
        float totalArea = 0f;
        foreach (int triangle in members)
        {
            float area = FaceArea(mesh, triangle);
            totalArea += area;
            centroid += (PositionOf(mesh, triangle * 3) + PositionOf(mesh, triangle * 3 + 1) + PositionOf(mesh, triangle * 3 + 2)) / 3f * area;
        }

        if (totalArea <= 1e-9f)
        {
            return null;
        }

        centroid /= totalArea;

        // The shape of the normal distribution decides the flattening. A flat patch has all its normals in one
        // direction (rank 1); a surface of revolution has them in a plane (rank 2) with the axis as that plane's
        // normal; anything else — a sphere, a rock — has no privileged axis and is projected instead.
        //   rank 1: projecting flat is exact. Rank 2: unrolling is exact. Rank 3: neither test applies.
        (double[] values, double[,] vectors) = FaceNormalCovariance(mesh, members);
        int largest = 0;
        for (int i = 1; i < 3; i++)
        {
            if (values[i] > values[largest])
            {
                largest = i;
            }
        }

        int smallest = -1;
        int middle = -1;
        for (int i = 0; i < 3; i++)
        {
            if (i == largest)
            {
                continue;
            }

            if (smallest < 0 || values[i] < values[smallest])
            {
                middle = smallest;
                smallest = i;
            }
            else
            {
                middle = i;
            }
        }

        double dominant = values[largest];
        if (dominant <= 1e-12 || values[middle] < dominant * 0.02 || values[smallest] > dominant * 0.02)
        {
            return null;
        }

        Vector3 axis = new((float)vectors[0, smallest], (float)vectors[1, smallest], (float)vectors[2, smallest]);
        if (axis.LengthSquared() < 1e-12f)
        {
            return null;
        }

        axis = Vector3.Normalize(axis);

        float worstAlignment = 0f;
        foreach (int triangle in members)
        {
            worstAlignment = MathF.Max(worstAlignment, MathF.Abs(Vector3.Dot(FaceNormal(mesh, triangle), axis)));
        }

        // Normals parallel to the axis mean a flat patch, and projecting flat is exact there; normals in a plane
        // perpendicular to it mean a ring.
        if (worstAlignment > CylinderNormalTolerance)
        {
            return null;
        }

        Vector3 tangent = MathF.Abs(axis.Y) < 0.9f
            ? Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitY))
            : Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitX));
        Vector3 bitangent = Vector3.Cross(axis, tangent);

        int weldedCount = weld.Length == 0 ? 0 : weld.Max() + 1;
        if (weldedCount == 0)
        {
            return null;
        }

        int[] representative = new int[weldedCount];
        Array.Fill(representative, -1);
        for (int i = 0; i < weld.Length; i++)
        {
            if (representative[weld[i]] < 0)
            {
                representative[weld[i]] = i;
            }
        }

        float meanRadius = 0f;
        float radiusWeight = 0f;
        foreach (int triangle in members)
        {
            float area = FaceArea(mesh, triangle);
            for (int i = 0; i < 3; i++)
            {
                Vector3 offset = PositionOf(mesh, triangle * 3 + i) - centroid;
                meanRadius += (offset - axis * Vector3.Dot(offset, axis)).Length() * area;
                radiusWeight += area;
            }
        }

        meanRadius /= MathF.Max(radiusWeight, 1e-9f);
        if (meanRadius <= 1e-6f)
        {
            return null;
        }

        // Integrate the angle along the chart's own edges. A per-vertex atan2 would jump by 2π at the branch cut and
        // fold the atlas over itself; an edge's angular step is small, so walking the chart stays continuous.
        float[] angle = new float[weldedCount];
        bool[] known = new bool[weldedCount];
        Queue<int> pending = new();
        int seed = weld[(int)mesh.Indices[members[0] * 3]];
        angle[seed] = AngleOf(PositionOf(mesh, members[0] * 3) - centroid, tangent, bitangent);
        known[seed] = true;
        pending.Enqueue(seed);

        Dictionary<int, List<int>> linked = [];
        foreach (int triangle in members)
        {
            int a = weld[(int)mesh.Indices[triangle * 3]];
            int b = weld[(int)mesh.Indices[triangle * 3 + 1]];
            int c = weld[(int)mesh.Indices[triangle * 3 + 2]];
            Link(linked, a, b);
            Link(linked, b, c);
            Link(linked, c, a);
        }

        while (pending.Count > 0)
        {
            int current = pending.Dequeue();
            if (!linked.TryGetValue(current, out List<int>? neighbours))
            {
                continue;
            }

            Vector3 from = mesh.Vertices[representative[current]].Position - centroid;
            Vector3 fromPlanar = from - axis * Vector3.Dot(from, axis);
            foreach (int next in neighbours)
            {
                if (known[next])
                {
                    continue;
                }

                Vector3 to = mesh.Vertices[representative[next]].Position - centroid;
                Vector3 toPlanar = to - axis * Vector3.Dot(to, axis);
                // The step is the *difference between the two vertices' azimuths*, not the azimuth of the chord: a
                // chord points half a segment ahead of the radius it starts on, and reading its direction instead
                // turns the one degree of freedom into a spiral — the first version of this tripled the angle.
                float delta = fromPlanar.LengthSquared() > 1e-8f && toPlanar.LengthSquared() > 1e-8f
                    ? SignedAngle(fromPlanar, toPlanar, tangent, bitangent)
                    : 0f;
                angle[next] = angle[current] + delta;
                known[next] = true;
                pending.Enqueue(next);
            }
        }

        Chart chart = new() { Cylindrical = true };
        foreach (int triangle in members)
        {
            int first = triangle * 3;
            int weldA = weld[(int)mesh.Indices[first]];
            int weldB = weld[(int)mesh.Indices[first + 1]];
            int weldC = weld[(int)mesh.Indices[first + 2]];
            if (!known[weldA] || !known[weldB] || !known[weldC])
            {
                continue;
            }

            float[] corners = [angle[weldA], angle[weldB], angle[weldC]];
            float low = MathF.Min(corners[0], MathF.Min(corners[1], corners[2]));
            float high = MathF.Max(corners[0], MathF.Max(corners[1], corners[2]));
            if (high - low > MathF.PI)
            {
                float midpoint = (high + low) * 0.5f;
                for (int i = 0; i < 3; i++)
                {
                    if (corners[i] < midpoint)
                    {
                        corners[i] += MathF.Tau;
                    }
                }
            }

            for (int i = 0; i < 3; i++)
            {
                Vector3 position = PositionOf(mesh, first + i);
                chart.Corners.Add(new ChartCorner(first + i,
                    new Vector2(corners[i] * meanRadius, Vector3.Dot(position - centroid, axis)), position));
            }

            chart.Area3D += FaceArea(mesh, triangle);
        }

        Normalize(chart);
        return chart;
    }

    /// <summary>
    /// Projection for everything that is not a ring: triangles are bucketed by dominant normal axis — which keeps each
    /// bucket's normals inside about 35 degrees, so the distortion is bounded — and each bucket is then grown into
    /// charts whose projections onto the bucket's plane provably do not overlap.
    /// </summary>
    /// <remarks>
    /// The growth is the point. Projecting a whole bucket onto one plane is what a naive box unwrap does, and it is
    /// silently wrong for any surface that doubles back on itself in that projection: a helical ramp two turns high
    /// puts turn one directly over turn two in the atlas, so two surfaces compete for the same texel and the bake is
    /// unreliable exactly where the ramp folds. Here a triangle joins a chart only if its projected triangle overlaps
    /// nothing already in that chart, and otherwise seeds a chart of its own — so overlap is impossible by construction
    /// rather than unlikely in practice.
    /// </remarks>
    private static List<Chart> FlattenByProjection(Mesh mesh, int[] weld, List<int> members)
    {
        List<int>[] groups = new List<int>[6];
        for (int i = 0; i < groups.Length; i++)
        {
            groups[i] = [];
        }

        foreach (int triangle in members)
        {
            Vector3 normal = FaceNormal(mesh, triangle);
            Vector3 absolute = Vector3.Abs(normal);
            int group = absolute.X >= absolute.Y && absolute.X >= absolute.Z ? (normal.X >= 0f ? 0 : 1)
                : absolute.Y >= absolute.Z ? (normal.Y >= 0f ? 2 : 3)
                : normal.Z >= 0f ? 4 : 5;
            groups[group].Add(triangle);
        }

        List<Chart> charts = [];
        foreach (List<int> group in groups)
        {
            if (group.Count == 0)
            {
                continue;
            }

            // The bucket's area-weighted mean normal is its plane. Weighted, because one large triangle is a better
            // statement about which way a surface faces than a dozen slivers.
            Vector3 normal = Vector3.Zero;
            foreach (int triangle in group)
            {
                normal += FaceNormal(mesh, triangle) * FaceArea(mesh, triangle);
            }

            normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
            Vector3 tangent = MathF.Abs(normal.Y) < 0.9f
                ? Vector3.Normalize(Vector3.Cross(normal, Vector3.UnitY))
                : Vector3.Normalize(Vector3.Cross(normal, Vector3.UnitX));
            Vector3 bitangent = Vector3.Cross(normal, tangent);

            charts.AddRange(GrowProjectedCharts(mesh, weld, group, tangent, bitangent));
        }

        return charts;
    }

    /// <summary>
    /// Splits one normal bucket into overlapping-free charts, breadth first from each triangle not yet in one: a
    /// triangle joins only when its projection is clear of everything the chart already holds.
    /// </summary>
    private static List<Chart> GrowProjectedCharts(Mesh mesh, int[] weld, List<int> bucket, Vector3 tangent,
        Vector3 bitangent)
    {
        Dictionary<(int Low, int High), List<int>> byEdge = [];
        foreach (int triangle in bucket)
        {
            for (int i = 0; i < 3; i++)
            {
                var key = WeldEdge(weld, mesh, triangle, i);
                if (!byEdge.TryGetValue(key, out List<int>? sharing))
                {
                    sharing = [];
                    byEdge[key] = sharing;
                }

                sharing.Add(triangle);
            }
        }

        // The cell size is the bucket's mean edge doubled: a triangle then touches one to four cells, which is what
        // makes the hash worth its bookkeeping.
        float cell = MathF.Max(MeanEdge(mesh, bucket) * 2f, 1e-4f);

        List<Chart> charts = [];
        HashSet<int> accepted = [];
        Queue<int> pending = new();

        foreach (int seed in bucket)
        {
            if (accepted.Contains(seed))
            {
                continue;
            }

            Chart chart = new();
            Dictionary<(int U, int V), List<int>> placed = [];
            List<Vector2[]> placedCorners = [];
            HashSet<int> queued = [seed];
            pending.Clear();
            pending.Enqueue(seed);

            while (pending.Count > 0)
            {
                int triangle = pending.Dequeue();
                Vector2[] corners = Projected(mesh, triangle, tangent, bitangent);
                // A triangle with no projected area is left out rather than charted: it cannot be baked, and it would
                // otherwise be the one thing that could "overlap" a neighbour along a line.
                if (MathF.Abs(SignedArea(corners)) <= 1e-12f)
                {
                    continue;
                }

                if (Overlaps(placedCorners, placed, corners, cell))
                {
                    // Refused, and so not accepted: the outer loop will start a chart from it.
                    continue;
                }

                accepted.Add(triangle);
                placedCorners.Add(corners);
                Insert(placed, corners, placedCorners.Count - 1, cell);
                AddTriangle(chart, mesh, triangle, corners);

                foreach (int neighbour in EdgeNeighbours(weld, mesh, triangle, byEdge))
                {
                    if (accepted.Contains(neighbour) || !queued.Add(neighbour))
                    {
                        continue;
                    }

                    pending.Enqueue(neighbour);
                }
            }

            if (chart.Corners.Count == 0)
            {
                continue;
            }

            chart.Area3D = AreaOf(chart);
            Normalize(chart);
            charts.Add(chart);
        }

        return charts;
    }

    private static Vector2[] Projected(Mesh mesh, int triangle, Vector3 tangent, Vector3 bitangent)
    {
        Vector2[] corners = new Vector2[3];
        for (int i = 0; i < 3; i++)
        {
            Vector3 position = PositionOf(mesh, triangle * 3 + i);
            corners[i] = new Vector2(Vector3.Dot(position, tangent), Vector3.Dot(position, bitangent));
        }

        return corners;
    }

    private static void AddTriangle(Chart chart, Mesh mesh, int triangle, Vector2[] corners)
    {
        for (int i = 0; i < 3; i++)
        {
            chart.Corners.Add(new ChartCorner(triangle * 3 + i, corners[i], PositionOf(mesh, triangle * 3 + i)));
        }
    }

    /// <summary>The chart's area in the plane, which is what the packer scales by.</summary>
    private static float AreaOf(Chart chart)
    {
        float area = 0f;
        for (int i = 0; i + 2 < chart.Corners.Count; i += 3)
        {
            area += MathF.Abs((chart.Corners[i + 1].Uv.X - chart.Corners[i].Uv.X) *
                (chart.Corners[i + 2].Uv.Y - chart.Corners[i].Uv.Y) -
                (chart.Corners[i + 1].Uv.Y - chart.Corners[i].Uv.Y) *
                (chart.Corners[i + 2].Uv.X - chart.Corners[i].Uv.X)) * 0.5f;
        }

        return MathF.Max(area, 1e-9f);
    }

    /// <summary>The mean edge length of a bucket, which sets the spatial hash's cell size.</summary>
    private static float MeanEdge(Mesh mesh, List<int> triangles)
    {
        float total = 0f;
        int count = 0;
        foreach (int triangle in triangles)
        {
            for (int i = 0; i < 3; i++)
            {
                total += Vector3.Distance(PositionOf(mesh, triangle * 3 + i),
                    PositionOf(mesh, triangle * 3 + (i + 1) % 3));
                count++;
            }
        }

        return count == 0 ? 1f : total / count;
    }

    private static (int Low, int High) WeldEdge(int[] weld, Mesh mesh, int triangle, int corner)
    {
        int first = weld[(int)mesh.Indices[triangle * 3 + corner]];
        int second = weld[(int)mesh.Indices[triangle * 3 + (corner + 1) % 3]];
        return first < second ? (first, second) : (second, first);
    }

    private static List<int> EdgeNeighbours(int[] weld, Mesh mesh, int triangle,
        Dictionary<(int Low, int High), List<int>> byEdge)
    {
        List<int> neighbours = [];
        for (int i = 0; i < 3; i++)
        {
            if (!byEdge.TryGetValue(WeldEdge(weld, mesh, triangle, i), out List<int>? sharing))
            {
                continue;
            }

            foreach (int candidate in sharing)
            {
                if (candidate != triangle && !neighbours.Contains(candidate))
                {
                    neighbours.Add(candidate);
                }
            }
        }

        return neighbours;
    }

    /// <summary>Whether a projected triangle overlaps any already in the chart — strictly, so a shared edge is not one.</summary>
    private static bool Overlaps(List<Vector2[]> placed, Dictionary<(int U, int V), List<int>> buckets,
        Vector2[] corners, float cell)
    {
        (int minU, int minV, int maxU, int maxV) = CellRange(corners, cell);
        for (int u = minU; u <= maxU; u++)
        {
            for (int v = minV; v <= maxV; v++)
            {
                if (!buckets.TryGetValue((u, v), out List<int>? sharing))
                {
                    continue;
                }

                foreach (int index in sharing)
                {
                    if (TrianglesOverlap(placed[index], corners))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void Insert(Dictionary<(int U, int V), List<int>> buckets, Vector2[] corners, int index,
        float cell)
    {
        (int minU, int minV, int maxU, int maxV) = CellRange(corners, cell);
        for (int u = minU; u <= maxU; u++)
        {
            for (int v = minV; v <= maxV; v++)
            {
                var key = (u, v);
                if (!buckets.TryGetValue(key, out List<int>? list))
                {
                    list = [];
                    buckets[key] = list;
                }

                list.Add(index);
            }
        }
    }

    private static (int MinU, int MinV, int MaxU, int MaxV) CellRange(Vector2[] corners, float cell)
    {
        float minU = MathF.Min(corners[0].X, MathF.Min(corners[1].X, corners[2].X));
        float minV = MathF.Min(corners[0].Y, MathF.Min(corners[1].Y, corners[2].Y));
        float maxU = MathF.Max(corners[0].X, MathF.Max(corners[1].X, corners[2].X));
        float maxV = MathF.Max(corners[0].Y, MathF.Max(corners[1].Y, corners[2].Y));
        return ((int)MathF.Floor(minU / cell), (int)MathF.Floor(minV / cell),
            (int)MathF.Floor(maxU / cell), (int)MathF.Floor(maxV / cell));
    }

    private static float SignedArea(Vector2[] corners) =>
        ((corners[1].X - corners[0].X) * (corners[2].Y - corners[0].Y) -
         (corners[1].Y - corners[0].Y) * (corners[2].X - corners[0].X)) * 0.5f;

    /// <summary>
    /// Separating-axis test for two triangles: convex polygons are disjoint exactly when some edge normal separates
    /// them. Touching along an edge or at a vertex is not overlap — two triangles of one surface share edges by
    /// construction, and a map that treated that as a collision would give every triangle its own chart.
    /// </summary>
    private static bool TrianglesOverlap(Vector2[] first, Vector2[] second)
    {
        for (int shape = 0; shape < 2; shape++)
        {
            Vector2[] polygon = shape == 0 ? first : second;
            for (int i = 0; i < 3; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % 3];
                Vector2 axis = new(b.Y - a.Y, a.X - b.X);
                if (axis.LengthSquared() <= 1e-20f)
                {
                    continue;
                }

                (float minA, float maxA) = Project(first, axis);
                (float minB, float maxB) = Project(second, axis);
                if (minA >= maxB - 1e-9f || minB >= maxA - 1e-9f)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static (float Min, float Max) Project(Vector2[] corners, Vector2 axis)
    {
        float first = Vector2.Dot(corners[0], axis);
        float second = Vector2.Dot(corners[1], axis);
        float third = Vector2.Dot(corners[2], axis);
        return (MathF.Min(first, MathF.Min(second, third)), MathF.Max(first, MathF.Max(second, third)));
    }

    private static void Link(Dictionary<int, List<int>> map, int first, int second)
    {
        if (!map.TryGetValue(first, out List<int>? list))
        {
            list = [];
            map[first] = list;
        }

        list.Add(second);
    }

    private static float AngleOf(Vector3 direction, Vector3 tangent, Vector3 bitangent) =>
        MathF.Atan2(Vector3.Dot(direction, bitangent), Vector3.Dot(direction, tangent));

    /// <summary>The signed turn from one planar direction to another, in the plane's own frame.</summary>
    private static float SignedAngle(Vector3 from, Vector3 to, Vector3 tangent, Vector3 bitangent)
    {
        float fromU = Vector3.Dot(from, tangent);
        float fromV = Vector3.Dot(from, bitangent);
        float toU = Vector3.Dot(to, tangent);
        float toV = Vector3.Dot(to, bitangent);
        return MathF.Atan2(fromU * toV - fromV * toU, fromU * toU + fromV * toV);
    }

    /// <summary>The face normals' area-weighted covariance, as eigenvalues and eigenvectors — the chart's shape.</summary>
    private static (double[] Values, double[,] Vectors) FaceNormalCovariance(Mesh mesh, List<int> members)
    {
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (int triangle in members)
        {
            Vector3 normal = FaceNormal(mesh, triangle);
            double area = FaceArea(mesh, triangle);
            xx += normal.X * normal.X * area;
            xy += normal.X * normal.Y * area;
            xz += normal.X * normal.Z * area;
            yy += normal.Y * normal.Y * area;
            yz += normal.Y * normal.Z * area;
            zz += normal.Z * normal.Z * area;
        }

        double[,] matrix =
        {
            { xx, xy, xz },
            { xy, yy, yz },
            { xz, yz, zz },
        };

        return JacobiEigen(matrix);
    }

    /// <summary>Jacobi rotations on a symmetric 3×3: eigenvalues on the diagonal, eigenvectors as columns.</summary>
    private static (double[] Values, double[,] Vectors) JacobiEigen(double[,] input)
    {
        double[,] matrix = (double[,])input.Clone();
        double[,] vectors = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 24; sweep++)
        {
            int p = 0;
            int q = 1;
            double largest = Math.Abs(matrix[0, 1]);
            if (Math.Abs(matrix[0, 2]) > largest)
            {
                largest = Math.Abs(matrix[0, 2]);
                p = 0;
                q = 2;
            }

            if (Math.Abs(matrix[1, 2]) > largest)
            {
                largest = Math.Abs(matrix[1, 2]);
                p = 1;
                q = 2;
            }

            if (largest < 1e-12)
            {
                break;
            }

            double theta = (matrix[q, q] - matrix[p, p]) / (2.0 * matrix[p, q]);
            double sign = theta >= 0 ? 1.0 : -1.0;
            double t = sign / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
            double cosine = 1.0 / Math.Sqrt(t * t + 1.0);
            double sine = t * cosine;
            Rotate(matrix, vectors, p, q, cosine, sine);
        }

        return ([matrix[0, 0], matrix[1, 1], matrix[2, 2]], vectors);
    }

    private static void Rotate(double[,] matrix, double[,] vectors, int p, int q, double cosine, double sine)
    {
        for (int row = 0; row < 3; row++)
        {
            double first = matrix[row, p];
            double second = matrix[row, q];
            matrix[row, p] = cosine * first - sine * second;
            matrix[row, q] = sine * first + cosine * second;
        }

        for (int column = 0; column < 3; column++)
        {
            double first = matrix[p, column];
            double second = matrix[q, column];
            matrix[p, column] = cosine * first - sine * second;
            matrix[q, column] = sine * first + cosine * second;
        }

        for (int row = 0; row < 3; row++)
        {
            double first = vectors[row, p];
            double second = vectors[row, q];
            vectors[row, p] = cosine * first - sine * second;
            vectors[row, q] = sine * first + cosine * second;
        }
    }

    /// <summary>Moves a chart's corners to its own origin and records its bounds.</summary>
    private static void Normalize(Chart chart)
    {
        if (chart.Corners.Count == 0)
        {
            return;
        }

        float minU = float.MaxValue;
        float minV = float.MaxValue;
        float maxU = float.MinValue;
        float maxV = float.MinValue;
        foreach (ChartCorner corner in chart.Corners)
        {
            minU = MathF.Min(minU, corner.Uv.X);
            minV = MathF.Min(minV, corner.Uv.Y);
            maxU = MathF.Max(maxU, corner.Uv.X);
            maxV = MathF.Max(maxV, corner.Uv.Y);
        }

        for (int i = 0; i < chart.Corners.Count; i++)
        {
            ChartCorner corner = chart.Corners[i];
            chart.Corners[i] = corner with { Uv = corner.Uv - new Vector2(minU, minV) };
        }

        chart.Width = MathF.Max(maxU - minU, 1e-3f);
        chart.Height = MathF.Max(maxV - minV, 1e-3f);
    }

    /// <summary>
    /// How far the flattening bent the chart: every edge's UV length against its 3D length, normalised by the chart's
    /// mean. An exact flattening reads 1 on both; a bent one reads a spread the caller can log instead of guess.
    /// </summary>
    private static void MeasureDistortion(Chart chart)
    {
        List<float> ratios = [];
        for (int i = 0; i + 2 < chart.Corners.Count; i += 3)
        {
            for (int edge = 0; edge < 3; edge++)
            {
                ChartCorner first = chart.Corners[i + edge];
                ChartCorner second = chart.Corners[i + (edge + 1) % 3];
                float length3D = Vector3.Distance(first.Position, second.Position);
                float lengthUv = Vector2.Distance(first.Uv, second.Uv);
                if (length3D <= 1e-6f)
                {
                    continue;
                }

                ratios.Add(lengthUv / length3D);
            }
        }

        if (ratios.Count == 0)
        {
            return;
        }

        float mean = 0f;
        foreach (float ratio in ratios)
        {
            mean += ratio;
        }

        mean /= ratios.Count;
        if (mean <= 1e-9f)
        {
            return;
        }

        float stretch = 1f;
        float compression = 1f;
        foreach (float ratio in ratios)
        {
            stretch = MathF.Max(stretch, ratio / mean);
            compression = MathF.Min(compression, ratio / mean);
        }

        chart.Stretch = stretch;
        chart.Compression = compression;
    }

    // ---- packing ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Shelf-packs the charts into the atlas, shrinking the uniform scale until they fit — uniform because two charts
    /// at different scales would bake two texel densities and the seam between them would show. Applies the placement
    /// and the scale to the corners on success, so a failed attempt changes nothing.
    /// </summary>
    private static bool Pack(List<Chart> charts, float margin)
    {
        float usable = 1f - margin * 2f;
        if (usable <= 1e-4f)
        {
            return false;
        }

        float totalArea = 0f;
        foreach (Chart chart in charts)
        {
            totalArea += MathF.Max(chart.Area3D, 1e-6f);
        }

        float scale = MathF.Sqrt(usable * usable / totalArea);
        for (int attempt = 0; attempt < 24; attempt++)
        {
            if (TryShelf(charts, scale, margin, usable, out Vector2[] offsets))
            {
                for (int i = 0; i < charts.Count; i++)
                {
                    Chart chart = charts[i];
                    for (int corner = 0; corner < chart.Corners.Count; corner++)
                    {
                        ChartCorner current = chart.Corners[corner];
                        chart.Corners[corner] = current with { Uv = offsets[i] + current.Uv * scale };
                    }
                }

                return true;
            }

            scale *= 0.85f;
        }

        return false;
    }

    /// <summary>Plans a shelf layout at <paramref name="scale"/>; true with one offset per chart when everything fits.</summary>
    private static bool TryShelf(List<Chart> charts, float scale, float margin, float usable, out Vector2[] offsets)
    {
        offsets = new Vector2[charts.Count];
        int[] order = [.. Enumerable.Range(0, charts.Count).OrderByDescending(i => charts[i].Height * scale).ThenBy(i => i)];
        float x = 0f;
        float y = 0f;
        float rowHeight = 0f;
        foreach (int index in order)
        {
            float width = charts[index].Width * scale;
            float height = charts[index].Height * scale;
            if (width > usable || height > usable)
            {
                return false;
            }

            if (x > 0f && x + width > usable)
            {
                y += rowHeight;
                rowHeight = 0f;
                x = 0f;
            }

            if (y + height > usable)
            {
                return false;
            }

            offsets[index] = new Vector2(margin + x, margin + y);
            x += width;
            rowHeight = MathF.Max(rowHeight, height);
        }

        return true;
    }
}
