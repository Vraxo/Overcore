using System.Numerics;

namespace Overcore.Rendering.Lighting;

/// <summary>
/// Tetrahedralises a probe cloud so a point inside it is reconstructed from the four probes around it rather
/// than from the nearest one — Unity's Delaunay step, rebuilt.
/// </summary>
/// <remarks>
/// <para>
/// The algorithm is Bowyer–Watson with a super-tetrahedron: start with one enormous tetrahedron that contains
/// every probe, insert probes one at a time, and for each one delete every tetrahedron whose circumsphere
/// contains it and re-fill the resulting cavity from the point and the cavity's boundary faces. What remains
/// when the super-tetrahedron's four corners are removed is the Delaunay tetrahedralisation of the probes.
/// The insertion order is the caller's probe order, so the result is deterministic for the same input, and
/// probes are used by index — the same index <see cref="LightProbeVolume.Coefficients"/> answers with.
/// </para>
/// <para>
/// Delaunay is the right choice for the same reason it is Unity's: linear interpolation across a tetrahedron
/// is exact for any field that varies linearly in space, and Delaunay's empty-circumsphere property keeps the
/// tetrahedra as well-shaped as the points allow, so the interpolation has no long thin cells to slide across.
/// Where Unity stops — points outside the hull, which it resolves by extrapolating from a boundary cell — this
/// implementation clamps the boundary cell's barycentrics instead, which is what
/// <see cref="LightProbeVolume.Sample"/> documents.
/// </para>
/// <para>
/// Cost is O(n²) tetrahedra-tested and O(n) rejected per insertion, which is right for the tens to low
/// thousands of probes a scene places by hand or on a grid. A 100 000-probe bake would want a spatial index
/// over the tetrahedra before this is the bottleneck; nothing in this engine places that many yet.
/// </para>
/// </remarks>
public static class ProbeTetrahedralizer
{
    /// <summary>
    /// The Delaunay tetrahedralisation of <paramref name="points"/>, as index quads into that list. Fewer than
    /// four points, or a set with no volume (all coplanar), yields an empty set: there is no cell to
    /// interpolate in, and <see cref="LightProbeVolume"/> then falls back to the nearest probe.
    /// </summary>
    public static ProbeTetrahedron[] Tetrahedralize(IReadOnlyList<Vector3> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        int count = points.Count;
        if (count < 4)
        {
            return [];
        }

        // The super-tetrahedron: a regular tetrahedron whose corners sit on the four body diagonals. Its
        // insphere reaches m/√3 from the centre, and m is twenty times the cloud's half-extent, so every probe
        // is inside it by a wide margin. The margin is what keeps the circumspheres of the first cells sane —
        // a tight super-tetrahedron makes the first insertions' tests nearly degenerate.
        Vector3 min = points[0], max = points[0];
        for (int i = 1; i < count; i++)
        {
            min = Vector3.Min(min, points[i]);
            max = Vector3.Max(max, points[i]);
        }

        Vector3 center = (min + max) * 0.5f;
        Vector3 extent = max - min;
        float radius = MathF.Max(MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) * 0.5f, 1e-3f);
        float m = 20f * radius;

        Vector3[] vertices = new Vector3[count + 4];
        for (int i = 0; i < count; i++)
        {
            vertices[i] = points[i];
        }

        int s0 = count, s1 = count + 1, s2 = count + 2, s3 = count + 3;
        vertices[s0] = center + new Vector3(m, m, m);
        vertices[s1] = center + new Vector3(m, -m, -m);
        vertices[s2] = center + new Vector3(-m, m, -m);
        vertices[s3] = center + new Vector3(-m, -m, m);

        var tetrahedra = new List<ProbeTetrahedron>(count * 6);
        if (Orient(vertices, s0, s1, s2, s3) is { } initial)
        {
            tetrahedra.Add(initial);
        }

        var faces = new Dictionary<(int, int, int), (int A, int B, int C, int Count)>();
        var cavity = new List<int>();
        for (int pointIndex = 0; pointIndex < count; pointIndex++)
        {
            Vector3 point = points[pointIndex];
            cavity.Clear();
            for (int i = 0; i < tetrahedra.Count; i++)
            {
                ProbeTetrahedron tetrahedron = tetrahedra[i];
                if (ProbeGeometry.InCircumsphere(vertices, tetrahedron, point))
                {
                    cavity.Add(i);
                }
            }

            if (cavity.Count == 0)
            {
                // The super-tetrahedron is built to contain everything, so this only happens on non-finite
                // input; skipping the point leaves the previous triangulation valid rather than corrupt.
                continue;
            }

            faces.Clear();
            foreach (int index in cavity)
            {
                AddFace(faces, tetrahedra[index].A, tetrahedra[index].B, tetrahedra[index].C);
                AddFace(faces, tetrahedra[index].A, tetrahedra[index].B, tetrahedra[index].D);
                AddFace(faces, tetrahedra[index].A, tetrahedra[index].C, tetrahedra[index].D);
                AddFace(faces, tetrahedra[index].B, tetrahedra[index].C, tetrahedra[index].D);
            }

            // Remove from the back so the surviving indices stay valid.
            for (int i = cavity.Count - 1; i >= 0; i--)
            {
                tetrahedra.RemoveAt(cavity[i]);
            }

            foreach (KeyValuePair<(int, int, int), (int A, int B, int C, int Count)> face in faces)
            {
                if (face.Value.Count != 1)
                {
                    continue;
                }

                // A boundary face plus the new point is a cavity cell, oriented positive before it is stored.
                ProbeTetrahedron? created = Orient(vertices, face.Value.A, face.Value.B, face.Value.C, pointIndex);
                if (created is not null)
                {
                    tetrahedra.Add(created.Value);
                }
            }
        }

        // Drop the cells that still touch a super-tetrahedron corner: those are outside the cloud's hull.
        var result = new List<ProbeTetrahedron>(tetrahedra.Count);
        foreach (ProbeTetrahedron tetrahedron in tetrahedra)
        {
            if (tetrahedron.A < count && tetrahedron.B < count && tetrahedron.C < count && tetrahedron.D < count)
            {
                result.Add(tetrahedron);
            }
        }

        return [.. result];
    }

    /// <summary>
    /// A positively-oriented tetrahedron for the four indices, or null when they are degenerate. Positive
    /// orientation is the precondition of <see cref="ProbeGeometry.InCircumsphere"/>'s sign test, so it is
    /// enforced here once instead of remembered at every use.
    /// </summary>
    private static ProbeTetrahedron? Orient(Vector3[] vertices, int a, int b, int c, int d)
    {
        double volume = ProbeGeometry.Volume(vertices[a], vertices[b], vertices[c], vertices[d]);
        if (Math.Abs(volume) < 1e-18)
        {
            return null;
        }

        return volume > 0 ? new ProbeTetrahedron(a, b, c, d) : new ProbeTetrahedron(a, c, b, d);
    }

    /// <summary>
    /// Records one face as its point index plus one to the count of the sorted index triple, so a face shared
    /// by two cavity tetrahedra is counted twice and only the cavity's boundary is kept.
    /// </summary>
    private static void AddFace(Dictionary<(int, int, int), (int A, int B, int C, int Count)> faces,
        int a, int b, int c)
    {
        (int, int, int) key = Sorted(a, b, c);
        if (faces.TryGetValue(key, out (int A, int B, int C, int Count) existing))
        {
            faces[key] = (existing.A, existing.B, existing.C, existing.Count + 1);
        }
        else
        {
            faces[key] = (a, b, c, 1);
        }
    }

    private static (int, int, int) Sorted(int a, int b, int c)
    {
        if (a > b)
        {
            (a, b) = (b, a);
        }

        if (b > c)
        {
            (b, c) = (c, b);
        }

        if (a > b)
        {
            (a, b) = (b, a);
        }

        return (a, b, c);
    }
}

/// <summary>One Delaunay cell of a probe volume: four indices into <see cref="LightProbeVolume.Positions"/>.</summary>
public readonly record struct ProbeTetrahedron(int A, int B, int C, int D)
{
    /// <summary>Whether <paramref name="index"/> is one of the four corners.</summary>
    public bool ContainsIndex(int index) => index == A || index == B || index == C || index == D;
}

/// <summary>The handful of predicates a tetrahedralisation needs, in double precision.</summary>
internal static class ProbeGeometry
{
    /// <summary>
    /// Six times the signed volume of the tetrahedron, positive for the orientation
    /// <c>dot(b−a, cross(c−a, d−a))</c>. Only the sign and the ratios of this quantity matter anywhere below,
    /// so the factor of six is left in.
    /// </summary>
    public static double Volume(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        double bx = b.X - a.X, by = b.Y - a.Y, bz = b.Z - a.Z;
        double cx = c.X - a.X, cy = c.Y - a.Y, cz = c.Z - a.Z;
        double dx = d.X - a.X, dy = d.Y - a.Y, dz = d.Z - a.Z;

        // d · (b × c) in full, which is det[(b−a), (c−a), (d−a)] by a cyclic permutation of the triple product.
        double bycz = by * cz, bzcy = bz * cy;
        double bzcx = bz * cx, bxcz = bx * cz;
        double bxcy = bx * cy, bycx = by * cx;
        return dx * (bycz - bzcy) + dy * (bzcx - bxcz) + dz * (bxcy - bycx);
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies inside the circumsphere of a positively-oriented tetrahedron. The
    /// test is the standard 4×4 determinant of the lifted points; points exactly on the sphere count as inside,
    /// which keeps the cavity closed when a probe lands on a neighbour's sphere — the degeneracy that otherwise
    /// tears a hole in the mesh at a regular grid, the commonest probe layout there is.
    /// </summary>
    public static bool InCircumsphere(Vector3[] vertices, ProbeTetrahedron tetrahedron, Vector3 point)
    {
        Vector3 a = vertices[tetrahedron.A];
        double bx = vertices[tetrahedron.B].X - a.X, by = vertices[tetrahedron.B].Y - a.Y, bz = vertices[tetrahedron.B].Z - a.Z;
        double cx = vertices[tetrahedron.C].X - a.X, cy = vertices[tetrahedron.C].Y - a.Y, cz = vertices[tetrahedron.C].Z - a.Z;
        double dx = vertices[tetrahedron.D].X - a.X, dy = vertices[tetrahedron.D].Y - a.Y, dz = vertices[tetrahedron.D].Z - a.Z;
        double px = point.X - a.X, py = point.Y - a.Y, pz = point.Z - a.Z;

        double b2 = bx * bx + by * by + bz * bz;
        double c2 = cx * cx + cy * cy + cz * cz;
        double d2 = dx * dx + dy * dy + dz * dz;
        double p2 = px * px + py * py + pz * pz;

        double determinant =
            bx * (cy * (dz * p2 - pz * d2) - cz * (dy * p2 - py * d2) + c2 * (dy * pz - py * dz))
          - by * (cx * (dz * p2 - pz * d2) - cz * (dx * p2 - px * d2) + c2 * (dx * pz - px * dz))
          + bz * (cx * (dy * p2 - py * d2) - cy * (dx * p2 - px * d2) + c2 * (dx * py - px * dy))
          - b2 * (cx * (dy * pz - py * dz) - cy * (dx * pz - px * dz) + cz * (dx * py - px * dy));

        // The sign convention is worth stating, because the lifted determinant disagrees with the volume sign
        // this file orients cells by: with det[b−a, c−a, d−a] > 0, a point inside the circumsphere makes this
        // determinant negative. (Translated to the origin and expanded along the ones column it loses the sign
        // flip the 2D incircle test keeps.) Checked against a hand-computed axis-aligned cell: the origin of
        // the (2,0,0), (0,3,0), (0,0,1) tetrahedron evaluates to −6.48 inside and positive well outside.
        // Scale-relative slack: the determinant grows with the sixth power of the cell's size, so an absolute
        // epsilon would be wrong by orders of magnitude between a 1 m and a 1 km probe grid.
        double scale = Math.Max(1.0, Math.Abs(b2) + Math.Abs(c2) + Math.Abs(d2) + Math.Abs(p2));
        double tolerance = 1e-12 * scale * scale * scale;
        return determinant < tolerance;
    }

    /// <summary>
    /// The four barycentric coordinates of <paramref name="point"/> with respect to a positively-oriented
    /// tetrahedron, written into <paramref name="weights"/> in A, B, C, D order. They sum to one; any negative
    /// value means the point is outside that face's plane.
    /// </summary>
    public static void Barycentric(Vector3[] vertices, ProbeTetrahedron tetrahedron, Vector3 point, Span<float> weights)
    {
        if (weights.Length < 4)
        {
            throw new ArgumentException("A tetrahedron needs four barycentric weights.", nameof(weights));
        }

        Vector3 a = vertices[tetrahedron.A];
        Vector3 b = vertices[tetrahedron.B];
        Vector3 c = vertices[tetrahedron.C];
        Vector3 d = vertices[tetrahedron.D];

        double total = Volume(a, b, c, d);
        if (Math.Abs(total) < 1e-18)
        {
            weights[0] = 1f;
            weights[1] = 0f;
            weights[2] = 0f;
            weights[3] = 0f;
            return;
        }

        weights[0] = (float)(Volume(point, b, c, d) / total);
        weights[1] = (float)(Volume(a, point, c, d) / total);
        weights[2] = (float)(Volume(a, b, point, d) / total);
        weights[3] = (float)(Volume(a, b, c, point) / total);
    }
}
