using System.Numerics;
using Overcore.Components;
using Overcore.Core;

namespace Overcore.Rendering.Lighting;

/// <summary>One group's bake: where its asset went and how many probes it holds.</summary>
public sealed record SceneLightProbeBakeEntry(GameObject GameObject, LightProbeGroup Group, string AssetPath, int ProbeCount);

/// <summary>The result of a probe bake: one entry per group, with the total the log line reports.</summary>
public sealed record SceneLightProbeBakeResult(IReadOnlyList<SceneLightProbeBakeEntry> Groups)
{
    /// <summary>How many probes were baked across every group.</summary>
    public int ProbeCount => Groups.Sum(entry => entry.ProbeCount);

    /// <summary>How many clouds were written.</summary>
    public int GroupCount => Groups.Count;
}

/// <summary>
/// Extracts a scene's probe groups, meshes and lights and bakes every group's cloud — either into the scene
/// (<see cref="BakeInMemory"/>, which is what a project that builds its world in code needs) or into
/// <c>.lightprobes</c> assets beside it (<see cref="BakeAndSave"/>, the editor's **File → Bake Light Probes**).
/// </summary>
/// <remarks>
/// <para>
/// The extraction deliberately mirrors <see cref="SceneLightmapBaker"/>'s: same renderer filter, same
/// <see cref="LightmapBakeMesh"/> shape, same albedo rule (material base colour times vertex colour). The
/// difference is what is left out. The lightmap bake takes only lights with <c>ContributeToLightmap</c> set,
/// because a lightmap stores direct light and mixing a realtime light into it would double-count; a probe
/// stores <em>indirect</em> light, which is a property of the geometry and the light together, so every
/// enabled light contributes its bounce — including realtime-only lamps.
/// </para>
/// <para>
/// The ambient term a probe treats as "the sky" is the scene's own: the first enabled directional light's
/// <c>Color × Intensity × AmbientStrength</c>, exactly the quantity the fragment shaders add as ambient. That
/// is what makes probe lighting a replacement rather than an addition — a fragment lit entirely by probes
/// receives the same fill a flat ambient term gave it, now with a direction.
/// </para>
/// </remarks>
public static class SceneLightProbeBaker
{
    /// <summary>The folder bakes write to, relative to the project root.</summary>
    public const string AssetFolder = "Assets/LightProbes";

    /// <summary>
    /// Bakes every enabled probe group in <paramref name="scene"/> and attaches each cloud to its component,
    /// writing nothing. This is the path for a project whose world is built in code — the Lootopia template's
    /// island exists only once the scene has started, so there is no edit-time scene for a file bake to see.
    /// </summary>
    /// <exception cref="InvalidOperationException">The scene has no enabled group with at least one probe.</exception>
    public static SceneLightProbeBakeResult BakeInMemory(Scene scene, LightProbeBakeSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);

        LightProbeBakeSettings bakeSettings = settings ?? new LightProbeBakeSettings();
        bakeSettings.Validate();

        List<(GameObject GameObject, LightProbeGroup Group)> groups = [];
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
                    groups.Add((gameObject, group));
                }
            }
        }

        if (groups.Count == 0)
        {
            throw new InvalidOperationException("No active LightProbeGroup in the scene has any probes. Add a probe grid before baking.");
        }

        LightmapBakeMesh[] meshes = CollectMeshes(scene);
        BakedLight[] lights = CollectLights(scene);
        if (bakeSettings.UseSceneAmbient)
        {
            bakeSettings = bakeSettings with { AmbientColor = SceneAmbient(scene) ?? bakeSettings.AmbientColor };
        }

        List<SceneLightProbeBakeEntry> entries = new(groups.Count);
        foreach ((GameObject gameObject, LightProbeGroup group) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Matrix4x4 model = gameObject.Transform.GetModelMatrix();
            Vector3[] worldPositions = new Vector3[group.ProbeCount];
            for (int i = 0; i < worldPositions.Length; i++)
            {
                worldPositions[i] = Vector3.Transform(group.Probes[i], model);
            }

            IReadOnlyList<SphericalHarmonicsL2> fields =
                LightProbeBaker.Bake(worldPositions, meshes, lights, bakeSettings, cancellationToken);
            LightProbeVolume volume = LightProbeVolume.Build(worldPositions, fields);

            group.SetBakedVolume(volume);
            entries.Add(new SceneLightProbeBakeEntry(gameObject, group, string.Empty, volume.ProbeCount));
        }

        return new SceneLightProbeBakeResult(entries);
    }

    /// <summary>
    /// Bakes every enabled probe group in <paramref name="scene"/> and writes one <c>.lightprobes</c> asset per
    /// group, naming it from the group's component so a rebake overwrites rather than accumulating.
    /// </summary>
    /// <exception cref="InvalidOperationException">The scene has no enabled group with at least one probe.</exception>
    public static SceneLightProbeBakeResult BakeAndSave(Scene scene, string projectRoot,
        LightProbeBakeSettings? settings = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);

        SceneLightProbeBakeResult baked = BakeInMemory(scene, settings, cancellationToken);
        string root = Path.GetFullPath(projectRoot);
        string assetDirectory = Path.Combine(root, AssetFolder);
        Directory.CreateDirectory(assetDirectory);

        List<SceneLightProbeBakeEntry> saved = new(baked.Groups.Count);
        foreach (SceneLightProbeBakeEntry entry in baked.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Group.Volume is not { } volume)
            {
                continue;
            }

            string fileName = $"{entry.GameObject.Id:N}.lightprobes";
            string absolutePath = Path.Combine(assetDirectory, fileName);
            string relativePath = Path.GetRelativePath(root, absolutePath).Replace('\\', '/');
            LightProbeAsset.Save(absolutePath, volume);

            entry.Group.BakedProbes = relativePath;
            saved.Add(entry with { AssetPath = relativePath });
        }

        scene.IsDirty = true;
        return new SceneLightProbeBakeResult(saved);
    }

    /// <summary>
    /// The scene's opaque geometry as bake triangles: what occludes a probe and what bounces light into it.
    /// Transparent renderers are skipped — a window should not cast the shadow of a wall — and so is anything
    /// with no indices to trace.
    /// </summary>
    private static LightmapBakeMesh[] CollectMeshes(Scene scene)
    {
        List<LightmapBakeMesh> meshes = [];
        foreach (GameObject gameObject in scene.GameObjects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (MeshRenderer renderer in gameObject.GetComponents<MeshRenderer>())
            {
                if (!renderer.Enabled || renderer.Mesh.Indices.Length < 3)
                {
                    continue;
                }

                // A renderer with no material yet is opaque as far as the bake is concerned: the static baker
                // makes the same assumption, and a null material must not take the whole bake down.
                bool transparent = renderer.Mesh.Submeshes.Any(submesh =>
                    renderer.GetMaterial(submesh.MaterialIndex) is { AlphaMode: MaterialAlphaMode.Blend });
                if (transparent)
                {
                    continue;
                }

                meshes.Add(new LightmapBakeMesh(gameObject.Name, renderer.Mesh.Vertices, renderer.Mesh.Indices,
                    gameObject.Transform.GetModelMatrix(), gameObject.Layer,
                    SceneLightmapBaker.BuildAlbedoByIndex(renderer.Mesh, renderer)));
            }
        }

        return [.. meshes];
    }

    /// <summary>Every enabled light that can send light into the scene, whatever it does for the lightmap.</summary>
    private static BakedLight[] CollectLights(Scene scene)
    {
        List<BakedLight> lights = [];
        foreach (GameObject gameObject in scene.GameObjects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Light light in gameObject.GetComponents<Light>())
            {
                if (!light.Enabled || light.Type is not (LightType.Directional or LightType.Point or LightType.Spot))
                {
                    continue;
                }

                lights.Add(new BakedLight(
                    light.Type switch
                    {
                        LightType.Directional => LightmapLightType.Directional,
                        LightType.Point => LightmapLightType.Point,
                        _ => LightmapLightType.Spot
                    },
                    gameObject.Transform.WorldPosition,
                    gameObject.Transform.Forward,
                    light.Color,
                    light.Intensity,
                    light.Range,
                    light.CullingMask.Value,
                    light.InnerConeAngle,
                    light.OuterConeAngle));
            }
        }

        return [.. lights];
    }

    /// <summary>
    /// The ambient radiance the scene's shaders add — the first enabled directional light's
    /// <c>Color × Intensity × AmbientStrength</c> — or null when the scene has no directional light and the
    /// settings' own value stands.
    /// </summary>
    private static Vector3? SceneAmbient(Scene scene)
    {
        foreach (GameObject gameObject in scene.GameObjects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Light light in gameObject.GetComponents<Light>())
            {
                if (light.Enabled && light.Type == LightType.Directional && light.Intensity > 0f)
                {
                    return light.Color * (light.Intensity * light.AmbientStrength);
                }
            }
        }

        return null;
    }
}
