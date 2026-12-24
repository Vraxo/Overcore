using System.Numerics;
using Overcore.Core;

namespace Overcore.Rendering.Lighting;

/// <summary>Controls the deterministic CPU probe bake: how finely the sphere is sampled and what the sky is worth.</summary>
public sealed record LightProbeBakeSettings
{
    /// <summary>
    /// How many directions each probe integrates over. 128 resolves a room's corners; 32 is enough for an
    /// open-sky island and a twentieth of the cost. The direction set is a Fibonacci spiral, so the number is
    /// the only thing that decides the sample positions — there is no random seed to keep.
    /// </summary>
    public int DirectionCount { get; init; } = 128;

    /// <summary>
    /// The radiance arriving from an unobstructed direction — the sky, in the engine's ambient convention:
    /// <c>Light.AmbientStrength × Light.Color × Light.Intensity</c>. It is what a probe-lit fragment receives
    /// where the scene has nothing to say, so a bake started with the scene's own ambient term replaces the
    /// flat ambient with no visible step.
    /// </summary>
    public Vector3 AmbientColor { get; init; } = new(0.08f);

    /// <summary>
    /// Whether a scene bake takes the sky from the scene itself — the first enabled directional light's
    /// <c>Color × Intensity × AmbientStrength</c> — instead of <see cref="AmbientColor"/>. On by default, because
    /// the point of a probe bake is to agree with the frame it lights.
    /// </summary>
    public bool UseSceneAmbient { get; init; } = true;

    /// <summary>How much of a lit surface's light comes back off it. Lootopia's island bounce is the default.</summary>
    public float IndirectBounceStrength { get; init; } = 0.35f;

    /// <summary>How far a probe looks for a surface to bounce off. Beyond this the direction counts as open sky.</summary>
    public float IndirectBounceDistance { get; init; } = 8f;

    /// <summary>The longest light or visibility ray, in world units.</summary>
    public float MaxDistance { get; init; } = 1000f;

    /// <summary>How far off a surface a ray starts, so the surface it starts on does not occlude it.</summary>
    public float RayBias { get; init; } = 0.002f;

    /// <summary>Throws when a value is outside its documented range — the gate a scene bake runs before it starts.</summary>
    public void Validate()
    {
        if (DirectionCount is < 4 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(DirectionCount), "A probe integrates over between 4 and 4096 directions.");
        }

        if (!float.IsFinite(AmbientColor.X) || !float.IsFinite(AmbientColor.Y) || !float.IsFinite(AmbientColor.Z) ||
            AmbientColor.X < 0f || AmbientColor.Y < 0f || AmbientColor.Z < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(AmbientColor), "Ambient radiance must be finite and non-negative.");
        }

        if (!float.IsFinite(IndirectBounceStrength) || IndirectBounceStrength is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(IndirectBounceStrength), "Bounce strength is a 0–1 fraction.");
        }

        if (!float.IsFinite(IndirectBounceDistance) || IndirectBounceDistance <= 0f ||
            !float.IsFinite(MaxDistance) || MaxDistance <= 0f ||
            !float.IsFinite(RayBias) || RayBias < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(LightProbeBakeSettings), "Distances and the ray bias must be finite and positive.");
        }
    }
}

/// <summary>
/// Bakes each probe's spherical-harmonic field by integrating the light that reaches it — Unity's probe bake,
/// on this engine's own visibility kernel.
/// </summary>
/// <remarks>
/// <para>
/// The bake shares <see cref="LightmapBakeMesh"/>, <see cref="BakedLight"/> and the same triangle BVH the
/// static lightmapper traces against, so a probe and the wall beside it agree about where the light comes from
/// by construction rather than by two bakers being tuned to match. That is the difference from Unity, where the
/// progressive lightmapper and the probe bake are separate passes whose results a scene has to reconcile.
/// </para>
/// <para>
/// <b>What a probe holds is indirect light only.</b> Direct sunlight, lamps and the sun's shadow belong to the
/// realtime lights that are already shading the object; a probe adds the part the realtime path cannot see —
/// the sky fill where nothing blocks it, and the bounce coming back off the surfaces around it. Baking direct
/// light into the probe as well would double every light that has a probe under it, so the bake deliberately
/// leaves it out and the shader adds the probe's answer to the same ambient term it replaces.
/// </para>
/// <para>
/// Occlusion is ambient occlusion: a direction that hits geometry within
/// <see cref="LightProbeBakeSettings.IndirectBounceDistance"/> contributes what that surface bounces instead of
/// the open sky, so a probe under a roof is darker than one beside it without a separate AO pass. A probe
/// buried inside a mesh sees only geometry at every angle and comes out nearly black, which is the honest
/// answer — a probe that is not in the play space is a probe that will light nothing.
/// </para>
/// </remarks>
public static class LightProbeBaker
{
    /// <summary>
    /// Bakes one field per position, in the same order. Deterministic for a given scene snapshot, settings and
    /// probe order; the result is never negative, because a field reconstructed from radiance samples has no
    /// reason to hold negative energy.
    /// </summary>
    /// <param name="positions">Probe positions, world space.</param>
    /// <param name="meshes">Every triangle mesh that occludes or bounces — usually the whole scene.</param>
    /// <param name="lights">The scene's bakeable lights, as the static bake sees them.</param>
    /// <param name="settings">Bake controls; defaults are the Lootopia island's.</param>
    /// <param name="cancellationToken">Checked once per probe.</param>
    public static IReadOnlyList<SphericalHarmonicsL2> Bake(IReadOnlyList<Vector3> positions,
        IReadOnlyList<LightmapBakeMesh> meshes, IReadOnlyList<BakedLight> lights,
        LightProbeBakeSettings? settings = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(meshes);
        ArgumentNullException.ThrowIfNull(lights);

        LightProbeBakeSettings bakeSettings = settings ?? new LightProbeBakeSettings();
        bakeSettings.Validate();

        if (positions.Count == 0)
        {
            return [];
        }

        LightmapTriangleBvh triangles = CollectTriangles(meshes);
        SphericalHarmonicsL2[] fields = new SphericalHarmonicsL2[positions.Count];
        float sampleWeight = 4f * MathF.PI / bakeSettings.DirectionCount;

        for (int probe = 0; probe < positions.Count; probe++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Vector3 position = positions[probe];
            if (!IsFinite(position))
            {
                fields[probe] = SphericalHarmonicsL2.Ambient(bakeSettings.AmbientColor);
                continue;
            }

            SphericalHarmonicsL2 field = default;
            for (int direction = 0; direction < bakeSettings.DirectionCount; direction++)
            {
                Vector3 incoming = FibonacciDirection(direction, bakeSettings.DirectionCount);
                Vector3 radiance;
                if (triangles.TryIntersect(position, incoming, bakeSettings.IndirectBounceDistance, -1, out LightmapRayHit hit))
                {
                    // The surface the ray found is what that direction shows: the light it receives, times how
                    // much of it comes back, times the bounce fraction the scene asked for.
                    Vector3 received = bakeSettings.AmbientColor +
                        EvaluateDirect(hit.Position, hit.Normal, hit.Layer, lights, triangles, bakeSettings);
                    radiance = hit.Albedo * received * bakeSettings.IndirectBounceStrength;
                }
                else
                {
                    radiance = bakeSettings.AmbientColor;
                }

                field.Accumulate(radiance, incoming, sampleWeight);
            }

            field.ClampNegative();
            fields[probe] = field;
        }

        return fields;
    }

    /// <summary>
    /// One direction of a Fibonacci spiral: the sequence that covers a sphere most evenly without a random
    /// number generator, so a rebake of an unchanged scene produces the same numbers on every machine.
    /// </summary>
    /// <param name="index">0-based sample index.</param>
    /// <param name="count">How many samples the spiral has.</param>
    public static Vector3 FibonacciDirection(int index, int count)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "A spiral needs at least one sample.");
        }

        // z walks the sphere's polar axis uniformly; the golden angle turns each ring by an irrational amount so
        // no two rings line up.
        float z = 1f - (2f * index + 1f) / count;
        float radius = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
        float angle = index * 2.39996323f;
        return new Vector3(radius * MathF.Cos(angle), z, radius * MathF.Sin(angle));
    }

    /// <summary>
    /// The light a surface point receives directly, the same arithmetic the static lightmapper applies to a
    /// texel: the light's colour, its intensity, distance attenuation with a squared falloff, the spot cone,
    /// the cosine at the receiver, the light's layer mask, and a shadow ray.
    /// </summary>
    private static Vector3 EvaluateDirect(Vector3 position, Vector3 normal, int layer,
        IReadOnlyList<BakedLight> lights, LightmapTriangleBvh triangles, LightProbeBakeSettings settings)
    {
        Vector3 result = Vector3.Zero;
        foreach (BakedLight light in lights)
        {
            if ((light.CullingMask & LayerMask.ToMask(layer)) == 0 ||
                !float.IsFinite(light.Intensity) || light.Intensity <= 0f || !IsFinite(light.Color) ||
                ((light.Type == LightmapLightType.Directional || light.Type == LightmapLightType.Spot) &&
                    (!IsFinite(light.Direction) || light.Direction.LengthSquared() < 1e-12f)) ||
                ((light.Type == LightmapLightType.Point || light.Type == LightmapLightType.Spot) &&
                    (!IsFinite(light.Position) || !float.IsFinite(light.Range) || light.Range <= 0f)) ||
                (light.Type == LightmapLightType.Spot &&
                    (!float.IsFinite(light.InnerConeAngle) || !float.IsFinite(light.OuterConeAngle) ||
                     light.InnerConeAngle < 0f || light.OuterConeAngle < light.InnerConeAngle || light.OuterConeAngle >= 90f)))
            {
                continue;
            }

            Vector3 direction;
            float attenuation = 1f;
            float maxDistance = settings.MaxDistance;
            if (light.Type == LightmapLightType.Directional)
            {
                direction = Vector3.Normalize(-light.Direction);
            }
            else
            {
                Vector3 delta = light.Position - position;
                float distance = delta.Length();
                if (distance <= 1e-6f || distance > MathF.Min(settings.MaxDistance, light.Range))
                {
                    continue;
                }

                direction = delta / distance;
                maxDistance = distance - settings.RayBias;
                float normalized = distance / MathF.Max(light.Range, 1e-5f);
                attenuation = MathF.Pow(Math.Clamp(1f - normalized, 0f, 1f), 2f);
                if (light.Type == LightmapLightType.Spot)
                {
                    // Outward from the surface against the light's own aim: a spot whose cone the surface is
                    // behind lights nothing, even if it is inside the range sphere.
                    float theta = Vector3.Dot(-direction, Vector3.Normalize(light.Direction));
                    float innerCos = MathF.Cos(light.InnerConeAngle * (MathF.PI / 180f));
                    float outerCos = MathF.Cos(light.OuterConeAngle * (MathF.PI / 180f));
                    float cone = innerCos <= outerCos
                        ? theta >= outerCos ? 1f : 0f
                        : Math.Clamp((theta - outerCos) / (innerCos - outerCos), 0f, 1f);
                    attenuation *= cone;
                }
            }

            float cosine = Math.Max(Vector3.Dot(normal, direction), 0f);
            if (attenuation <= 0f || cosine <= 0f ||
                triangles.IsOccluded(position + normal * settings.RayBias, direction, maxDistance, light.CullingMask))
            {
                continue;
            }

            result += light.Color * (light.Intensity * attenuation * cosine);
        }

        return result;
    }

    /// <summary>The scene's triangles as the bake's BVH holds them, with the albedo each surface reflects.</summary>
    private static LightmapTriangleBvh CollectTriangles(IReadOnlyList<LightmapBakeMesh> meshes)
    {
        var triangles = new List<LightmapTriangle>();
        foreach (LightmapBakeMesh mesh in meshes)
        {
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                Vertex va = mesh.Vertices[(int)mesh.Indices[i]];
                Vertex vb = mesh.Vertices[(int)mesh.Indices[i + 1]];
                Vertex vc = mesh.Vertices[(int)mesh.Indices[i + 2]];
                Vector3 a = Vector3.Transform(va.Position, mesh.WorldTransform);
                Vector3 b = Vector3.Transform(vb.Position, mesh.WorldTransform);
                Vector3 c = Vector3.Transform(vc.Position, mesh.WorldTransform);
                Vector3 colorA = mesh.AlbedoByIndex is null ? new Vector3(va.Color.R, va.Color.G, va.Color.B) : mesh.AlbedoByIndex[i];
                Vector3 colorB = mesh.AlbedoByIndex is null ? new Vector3(vb.Color.R, vb.Color.G, vb.Color.B) : mesh.AlbedoByIndex[i + 1];
                Vector3 colorC = mesh.AlbedoByIndex is null ? new Vector3(vc.Color.R, vc.Color.G, vc.Color.B) : mesh.AlbedoByIndex[i + 2];
                triangles.Add(new LightmapTriangle(a, b, c, colorA, colorB, colorC, mesh.Layer));
            }
        }

        return LightmapTriangleBvh.Build([.. triangles]);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
