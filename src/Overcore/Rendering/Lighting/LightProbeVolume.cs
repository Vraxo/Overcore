using System.Numerics;

namespace Overcore.Rendering.Lighting;

/// <summary>
/// A baked probe cloud: positions, the radiance field each one holds, and the Delaunay cells that say which
/// four probes a point between them is reconstructed from. Unity's <c>LightProbeGroup</c> data, without the
/// scene attachment.
/// </summary>
/// <remarks>
/// <para>
/// Sampling is tetrahedral interpolation — the barycentric blend of the four probes of the cell containing the
/// point — which is what makes a character walking between probes pick up light that changes continuously
/// rather than in steps. Outside the cloud's hull there is no cell to blend in, and this volume answers with
/// the nearest boundary cell's weights clamped to zero and renormalised, so light fades to the closest edge
/// rather than snapping to the nearest probe or going black. With no cells at all (fewer than four probes) it
/// falls back to the nearest probe, which is the honest answer for a two-probe setup: a line of probes does
/// not span a volume.
/// </para>
/// <para>
/// The class is immutable once built, holds no GPU state and touches no scene, so it is the piece a bake
/// produces, an asset stores, and both the runtime and the tests read.
/// </para>
/// </remarks>
public sealed class LightProbeVolume
{
    private readonly Vector3[] _positions;
    private readonly SphericalHarmonicsL2[] _coefficients;
    private readonly ProbeTetrahedron[] _tetrahedra;

    private LightProbeVolume(Vector3[] positions, SphericalHarmonicsL2[] coefficients, ProbeTetrahedron[] tetrahedra)
    {
        _positions = positions;
        _coefficients = coefficients;
        _tetrahedra = tetrahedra;

        // The empty volume is built through this constructor too, so the bounds start at the origin and only
        // widen when there is a probe to widen them.
        Vector3 min = Vector3.Zero, max = Vector3.Zero;
        for (int i = 0; i < positions.Length; i++)
        {
            min = i == 0 ? positions[0] : Vector3.Min(min, positions[i]);
            max = i == 0 ? positions[0] : Vector3.Max(max, positions[i]);
        }

        Min = min;
        Max = max;
    }

    /// <summary>A volume with no probes. Sampling it yields <see cref="SphericalHarmonicsL2.Zero"/>.</summary>
    public static LightProbeVolume Empty { get; } = new([], [], []);

    /// <summary>The probe positions, in world space by the time a scene samples them.</summary>
    public IReadOnlyList<Vector3> Positions => _positions;

    /// <summary>Each probe's radiance field, parallel to <see cref="Positions"/>.</summary>
    public IReadOnlyList<SphericalHarmonicsL2> Coefficients => _coefficients;

    /// <summary>The Delaunay cells, as index quads into <see cref="Positions"/>.</summary>
    public IReadOnlyList<ProbeTetrahedron> Tetrahedra => _tetrahedra;

    /// <summary>How many probes the volume holds.</summary>
    public int ProbeCount => _positions.Length;

    /// <summary>The cloud's axis-aligned bounds. Both are the origin when there are no probes.</summary>
    public Vector3 Min { get; }

    /// <inheritdoc cref="Min"/>
    public Vector3 Max { get; }

    /// <summary>Whether <paramref name="point"/> lies inside the cloud's bounds — a cheap reject, not a hull test.</summary>
    public bool BoundsContain(Vector3 point) =>
        ProbeCount > 0 && point.X >= Min.X && point.X <= Max.X && point.Y >= Min.Y && point.Y <= Max.Y && point.Z >= Min.Z && point.Z <= Max.Z;

    /// <summary>
    /// Builds a volume from probe positions and their fields, tetrahedralising them. The two lists are copied,
    /// and must be the same length.
    /// </summary>
    /// <exception cref="ArgumentException">The lists differ in length.</exception>
    public static LightProbeVolume Build(
        IReadOnlyList<Vector3> positions, IReadOnlyList<SphericalHarmonicsL2> coefficients)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(coefficients);

        if (positions.Count != coefficients.Count)
        {
            throw new ArgumentException($"A volume needs one field per probe: {positions.Count} positions against {coefficients.Count} fields.", nameof(coefficients));
        }

        return BuildCore([.. positions], [.. coefficients]);
    }

    /// <summary>
    /// Builds a volume whose probes are written in one object's local space by transforming every position
    /// through <paramref name="transform"/> — how a probe group on a rotated, moved object becomes world probes
    /// without rebaking. The fields are directions on the sphere and are already in world space, so they are
    /// not transformed.
    /// </summary>
    public static LightProbeVolume Build(IReadOnlyList<Vector3> localPositions,
        IReadOnlyList<SphericalHarmonicsL2> coefficients, Matrix4x4 transform)
    {
        ArgumentNullException.ThrowIfNull(localPositions);

        Vector3[] world = new Vector3[localPositions.Count];
        for (int i = 0; i < localPositions.Count; i++)
        {
            world[i] = Vector3.Transform(localPositions[i], transform);
        }

        return Build(world, coefficients);
    }

    private static LightProbeVolume BuildCore(Vector3[] positions, SphericalHarmonicsL2[] coefficients)
    {
        if (positions.Length == 0)
        {
            return Empty;
        }

        return new LightProbeVolume(positions, coefficients, ProbeTetrahedralizer.Tetrahedralize(positions));
    }

    /// <summary>
    /// The four probes that bracket <paramref name="position"/> and the weights to blend them by, written into
    /// the caller's buffers. Indices are probe indices; weights are non-negative and sum to one on success.
    /// </summary>
    /// <param name="position">A world-space point.</param>
    /// <param name="indices">Four slots; unused ones are not written when the fallback returns a single probe.</param>
    /// <param name="weights">Four slots, parallel to <paramref name="indices"/>.</param>
    /// <returns>False when the volume holds no probes.</returns>
    public bool TrySample(Vector3 position, Span<int> indices, Span<float> weights)
    {
        if (indices.Length < 4 || weights.Length < 4)
        {
            throw new ArgumentException("A probe sample needs four index and weight slots.");
        }

        if (_positions.Length == 0)
        {
            return false;
        }

        if (_tetrahedra.Length == 0)
        {
            indices[0] = NearestProbe(position);
            weights[0] = 1f;
            indices[1] = indices[2] = indices[3] = indices[0];
            weights[1] = weights[2] = weights[3] = 0f;
            return true;
        }

        Span<float> candidate = stackalloc float[4];
        int bestTetrahedron = -1;
        float bestSlack = float.NegativeInfinity;
        Vector3[] vertices = _positions;

        for (int i = 0; i < _tetrahedra.Length; i++)
        {
            ProbeTetrahedron tetrahedron = _tetrahedra[i];
            if (!BoundsOf(tetrahedron).Contains(position))
            {
                continue;
            }

            ProbeGeometry.Barycentric(vertices, tetrahedron, position, candidate);
            float slack = MathF.Min(MathF.Min(candidate[0], candidate[1]), MathF.Min(candidate[2], candidate[3]));
            if (slack >= -1e-4f)
            {
                indices[0] = tetrahedron.A;
                indices[1] = tetrahedron.B;
                indices[2] = tetrahedron.C;
                indices[3] = tetrahedron.D;
                weights[0] = candidate[0];
                weights[1] = candidate[1];
                weights[2] = candidate[2];
                weights[3] = candidate[3];
                Normalize(weights);
                return true;
            }

            if (slack > bestSlack)
            {
                bestSlack = slack;
                bestTetrahedron = i;
            }
        }

        if (bestTetrahedron < 0)
        {
            // Outside every cell's box: too far from the cloud for the cell to be worth extrapolating from.
            indices[0] = NearestProbe(position);
            weights[0] = 1f;
            indices[1] = indices[2] = indices[3] = indices[0];
            weights[1] = weights[2] = weights[3] = 0f;
            return true;
        }

        // Outside the hull: keep the closest cell and clamp its negative barycentrics away. The result is the
        // point on that cell's surface nearest the query, which is the continuous answer a boundary needs.
        ProbeTetrahedron fallback = _tetrahedra[bestTetrahedron];
        ProbeGeometry.Barycentric(vertices, fallback, position, candidate);
        indices[0] = fallback.A;
        indices[1] = fallback.B;
        indices[2] = fallback.C;
        indices[3] = fallback.D;
        for (int i = 0; i < 4; i++)
        {
            weights[i] = MathF.Max(candidate[i], 0f);
        }

        if (!Normalize(weights))
        {
            indices[0] = NearestProbe(position);
            weights[0] = 1f;
            indices[1] = indices[2] = indices[3] = indices[0];
            weights[1] = weights[2] = weights[3] = 0f;
        }

        return true;
    }

    /// <summary>The interpolated field at <paramref name="position"/>: the blend the cells describe.</summary>
    public SphericalHarmonicsL2 Sample(Vector3 position)
    {
        if (_positions.Length == 0)
        {
            return SphericalHarmonicsL2.Zero;
        }

        Span<int> indices = stackalloc int[4];
        Span<float> weights = stackalloc float[4];
        if (!TrySample(position, indices, weights))
        {
            return SphericalHarmonicsL2.Zero;
        }

        SphericalHarmonicsL2 result = default;
        for (int i = 0; i < 4; i++)
        {
            if (weights[i] != 0f)
            {
                result.AddScaled(_coefficients[indices[i]], weights[i]);
            }
        }

        return result;
    }

    /// <summary>
    /// The light reaching a surface with <paramref name="normal"/> at <paramref name="position"/>, per unit
    /// albedo — one probe blend, then one spherical-harmonic evaluation.
    /// </summary>
    public Vector3 Evaluate(Vector3 position, Vector3 normal) => Sample(position).Evaluate(normal);

    /// <summary>The index of the probe closest to <paramref name="point"/>. Zero when the volume is empty.</summary>
    public int NearestProbe(Vector3 point)
    {
        int nearest = 0;
        float bestDistance = float.PositiveInfinity;
        for (int i = 0; i < _positions.Length; i++)
        {
            float distance = Vector3.DistanceSquared(_positions[i], point);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearest = i;
            }
        }

        return nearest;
    }

    /// <summary>The cell's four corners' bounds: the cheap reject before a barycentric test.</summary>
    private Bounds BoundsOf(ProbeTetrahedron tetrahedron)
    {
        Vector3 a = _positions[tetrahedron.A];
        Vector3 b = _positions[tetrahedron.B];
        Vector3 c = _positions[tetrahedron.C];
        Vector3 d = _positions[tetrahedron.D];
        return new Bounds(Vector3.Min(Vector3.Min(a, b), Vector3.Min(c, d)),
            Vector3.Max(Vector3.Max(a, b), Vector3.Max(c, d)));
    }

    /// <summary>Divides the weights by their sum; false when they are all zero or not finite.</summary>
    private static bool Normalize(Span<float> weights)
    {
        float total = weights[0] + weights[1] + weights[2] + weights[3];
        if (!float.IsFinite(total) || total <= 1e-6f)
        {
            return false;
        }

        for (int i = 0; i < 4; i++)
        {
            weights[i] = MathF.Max(weights[i], 0f) / total;
        }

        return true;
    }

    /// <summary>A cell's axis-aligned box, as a value so <see cref="BoundsOf"/> stays allocation-free.</summary>
    private readonly record struct Bounds(Vector3 Min, Vector3 Max)
    {
        public bool Contains(Vector3 point) =>
            point.X >= Min.X && point.X <= Max.X &&
            point.Y >= Min.Y && point.Y <= Max.Y &&
            point.Z >= Min.Z && point.Z <= Max.Z;
    }
}
