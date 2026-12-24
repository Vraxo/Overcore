using System.Numerics;
using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering.Lighting;

/// <summary>
/// The scene-facing half of probe lighting: which clouds a scene has, in the order a point is answered by
/// them, and the one call a renderer or a script makes to ask "what light is here?".
/// </summary>
/// <remarks>
/// <para>
/// The ordering rule is Unity's: the highest <see cref="LightProbeGroup.Priority"/> first, then scene order,
/// and the first cloud whose bounds contain the point answers it. Bounds are an axis-aligned box, not the
/// hull of the tetrahedralisation, so a point in a notch of the cloud still reaches the volume — which then
/// clamps to its nearest cell rather than failing, the behaviour
/// <see cref="LightProbeVolume.TrySample"/> documents.
/// </para>
/// <para>
/// This is a per-query walk over the scene's groups, not a spatial index: a scene has a handful of groups, and
/// a renderer asks once per object per frame. A world with hundreds of overlapping clouds would want the
/// lookup moved into the render list, where it can be done once per object instead of once per submesh.
/// </para>
/// </remarks>
public static class LightProbes
{
    /// <summary>
    /// The scene's enabled groups, in the order they answer: priority descending, then scene order. A group
    /// with no authored probes is left out — it has nothing to load.
    /// </summary>
    public static IReadOnlyList<LightProbeGroup> Groups(Scene? scene)
    {
        if (scene is null)
        {
            return [];
        }

        List<(LightProbeGroup Group, int Order)> found = [];
        int order = 0;
        foreach (GameObject gameObject in scene.GameObjects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (LightProbeGroup group in gameObject.GetComponents<LightProbeGroup>())
            {
                if (group.Enabled && group.ProbeCount > 0)
                {
                    found.Add((group, order++));
                }
            }
        }

        return [.. found
            .OrderByDescending(entry => entry.Group.Priority)
            .ThenBy(entry => entry.Order)
            .Select(entry => entry.Group)];
    }

    /// <summary>
    /// Loads every group's baked cloud, resolving <see cref="LightProbeGroup.BakedProbes"/> against
    /// <paramref name="projectRoot"/>, and reports how many clouds are now resident.
    /// </summary>
    public static int Load(Scene? scene, string? projectRoot)
    {
        int loaded = 0;
        foreach (LightProbeGroup group in Groups(scene))
        {
            if (group.EnsureVolume(projectRoot ?? string.Empty) is not null)
            {
                loaded++;
            }
        }

        return loaded;
    }

    /// <summary>
    /// The interpolated field at a world position: the first group whose cloud contains it, or false when no
    /// probe covers the point — the caller then keeps the scene's flat ambient term.
    /// </summary>
    public static bool TrySample(Scene? scene, Vector3 worldPosition, out SphericalHarmonicsL2 field)
    {
        foreach (LightProbeGroup group in Groups(scene))
        {
            if (group.Volume is { } volume && volume.BoundsContain(worldPosition))
            {
                field = volume.Sample(worldPosition);
                return true;
            }
        }

        field = SphericalHarmonicsL2.Zero;
        return false;
    }

    /// <summary>
    /// The indirect light reaching a surface at <paramref name="worldPosition"/> with
    /// <paramref name="worldNormal"/>, per unit albedo — multiply by a material's base colour to get what it
    /// receives. Zero where no probes cover the point.
    /// </summary>
    public static Vector3 Evaluate(Scene? scene, Vector3 worldPosition, Vector3 worldNormal) =>
        TrySample(scene, worldPosition, out SphericalHarmonicsL2 field) ? field.Evaluate(worldNormal) : Vector3.Zero;

    /// <summary>
    /// Whether the scene has any loaded probe coverage at all — the switch a renderer reads before it binds
    /// probe uniforms, so a scene without probes draws exactly the frame it drew before this layer existed.
    /// </summary>
    public static bool HasCoverage(Scene? scene) =>
        Groups(scene).Any(group => group.Volume is { ProbeCount: > 0 });
}
