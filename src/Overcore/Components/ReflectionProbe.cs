using Overcore.Attributes;
using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A static local environment for nearby reflective materials. The cube faces use the same Right/Left/Top/Bottom/
/// Front/Back naming and baking path as a skybox; its transform and box define where the probe influences the scene.
/// </summary>
public sealed class ReflectionProbe : Component
{
    private ITexture? _environment;
    private string _resolvedCubemap = string.Empty;

    /// <summary>Asset directory containing the six cubemap faces.</summary>
    public string Cubemap { get; set; } = string.Empty;

    /// <summary>Probe volume center in this object's local space.</summary>
    public Vector3 Center { get; set; } = Vector3.Zero;

    /// <summary>Probe volume size in local space. Rotation and scale of the object transform are applied at runtime.</summary>
    public Vector3 Size { get; set; } = new(10f);

    /// <summary>Distance outside the box over which this probe fades to the global skybox.</summary>
    [Range(0f, 100f, 0.1f)]
    public float BlendDistance { get; set; } = 1f;

    /// <summary>Higher-priority probes win when their influence volumes overlap.</summary>
    public int Priority { get; set; }

    /// <summary>The cached cubemap texture assigned by the scene loader.</summary>
    public ITexture? Environment => _environment;

    /// <summary>Assigns the loaded environment map; the resource manager owns the texture lifetime.</summary>
    public void SetEnvironment(ITexture? environment)
    {
        _environment = environment;
        _resolvedCubemap = Cubemap;
    }

    internal void ResolveEnvironment(IResourceManager resources)
    {
        if (_resolvedCubemap == Cubemap)
            return;
        _resolvedCubemap = Cubemap;
        _environment = string.IsNullOrWhiteSpace(Cubemap)
            ? null
            : resources.GetSkybox(Cubemap)?.CubeMapTexture;
    }

    /// <summary>Finds the highest-ranked probe influencing the point, using priority, blend weight, then distance.</summary>
    public static EnvironmentProbeBinding Resolve(IEnumerable<GameObject> objects, Vector3 worldPosition,
        ITexture? globalEnvironment, IResourceManager? resources = null)
    {
        ReflectionProbeBlendSelection? selection = SelectBlend(objects, worldPosition, resources);
        ITexture? local = selection?.Primary.Probe.Environment ?? globalEnvironment;
        ITexture? secondary = selection?.Secondary?.Probe.Environment ?? local;
        return new EnvironmentProbeBinding(local, secondary, globalEnvironment,
            EnvironmentProbeParameters.Create(local, secondary, globalEnvironment, selection));
    }

    public static ReflectionProbeSelection? Select(IEnumerable<GameObject> objects, Vector3 worldPosition,
        IResourceManager? resources = null) => SelectBlend(objects, worldPosition, resources)?.Primary;

    public static ReflectionProbeBlendSelection? SelectBlend(IEnumerable<GameObject> objects, Vector3 worldPosition,
        IResourceManager? resources = null)
    {
        List<ReflectionProbeSelection> candidates = [];
        foreach (GameObject gameObject in objects)
        {
            if (!gameObject.ActiveInHierarchy)
                continue;
            foreach (ReflectionProbe probe in gameObject.GetComponents<ReflectionProbe>())
            {
                if (!probe.Enabled)
                    continue;
                if (resources is not null)
                    probe.ResolveEnvironment(resources);
                if (probe._environment is null)
                    continue;
                ReflectionProbeSelection selection = probe.GetSelection(worldPosition);
                if (selection.Weight > 0f)
                    candidates.Add(selection);
            }
        }

        if (candidates.Count == 0)
            return null;
        int priority = candidates.Max(candidate => candidate.Probe.Priority);
        ReflectionProbeSelection[] selected = candidates
            .Where(candidate => candidate.Probe.Priority == priority)
            .OrderByDescending(candidate => candidate.Weight)
            .ThenBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Volume)
            .Take(2)
            .ToArray();
        return new ReflectionProbeBlendSelection(selected[0], selected.Length > 1 ? selected[1] : null);
    }

    private ReflectionProbeSelection GetSelection(Vector3 worldPosition)
    {
        Matrix4x4 model = Transform.GetModelMatrix();
        Vector3 center = Vector3.Transform(Center, model);
        Vector3 half = Vector3.Abs(Size) * 0.5f;
        Vector3 extents = new(
            MathF.Abs(model.M11) * half.X + MathF.Abs(model.M21) * half.Y + MathF.Abs(model.M31) * half.Z,
            MathF.Abs(model.M12) * half.X + MathF.Abs(model.M22) * half.Y + MathF.Abs(model.M32) * half.Z,
            MathF.Abs(model.M13) * half.X + MathF.Abs(model.M23) * half.Y + MathF.Abs(model.M33) * half.Z);
        Vector3 min = center - extents;
        Vector3 max = center + extents;
        Vector3 closest = Vector3.Clamp(worldPosition, min, max);
        float distance = Vector3.Distance(worldPosition, closest);
        float blendDistance = Math.Max(BlendDistance, 0f);
        float weight = distance <= 1e-5f ? 1f : blendDistance > 1e-5f ? Math.Clamp(1f - distance / blendDistance, 0f, 1f) : 0f;
        return new ReflectionProbeSelection(this, center, min, max, weight, distance, extents.X * extents.Y * extents.Z);
    }
}

/// <param name="Probe">Selected probe.</param>
/// <param name="Center">World-space probe-box center.</param>
/// <param name="Min">World-space axis-aligned box minimum.</param>
/// <param name="Max">World-space axis-aligned box maximum.</param>
/// <param name="Weight">Blend weight relative to the global environment.</param>
/// <param name="Distance">Distance from the query point to the box.</param>
/// <param name="Volume">Volume used as a tie-break between containing probes.</param>
public readonly record struct ReflectionProbeSelection(
    ReflectionProbe Probe, Vector3 Center, Vector3 Min, Vector3 Max, float Weight, float Distance, float Volume);

/// <summary>The highest-priority probes selected for one submesh, at most two.</summary>
public readonly record struct ReflectionProbeBlendSelection(
    ReflectionProbeSelection Primary, ReflectionProbeSelection? Secondary);

/// <summary>Per-draw environment/probe textures and constants.</summary>
public readonly record struct EnvironmentProbeBinding(
    ITexture? Local, ITexture? Secondary, ITexture? Global, EnvironmentProbeParameters Parameters);

/// <summary>Per-draw environment and two-probe bounds, packed into the material uniform block.</summary>
public readonly record struct EnvironmentProbeParameters(
    Vector4 EnvironmentSettings,
    Vector4 ProbeCenter, Vector4 ProbeMin, Vector4 ProbeMax,
    Vector4 SecondaryProbeCenter, Vector4 SecondaryProbeMin, Vector4 SecondaryProbeMax,
    Vector4 ProbeWeights, Vector4 SecondaryProbeLod)
{
    public static EnvironmentProbeParameters Create(ITexture? local, ITexture? secondary, ITexture? global,
        ReflectionProbeBlendSelection? selection)
    {
        bool hasGlobal = global is not null;
        ReflectionProbeSelection? primary = selection?.Primary;
        ReflectionProbeSelection? second = selection?.Secondary;
        return new EnvironmentProbeParameters(
            new Vector4(primary is null ? 0f : 1f, MaxLod(local), MaxLod(global),
                hasGlobal || primary is not null ? 1f : 0f),
            new Vector4(primary?.Center ?? Vector3.Zero, 1f),
            new Vector4(primary?.Min ?? Vector3.Zero, hasGlobal ? 1f : 0f),
            new Vector4(primary?.Max ?? Vector3.Zero, primary?.Probe.BlendDistance ?? 0f),
            new Vector4(second?.Center ?? Vector3.Zero, 1f),
            new Vector4(second?.Min ?? Vector3.Zero, hasGlobal ? 1f : 0f),
            new Vector4(second?.Max ?? Vector3.Zero, second?.Probe.BlendDistance ?? 0f),
            new Vector4(primary is null ? 0f : 1f, second is null ? 0f : 1f, hasGlobal ? 1f : 0f, 0f),
            new Vector4(MaxLod(secondary), 0f, 0f, 0f));
    }

    private static float MaxLod(ITexture? texture) => texture is IBakedEnvironmentMap baked
        ? baked.SpecularMaxLod
        : 0f;
}
