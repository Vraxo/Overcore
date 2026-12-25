using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using System.Numerics;
using System.Security.Cryptography;

namespace Overcore.Rendering;

public sealed record SceneLightmapBakeEntry(GameObject GameObject, string TexturePath,
    int CoveredTexels, int OverlappedTexels, bool GeneratedUv);

public sealed record SceneLightmapBakeResult(IReadOnlyList<SceneLightmapBakeEntry> Entries)
{
    public int OverlapWarnings => Entries.Count(entry => entry.OverlappedTexels > 0);
    public int GeneratedUvLayouts => Entries.Count(entry => entry.GeneratedUv);
}

/// <summary>
/// Extracts marked static renderers and supported lights from a scene and bakes them — into <c>.lightmap</c> PNG
/// assets beside the project (<see cref="BakeAndSave"/>, the editor's bake) or into the renderers themselves
/// (<see cref="BakeInMemory"/>, for a world built in code that has no asset to name).
/// </summary>
public static class SceneLightmapBaker
{
    private sealed record BakeTarget(GameObject GameObject, MeshRenderer Renderer, Mesh BakeMesh,
        Vector2[]? GeneratedUv, string EncodedUv);

    /// <summary>
    /// Bakes every enabled <see cref="MeshRenderer.LightmapStatic"/> renderer in <paramref name="scene"/> and attaches
    /// the result to the renderer as encoded PNG bytes, writing nothing.
    /// </summary>
    /// <remarks>
    /// The path for a world that is built in code — the Lootopia template's island only exists once it has been
    /// built, so there is no edit-time scene for the editor's bake to see, and no project root to write into. With
    /// <see cref="MeshRenderer.LightmapRealtime"/> set, the baked ambient and the realtime sun meet without
    /// double-counting: the shader skips the ambient term a lightmap replaces and keeps the direct one.
    /// </remarks>
    /// <exception cref="InvalidOperationException">No static renderer, a transparent one, or an empty chart.</exception>
    public static SceneLightmapBakeResult BakeInMemory(Scene scene, LightmapBakeSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        LightmapBakeSettings bakeSettings = settings ?? new LightmapBakeSettings();
        bakeSettings.Validate();

        (GameObject GameObject, MeshRenderer Renderer)[] renderers = StaticRenderers(scene);
        (BakeTarget[] targets, IReadOnlyList<BakedLightmap> baked) =
            BakeTargets(scene, renderers, bakeSettings, cancellationToken);

        List<SceneLightmapBakeEntry> entries = new(renderers.Length);
        for (int index = 0; index < renderers.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BakedLightmap map = baked[index];
            RequireCharts(renderers[index].GameObject, map);

            // Bound as bytes rather than as a file: the renderer's texture path accepts either, and prefers bytes,
            // so a code-built world needs no project root and leaves no asset behind.
            BakeTarget target = targets[index];
            target.Renderer.LightmapTextureData = map.EncodePng();
            if (target.GeneratedUv is { } uv)
            {
                target.Renderer.LightmapUvData = target.EncodedUv;
                target.Renderer.Mesh = LightmapUvLayout.Expand(target.Renderer.Mesh, uv);
            }

            entries.Add(new SceneLightmapBakeEntry(renderers[index].GameObject, string.Empty,
                map.CoveredTexels, map.OverlappedTexels, target.GeneratedUv is not null));
        }

        scene.IsDirty = true;
        return new SceneLightmapBakeResult(entries);
    }

    public static SceneLightmapBakeResult BakeAndSave(Scene scene, string projectRoot,
        LightmapBakeSettings? settings = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        LightmapBakeSettings bakeSettings = settings ?? new LightmapBakeSettings();
        bakeSettings.Validate();
        string root = Path.GetFullPath(projectRoot);

        (GameObject GameObject, MeshRenderer Renderer)[] renderers = StaticRenderers(scene);
        (BakeTarget[] targets, IReadOnlyList<BakedLightmap> baked) =
            BakeTargets(scene, renderers, bakeSettings, cancellationToken);
        string assetDirectory = Path.Combine(root, "Assets", "Lightmaps");
        Directory.CreateDirectory(assetDirectory);
        var pending = new List<(MeshRenderer Renderer, string AbsolutePath, string RelativePath, byte[] Png, BakeTarget Target)>();
        for (int index = 0; index < renderers.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BakedLightmap map = baked[index];
            RequireCharts(renderers[index].GameObject, map);
            byte[] png = map.EncodePng();
            string hash = Convert.ToHexString(SHA256.HashData(png).AsSpan(0, 6)).ToLowerInvariant();
            string fileName = $"{renderers[index].GameObject.Id:N}_{hash}.png";
            string absolutePath = Path.Combine(assetDirectory, fileName);
            string relativePath = Path.GetRelativePath(root, absolutePath).Replace('\\', '/');
            pending.Add((renderers[index].Renderer, absolutePath, relativePath, png, targets[index]));
        }

        // Write all new assets before changing scene bindings. Content-hashed names leave prior bake assets intact and
        // bypass the runtime texture cache when the scene is rebaked during an editor session.
        var createdFiles = new List<string>(pending.Count);
        try
        {
            foreach (var item in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(item.AbsolutePath))
                    continue;
                string temporary = item.AbsolutePath + ".tmp";
                File.WriteAllBytes(temporary, item.Png);
                File.Move(temporary, item.AbsolutePath);
                createdFiles.Add(item.AbsolutePath);
            }
        }
        catch
        {
            foreach (var item in pending)
            {
                string temporary = item.AbsolutePath + ".tmp";
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            foreach (string path in createdFiles)
                if (File.Exists(path)) File.Delete(path);
            throw;
        }

        for (int i = 0; i < pending.Count; i++)
        {
            BakeTarget target = pending[i].Target;
            if (target.GeneratedUv is { } uv)
            {
                pending[i].Renderer.LightmapUvData = target.EncodedUv;
                pending[i].Renderer.Mesh = LightmapUvLayout.Expand(pending[i].Renderer.Mesh, uv);
            }
            pending[i].Renderer.LightmapTextureName = pending[i].RelativePath;
        }
        scene.IsDirty = true;
        return new SceneLightmapBakeResult(pending.Select((item, index) => new SceneLightmapBakeEntry(
            renderers[index].GameObject, item.RelativePath, baked[index].CoveredTexels,
            baked[index].OverlappedTexels, item.Target.GeneratedUv is not null)).ToArray());
    }

    /// <summary>
    /// The scene's enabled, active renderers marked <see cref="MeshRenderer.LightmapStatic"/>, with a skinned mesh's
    /// dynamic geometry excluded. Refuses a transparent one: it has no place in a baked pass.
    /// </summary>
    private static (GameObject GameObject, MeshRenderer Renderer)[] StaticRenderers(Scene scene)
    {
        var renderers = scene.GameObjects
            .Where(go => go.ActiveInHierarchy)
            .Select(go => (GameObject: go, Renderer: go.GetComponent<MeshRenderer>()))
            .Where(item => item.Renderer is { Enabled: true, LightmapStatic: true } &&
                           item.GameObject.GetComponent<SkinnedMesh>() is null)
            .Select(item => (item.GameObject, Renderer: item.Renderer!))
            .ToArray();
        if (renderers.Length == 0)
        {
            throw new InvalidOperationException("No enabled, active MeshRenderers are marked Lightmap Static.");
        }

        foreach (var item in renderers)
        {
            if (item.Renderer.Mesh.Submeshes.Any(submesh =>
                    item.Renderer.GetMaterial(submesh.MaterialIndex).AlphaMode == MaterialAlphaMode.Blend))
            {
                throw new InvalidOperationException(
                    $"'{item.GameObject.Name}' has a transparent material and cannot contribute to this lightmap pass.");
            }
        }

        return renderers;
    }

    /// <summary>
    /// Prepares each target's charts, gathers the scene's bake-contributing lights and runs the bake — the half both
    /// entry points share, so a runtime bake and a file bake see the same world.
    /// </summary>
    private static (BakeTarget[] Targets, IReadOnlyList<BakedLightmap> Baked) BakeTargets(
        Scene scene,
        (GameObject GameObject, MeshRenderer Renderer)[] renderers,
        LightmapBakeSettings settings,
        CancellationToken cancellationToken)
    {
        BakeTarget[] targets = renderers.Select(item => PrepareTarget(item.GameObject, item.Renderer, settings)).ToArray();
        LightmapBakeMesh[] meshes = targets.Select(target => new LightmapBakeMesh(
            target.GameObject.Name, target.BakeMesh.Vertices, target.BakeMesh.Indices,
            target.GameObject.Transform.GetModelMatrix(), target.GameObject.Layer,
            BuildAlbedoByIndex(target.BakeMesh, target.Renderer))).ToArray();
        BakedLight[] lights = scene.GameObjects
            .Where(go => go.ActiveInHierarchy)
            .SelectMany(go => go.GetComponents<Light>().Where(light => light.Enabled && light.ContributeToLightmap)
                .Select(light => (GameObject: go, Light: light)))
            .Where(item => item.Light.Type is LightType.Directional or LightType.Point or LightType.Spot)
            .Select(item => new BakedLight(
                item.Light.Type switch
                {
                    LightType.Directional => LightmapLightType.Directional,
                    LightType.Point => LightmapLightType.Point,
                    _ => LightmapLightType.Spot
                },
                item.GameObject.Transform.WorldPosition,
                item.GameObject.Transform.Forward,
                item.Light.Color,
                item.Light.Intensity,
                item.Light.Range,
                item.Light.CullingMask.Value,
                item.Light.InnerConeAngle,
                item.Light.OuterConeAngle))
            .ToArray();

        return (targets, LightmapBaker.Bake(meshes, lights, settings, cancellationToken));
    }

    /// <summary>Refuses a renderer whose charts covered no texel: a bake that silently skipped it would look lit.</summary>
    private static void RequireCharts(GameObject gameObject, BakedLightmap map)
    {
        if (map.CoveredTexels == 0)
        {
            throw new InvalidOperationException(
                $"'{gameObject.Name}' has no rasterized UV1 charts. Increase the resolution or check its mesh triangles.");
        }
    }

    /// <summary>
    /// One albedo per index: the vertex colour times the material's base-colour factor. Shared with
    /// <see cref="Lighting.SceneLightProbeBaker"/> so a probe bounces exactly the colour a texel bakes.
    /// </summary>
    internal static Vector3[] BuildAlbedoByIndex(Mesh mesh, MeshRenderer renderer)
    {
        var albedo = new Vector3[mesh.Indices.Length];
        foreach (MeshSubmesh submesh in mesh.Submeshes)
        {
            Material material = renderer.GetMaterial(submesh.MaterialIndex);
            Vector3 factor = new(material.BaseColorFactor.X, material.BaseColorFactor.Y, material.BaseColorFactor.Z);
            int end = Math.Min(mesh.Indices.Length, submesh.IndexStart + submesh.IndexCount);
            for (int i = Math.Max(0, submesh.IndexStart); i < end; i++)
            {
                Vertex vertex = mesh.Vertices[(int)mesh.Indices[i]];
                albedo[i] = new Vector3(vertex.Color.R, vertex.Color.G, vertex.Color.B) * factor;
            }
        }
        return albedo;
    }

    private static BakeTarget PrepareTarget(GameObject gameObject, MeshRenderer renderer, LightmapBakeSettings settings)
    {
        Mesh source = renderer.Mesh;
        if (string.IsNullOrWhiteSpace(renderer.LightmapUvData) && HasUsableUv1(source))
            return new BakeTarget(gameObject, renderer, source, null, string.Empty);

        if (!string.IsNullOrWhiteSpace(renderer.LightmapUvData) &&
            LightmapUvLayout.TryDecode(renderer.LightmapUvData, source.Indices.Length, out _))
            return new BakeTarget(gameObject, renderer, source, null, renderer.LightmapUvData);

        // A chart unwrap first: one chart over hundreds of triangles is the difference between shading and
        // harlequin on a curved surface. The per-triangle fallback below stays for meshes the unwrap cannot pack —
        // a cell per triangle is at least correct, and it is what every mesh got before this existed.
        if (LightmapChartUnwrap.TryUnwrap(source, settings.Resolution, settings.Padding, out Vector2[] charts,
            out LightmapUnwrapReport unwrap))
        {
            Logger.Info($"[Lightmap] '{gameObject.Name}' unwrapped: {unwrap.Charts} chart(s), " +
                $"{unwrap.CylindricalCharts} unrolled, worst edge x{unwrap.MaxStretch:0.00} / " +
                $"x{unwrap.MaxCompression:0.00}.");
            string unwrapped = LightmapUvLayout.Encode(charts);
            Mesh unwrappedMesh = LightmapUvLayout.Expand(source, charts);
            return new BakeTarget(gameObject, renderer, unwrappedMesh, charts, unwrapped);
        }

        Logger.Warning($"[Lightmap] '{gameObject.Name}' could not be unwrapped; falling back to a chart per triangle.");
        Vector2[] generated = GenerateTriangleCharts(source, settings.Resolution, settings.Padding);
        string encoded = LightmapUvLayout.Encode(generated);
        Mesh expanded = LightmapUvLayout.Expand(source, generated);
        return new BakeTarget(gameObject, renderer, expanded, generated, encoded);
    }

    private static bool HasUsableUv1(Mesh mesh)
    {
        if (mesh.Indices.Length == 0)
            return false;
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            Vector2 a = mesh.Vertices[(int)mesh.Indices[i]].TexCoord1;
            Vector2 b = mesh.Vertices[(int)mesh.Indices[i + 1]].TexCoord1;
            Vector2 c = mesh.Vertices[(int)mesh.Indices[i + 2]].TexCoord1;
            float area = MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
            if (!IsAtlasUv(a) || !IsAtlasUv(b) || !IsAtlasUv(c) || area < 1e-8f)
                return false;
        }
        return true;
    }

    /// <summary>Simple non-overlapping per-triangle charts for meshes without a usable UV1 channel.</summary>
    private static Vector2[] GenerateTriangleCharts(Mesh mesh, int resolution, int padding)
    {
        if (mesh.Indices.Length % 3 != 0)
            throw new InvalidDataException("Mesh index buffer is not a triangle list.");
        int triangles = mesh.Indices.Length / 3;
        if (triangles == 0)
            return [];
        int columns = (int)Math.Ceiling(Math.Sqrt(triangles));
        int rows = (triangles + columns - 1) / columns;
        float gutter = (padding + 1f) / resolution;
        float cellWidth = 1f / columns;
        float cellHeight = 1f / rows;
        if (cellWidth <= gutter * 2f || cellHeight <= gutter * 2f)
            throw new InvalidOperationException($"Lightmap resolution {resolution} is too small for {triangles} triangle charts. Increase resolution or simplify the static mesh.");

        Vector2[] coordinates = new Vector2[mesh.Indices.Length];
        for (int triangle = 0; triangle < triangles; triangle++)
        {
            int column = triangle % columns;
            int row = triangle / columns;
            float u0 = column * cellWidth + gutter;
            float u1 = (column + 1) * cellWidth - gutter;
            float v0 = row * cellHeight + gutter;
            float v1 = (row + 1) * cellHeight - gutter;
            int first = triangle * 3;
            coordinates[first] = new Vector2(u0, v0);
            coordinates[first + 1] = new Vector2(u1, v0);
            coordinates[first + 2] = new Vector2(u0, v1);
        }
        return coordinates;
    }

    private static bool IsAtlasUv(Vector2 uv) => float.IsFinite(uv.X) && float.IsFinite(uv.Y) &&
        uv.X >= 0f && uv.X <= 1f && uv.Y >= 0f && uv.Y <= 1f;
}
