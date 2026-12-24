using System.Numerics;

namespace Overcore.Rendering.Lighting;

/// <summary>
/// An order-2 (nine-coefficient) spherical-harmonic field: what a light probe stores and what a renderer
/// evaluates per fragment. This is Unity's <c>SphericalHarmonicsL2</c>, the same basis, the same nine
/// coefficients, the same evaluation.
/// </summary>
/// <remarks>
/// <para>
/// The coefficients are the projection of an incoming radiance field <c>L(ω)</c> onto the real spherical
/// harmonics,
/// <c>c_lm = ∫ L(ω) Y_lm(ω) dω</c>,
/// so the field a probe holds is unit-agnostic radiance. <see cref="Evaluate"/> then applies the
/// Ramamoorthi–Hanrahan convolution that turns that radiance into a Lambertian response:
/// <c>(1/π) ∫ L(ω) max(0, n·ω) dω = Σ_l k_l Σ_m c_lm Y_lm(n)</c> with <c>k = (1, 2/3, 1/4)</c> —
/// <c>π</c>, <c>2π/3</c> and <c>π/4</c> divided by the <c>1/π</c> the Lambertian BRDF already carries.
/// </para>
/// <para>
/// That normalisation is chosen so the result composes with this engine's existing ambient term rather than
/// sitting beside it: a uniform radiance <c>a</c> (the value a scene's
/// <c>Light.AmbientStrength × Light.Color × Light.Intensity</c> stands for) evaluates to exactly <c>a</c> for
/// every normal, which is what makes a probe-lit fragment pixel-identical to the flat ambient term it
/// replaces at bake time. A delta light of intensity <c>I</c> along <c>d</c> evaluates to
/// <c>I·(0.34 + 0.16·n·d + 0.15·(n·d)² − 0.05)</c> — the smooth order-2 lobe Unity has, peaking at ~0.85 of
/// the true clamped cosine and losing the rest to band truncation, which is why probe lighting is an
/// approximation of indirect light and never a replacement for direct light.
/// </para>
/// <para>
/// Ordering matches Unity's <c>SHAr, SHAg, SHAb, SHBr, …</c> packing: index 0 is <c>l=0</c>, 1–3 are
/// <c>l=1</c> (<c>y, z, x</c>), 4–8 are <c>l=2</c> (<c>xy, yz, 3z²−1, xz, x²−y²</c>).
/// </para>
/// </remarks>
public struct SphericalHarmonicsL2 : IEquatable<SphericalHarmonicsL2>
{
    /// <summary>How many coefficients one field has: one for <c>l=0</c>, three for <c>l=1</c>, five for <c>l=2</c>.</summary>
    public const int CoefficientCount = 9;

    // Y_0^0, Y_1^-1 … Y_2^2, in the order Unity packs them.
    private Vector3 _l00;
    private Vector3 _l1m1;
    private Vector3 _l10;
    private Vector3 _l11;
    private Vector3 _l2m2;
    private Vector3 _l2m1;
    private Vector3 _l20;
    private Vector3 _l21;
    private Vector3 _l22;

    /// <summary>One coefficient by the index order documented on the type. The zero field, by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is not 0–8.</exception>
    public Vector3 this[int index]
    {
        readonly get => index switch
        {
            0 => _l00,
            1 => _l1m1,
            2 => _l10,
            3 => _l11,
            4 => _l2m2,
            5 => _l2m1,
            6 => _l20,
            7 => _l21,
            8 => _l22,
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, "An order-2 field has nine coefficients.")
        };
        set
        {
            switch (index)
            {
                case 0: _l00 = value; break;
                case 1: _l1m1 = value; break;
                case 2: _l10 = value; break;
                case 3: _l11 = value; break;
                case 4: _l2m2 = value; break;
                case 5: _l2m1 = value; break;
                case 6: _l20 = value; break;
                case 7: _l21 = value; break;
                case 8: _l22 = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(index), index, "An order-2 field has nine coefficients.");
            }
        }
    }

    /// <summary>The field that evaluates to zero in every direction: no probes, or a probe baked in a sealed box.</summary>
    public static SphericalHarmonicsL2 Zero => default;

    /// <summary>
    /// The field of one constant radiance arriving from every direction — Unity's <c>RenderSettings.ambientProbe</c>.
    /// It evaluates to exactly <paramref name="radiance"/> for every normal.
    /// </summary>
    public static SphericalHarmonicsL2 Ambient(Vector3 radiance)
    {
        SphericalHarmonicsL2 result = default;
        // c_00 = ∫ a · Y_00 dω = a · Y_00 · 4π = a · 2√π, since Y_00 = 1/(2√π).
        result._l00 = radiance * (2f * MathF.Sqrt(MathF.PI));
        return result;
    }

    /// <summary>
    /// The field of a light that arrives only along <paramref name="direction"/> with radiance
    /// <paramref name="radiance"/> — a directional light, or a probe with nothing to integrate. Delta lights
    /// project exactly: <c>c_lm = radiance · Y_lm(direction)</c>.
    /// </summary>
    public static SphericalHarmonicsL2 Directional(Vector3 radiance, Vector3 direction)
    {
        SphericalHarmonicsL2 result = default;
        result.Accumulate(radiance, direction, 1f);
        return result;
    }

    /// <summary>
    /// Writes the nine basis values for <paramref name="direction"/> into <paramref name="basis"/>. The direction
    /// is normalised first; a zero direction writes the <c>l=0</c> basis only, which is the DC term.
    /// </summary>
    public static void EvaluateBasis(Vector3 direction, Span<float> basis)
    {
        if (basis.Length < CoefficientCount)
        {
            throw new ArgumentException($"A basis needs {CoefficientCount} entries.", nameof(basis));
        }

        if (direction.LengthSquared() < 1e-12f)
        {
            direction = Vector3.UnitY;
        }
        else
        {
            direction = Vector3.Normalize(direction);
        }

        float x = direction.X, y = direction.Y, z = direction.Z;

        basis[0] = 0.282095f;                       // Y_0^0
        basis[1] = 0.488603f * y;                   // Y_1^-1
        basis[2] = 0.488603f * z;                   // Y_1^0
        basis[3] = 0.488603f * x;                   // Y_1^1
        basis[4] = 1.092548f * x * y;               // Y_2^-2
        basis[5] = 1.092548f * y * z;               // Y_2^-1
        basis[6] = 0.315392f * (3f * z * z - 1f);   // Y_2^0
        basis[7] = 1.092548f * x * z;               // Y_2^1
        basis[8] = 0.546274f * (x * x - y * y);     // Y_2^2
    }

    /// <summary>
    /// Adds one quadrature sample of the radiance field: <c>this += radiance · Y(direction) · weight</c>.
    /// A Monte Carlo bake sums this over a direction set that covers the sphere with
    /// <c>Σ weight = 4π</c>, which is the discrete form of <c>∫ L Y dω</c>.
    /// </summary>
    public void Accumulate(Vector3 radiance, Vector3 direction, float weight)
    {
        Span<float> basis = stackalloc float[CoefficientCount];
        EvaluateBasis(direction, basis);

        // radiance * basis is the same nine-vector added once; written out so no allocation happens per sample.
        _l00 += radiance * (basis[0] * weight);
        _l1m1 += radiance * (basis[1] * weight);
        _l10 += radiance * (basis[2] * weight);
        _l11 += radiance * (basis[3] * weight);
        _l2m2 += radiance * (basis[4] * weight);
        _l2m1 += radiance * (basis[5] * weight);
        _l20 += radiance * (basis[6] * weight);
        _l21 += radiance * (basis[7] * weight);
        _l22 += radiance * (basis[8] * weight);
    }

    /// <summary>
    /// The Lambertian response per unit albedo at <paramref name="normal"/>:
    /// <c>(1/π) ∫ L(ω) max(0, n·ω) dω</c>, band-convolved. Multiply by a material's albedo to get the
    /// irradiance that reaches it; a constant field comes back unchanged.
    /// </summary>
    public readonly Vector3 Evaluate(Vector3 normal)
    {
        if (normal.LengthSquared() < 1e-12f)
        {
            normal = Vector3.UnitY;
        }
        else
        {
            normal = Vector3.Normalize(normal);
        }

        Span<float> basis = stackalloc float[CoefficientCount];
        EvaluateBasis(normal, basis);

        // k_l = π_l / π: (1, 2/3, 1/4). Written per band so the reason is visible where the numbers are.
        const float k0 = 1f;
        const float k1 = 2f / 3f;
        const float k2 = 1f / 4f;

        return _l00 * (basis[0] * k0)
             + _l1m1 * (basis[1] * k1)
             + _l10 * (basis[2] * k1)
             + _l11 * (basis[3] * k1)
             + _l2m2 * (basis[4] * k2)
             + _l2m1 * (basis[5] * k2)
             + _l20 * (basis[6] * k2)
             + _l21 * (basis[7] * k2)
             + _l22 * (basis[8] * k2);
    }

    /// <summary>The nine coefficients as <c>[r0, g0, b0, r1, g1, b1, …]</c>, the packing the shaders read.</summary>
    public readonly void WriteCoefficients(Span<float> destination)
    {
        if (destination.Length < CoefficientCount * 3)
        {
            throw new ArgumentException($"A coefficient buffer needs {CoefficientCount * 3} floats.", nameof(destination));
        }

        for (int index = 0; index < CoefficientCount; index++)
        {
            Vector3 coefficient = this[index];
            destination[index * 3] = coefficient.X;
            destination[index * 3 + 1] = coefficient.Y;
            destination[index * 3 + 2] = coefficient.Z;
        }
    }

    /// <summary>Adds <paramref name="other"/> scaled by <paramref name="scale"/>: one interpolation step's half.</summary>
    public void AddScaled(in SphericalHarmonicsL2 other, float scale)
    {
        _l00 += other._l00 * scale;
        _l1m1 += other._l1m1 * scale;
        _l10 += other._l10 * scale;
        _l11 += other._l11 * scale;
        _l2m2 += other._l2m2 * scale;
        _l2m1 += other._l2m1 * scale;
        _l20 += other._l20 * scale;
        _l21 += other._l21 * scale;
        _l22 += other._l22 * scale;
    }

    /// <summary>Multiplies every coefficient, which scales the reconstructed field by the same factor.</summary>
    public void Scale(float factor)
    {
        _l00 *= factor;
        _l1m1 *= factor;
        _l10 *= factor;
        _l11 *= factor;
        _l2m2 *= factor;
        _l2m1 *= factor;
        _l20 *= factor;
        _l21 *= factor;
        _l22 *= factor;
    }

    /// <summary>The straight-line blend of two fields — how a point between two probes is reconstructed.</summary>
    public static SphericalHarmonicsL2 Lerp(in SphericalHarmonicsL2 from, in SphericalHarmonicsL2 to, float t)
    {
        SphericalHarmonicsL2 result = default;
        result.AddScaled(from, 1f - t);
        result.AddScaled(to, t);
        return result;
    }

    /// <summary>
    /// The weighted sum of several fields — the tetrahedral interpolation a real probe volume performs. Weights
    /// are used as given and are expected to sum to one; a zero total yields <see cref="Zero"/>.
    /// </summary>
    public static SphericalHarmonicsL2 WeightedSum(
        IReadOnlyList<SphericalHarmonicsL2> fields, ReadOnlySpan<int> indices, ReadOnlySpan<float> weights)
    {
        ArgumentNullException.ThrowIfNull(fields);

        if (indices.Length != weights.Length)
        {
            throw new ArgumentException("Every index needs one weight.", nameof(weights));
        }

        SphericalHarmonicsL2 result = default;
        for (int i = 0; i < indices.Length; i++)
        {
            if (weights[i] == 0f)
            {
                continue;
            }

            result.AddScaled(fields[indices[i]], weights[i]);
        }

        return result;
    }

    /// <summary>Whether every coefficient is finite — the check a loader makes before trusting a baked asset.</summary>
    public readonly bool IsFinite =>
        IsFiniteVector(_l00) && IsFiniteVector(_l1m1) && IsFiniteVector(_l10) && IsFiniteVector(_l11) &&
        IsFiniteVector(_l2m2) && IsFiniteVector(_l2m1) && IsFiniteVector(_l20) && IsFiniteVector(_l21) &&
        IsFiniteVector(_l22);

    /// <summary>Whether every coefficient is non-negative. A radiance field is; a ringing reconstruction may not be.</summary>
    public readonly bool IsNonNegative =>
        IsNonNegativeVector(_l00) && IsNonNegativeVector(_l1m1) && IsNonNegativeVector(_l10) &&
        IsNonNegativeVector(_l11) && IsNonNegativeVector(_l2m2) && IsNonNegativeVector(_l2m1) &&
        IsNonNegativeVector(_l20) && IsNonNegativeVector(_l21) && IsNonNegativeVector(_l22);

    /// <summary>Clamps every coefficient at zero: what a bake does before it stores a field it took from rays.</summary>
    public void ClampNegative()
    {
        _l00 = Vector3.Max(_l00, Vector3.Zero);
        _l1m1 = Vector3.Max(_l1m1, Vector3.Zero);
        _l10 = Vector3.Max(_l10, Vector3.Zero);
        _l11 = Vector3.Max(_l11, Vector3.Zero);
        _l2m2 = Vector3.Max(_l2m2, Vector3.Zero);
        _l2m1 = Vector3.Max(_l2m1, Vector3.Zero);
        _l20 = Vector3.Max(_l20, Vector3.Zero);
        _l21 = Vector3.Max(_l21, Vector3.Zero);
        _l22 = Vector3.Max(_l22, Vector3.Zero);
    }

    public static SphericalHarmonicsL2 operator +(SphericalHarmonicsL2 left, SphericalHarmonicsL2 right)
    {
        SphericalHarmonicsL2 result = left;
        result.AddScaled(right, 1f);
        return result;
    }

    public static SphericalHarmonicsL2 operator *(SphericalHarmonicsL2 value, float scale)
    {
        SphericalHarmonicsL2 result = value;
        result.Scale(scale);
        return result;
    }

    public readonly bool Equals(SphericalHarmonicsL2 other) =>
        _l00 == other._l00 && _l1m1 == other._l1m1 && _l10 == other._l10 && _l11 == other._l11 &&
        _l2m2 == other._l2m2 && _l2m1 == other._l2m1 && _l20 == other._l20 && _l21 == other._l21 &&
        _l22 == other._l22;

    public override readonly bool Equals(object? obj) => obj is SphericalHarmonicsL2 other && Equals(other);

    public override readonly int GetHashCode() =>
        // HashCode.Combine takes eight arguments; the ninth rides along in a nested combine.
        HashCode.Combine(_l00, _l1m1, _l10, _l11, _l2m2, _l2m1, _l20, HashCode.Combine(_l21, _l22));

    public static bool operator ==(SphericalHarmonicsL2 left, SphericalHarmonicsL2 right) => left.Equals(right);

    public static bool operator !=(SphericalHarmonicsL2 left, SphericalHarmonicsL2 right) => !left.Equals(right);

    public override readonly string ToString() =>
        $"SH2(area={_l00.X:0.####},{_l00.Y:0.####},{_l00.Z:0.####})";

    private static bool IsFiniteVector(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsNonNegativeVector(Vector3 value) =>
        value.X >= 0f && value.Y >= 0f && value.Z >= 0f;
}
