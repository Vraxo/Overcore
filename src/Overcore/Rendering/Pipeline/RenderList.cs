using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Overcore.Rendering.Pipeline;

/// <summary>
/// One instance's GPU data: the model matrix as four columns, plus the tint/state lane.
/// </summary>
/// <remarks>
/// The columns are the *rows* of the <see cref="Matrix4x4"/> the caller holds, because the engine's matrices are
/// row-vector (<c>v * M</c>) and the shaders multiply a column vector by the transpose. A instance uploaded this
/// way therefore transforms a vertex exactly as the non-instanced <c>model</c> uniform does — the packing is the
/// same transposition the uniform uploads rely on, made explicit so tests can pin it without a GPU.
/// <para>
/// The tint lane multiplies the vertex colour in the instanced stages. Increment 1 of
/// <c>docs/render-pipeline.md</c> fills it with one for every instance; it exists so per-instance state (a build
/// piece's damage, a foliage instance's phase) has a home that does not require a material clone per object.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct InstanceData(
    Vector4 Column0,
    Vector4 Column1,
    Vector4 Column2,
    Vector4 Column3,
    Vector4 Tint)
{
    /// <summary>Bytes per instance in a vertex buffer at locations 7–11 (OpenGL) / the second layout (Veldrid).</summary>
    public const int SizeInBytes = 5 * 4 * sizeof(float);

    /// <summary>The instance data for one model matrix, tinted white.</summary>
    public static InstanceData FromMatrix(Matrix4x4 model) => FromMatrix(model, Vector4.One);

    /// <summary>The instance data for one model matrix and tint.</summary>
    public static InstanceData FromMatrix(Matrix4x4 model, Vector4 tint) => new(
        new Vector4(model.M11, model.M12, model.M13, model.M14),
        new Vector4(model.M21, model.M22, model.M23, model.M24),
        new Vector4(model.M31, model.M32, model.M33, model.M34),
        new Vector4(model.M41, model.M42, model.M43, model.M44),
        tint);
}

/// <summary>
/// One submitted occurrence of a submesh: an object, its renderer, and where the submesh's centre sits in the
/// world and in view depth. The model matrix is the object's, read once by the builder.
/// </summary>
/// <param name="GameObject">The object being drawn.</param>
/// <param name="Renderer">Its mesh renderer.</param>
/// <param name="Model">The object's model matrix.</param>
/// <param name="WorldCenter">The submesh bounds centre in world space — what probe resolution and depth sorting read.</param>
/// <param name="ViewDepth">Distance along the culler's forward axis from the eye: the opaque front-to-back sort key.</param>
/// <param name="Tint">The instance tint/state lane; white until a system writes per-instance state.</param>
/// <param name="LodLevel">The authored LOD level index when a <see cref="LODGroup"/> selected this instance
/// (docs/render-pipeline.md §4.7); -1 for an ordinary renderer the list submitted directly. The naming is the
/// point (§6): a profiler can say why this draw is the coarse mesh without re-deriving screen heights.</param>
/// <param name="ScreenHeight">The relative screen height (projected ÷ screen) the LOD selection read; +∞ when the
/// frame had no camera and level 0 was chosen by default. 0 for non-LOD instances.</param>
public readonly record struct RenderInstance(
    GameObject GameObject,
    MeshRenderer Renderer,
    Matrix4x4 Model,
    Vector3 WorldCenter,
    float ViewDepth,
    Vector4 Tint,
    int LodLevel = -1,
    float ScreenHeight = 0f)
{
    /// <summary>An instance with a white tint.</summary>
    public RenderInstance(GameObject gameObject, MeshRenderer renderer, Matrix4x4 model, Vector3 worldCenter, float viewDepth)
        : this(gameObject, renderer, model, worldCenter, viewDepth, Vector4.One)
    {
    }
}

/// <summary>
/// One shadow-depth submission (§4.8): an object, its caster renderer, and the model matrix read once by the
/// builder — the same triple a colour <see cref="RenderInstance"/> carries, minus the submesh (the depth pass
/// walks the renderer's own submeshes, skipping blended slots as it always has).
/// </summary>
/// <param name="GameObject">The object casting.</param>
/// <param name="Renderer">Its mesh renderer.</param>
/// <param name="Model">The object's model matrix.</param>
/// <param name="LodLevel">The authored LOD level index when a <see cref="LODGroup"/> selected this caster
/// (docs/render-pipeline.md §4.7); -1 for an ordinary renderer. Named for the same reason the colour list's is:
/// a profiler can say why the shadow is the coarse mesh without re-deriving screen heights.</param>
/// <param name="ScreenHeight">The relative screen height the caster selection read; +∞ when the culler has no
/// camera and level 0 was chosen by default. 0 for non-LOD casters.</param>
public readonly record struct ShadowCasterInstance(
    GameObject GameObject,
    MeshRenderer Renderer,
    Matrix4x4 Model,
    int LodLevel = -1,
    float ScreenHeight = 0f);

/// <summary>
/// A group of instances one backend draw can submit: the same mesh submesh under the same material and shading
/// flags. A run of one draws exactly as it did before the render list existed; a run of more than one is drawn
/// with a single instanced call, so the run count is the draw-call count for the opaque static pass.
/// </summary>
public sealed class RenderRun
{
    internal RenderRun(Mesh mesh, MeshSubmesh submesh, Material material, bool doubleSided, bool receiveShadows, bool instancingEligible)
    {
        Mesh = mesh;
        Submesh = submesh;
        Material = material;
        DoubleSided = doubleSided;
        ReceiveShadows = receiveShadows;
        InstancingEligible = instancingEligible;
        Instances = new List<RenderInstance>();
    }

    /// <summary>The mesh whose index range every instance draws.</summary>
    public Mesh Mesh { get; }

    /// <summary>The submesh (index range and material slot) every instance draws.</summary>
    public MeshSubmesh Submesh { get; }

    /// <summary>The material every instance draws with — the resolved slot material, shared by reference.</summary>
    public Material Material { get; }

    /// <summary>Whether the material disables face culling. Part of the grouping key, because one draw has one cull state.</summary>
    public bool DoubleSided { get; }

    /// <summary>Whether instances receive shadows. Part of the grouping key, because it is one uniform per draw.</summary>
    public bool ReceiveShadows { get; }

    /// <summary>
    /// Whether these instances *may* share an instanced draw. False for instances the first pipeline increment
    /// draws individually — a custom-shader material, a morphing mesh, a lightmapped renderer, or a scene with a
    /// reflection probe — each still grouped by the same key, so eligibility never changes what is drawn, only
    /// how many calls it costs. See <c>docs/render-pipeline.md</c> §4.2.
    /// </summary>
    public bool InstancingEligible { get; }

    /// <summary>The instances in this run, front-to-back within an instanced run.</summary>
    public List<RenderInstance> Instances { get; }

    /// <summary>Whether this run submits as one instanced draw instead of one draw per instance.</summary>
    public bool IsInstanced => InstancingEligible && Instances.Count > 1;

    /// <summary>The first instance — the renderer whose backend data a shared draw starts from.</summary>
    public RenderInstance First => Instances[0];
}

/// <summary>
/// One script-submitted instance (<see cref="Overcore.Core.Graphics.DrawMeshInstanced"/>, §8 increment 6):
/// a mesh, the material to draw it with, and where it sits — no scene object owns it.
/// </summary>
/// <param name="Mesh">The mesh to draw (its first submesh's index range; see <see cref="ScriptRun"/>).</param>
/// <param name="Material">The opaque material every submesh-0 instance draws with.</param>
/// <param name="Model">The instance's world matrix.</param>
/// <param name="Tint">The instance tint/state lane; white unless the caller supplied colours.</param>
public readonly record struct ScriptInstance(Mesh Mesh, Material Material, Matrix4x4 Model, Vector4 Tint);

/// <summary>
/// Script instances sharing one instanced draw: same mesh and material, submitted in call order.
/// Always drawn instanced (that is the API's whole point — the §8 grass-tufts gate), submesh 0 only:
/// a multi-submesh mesh that needs per-submesh materials belongs on a scene object, not in a script call.
/// </summary>
public sealed class ScriptRun
{
    internal ScriptRun(Mesh mesh, Material material)
    {
        Mesh = mesh;
        Material = material;
        Instances = [];
    }

    /// <summary>The mesh every instance draws.</summary>
    public Mesh Mesh { get; }

    /// <summary>The material every instance draws with.</summary>
    public Material Material { get; }

    /// <summary>The instances, in submission order (no depth sort: the caller owns placement).</summary>
    public List<ScriptInstance> Instances { get; }
}

/// <summary>
/// One frame's opaque static submission, decided once for both backends: which submeshes of which objects are
/// drawn, grouped so repeated draws share one call, sorted front-to-back within a group.
/// </summary>
/// <remarks>
/// <para>
/// This is increment 1 of <c>docs/render-pipeline.md</c>. It covers the pass both backends used to walk on their
/// own — opaque (and cutout) *static* geometry, meaning a <see cref="MeshRenderer"/> on an object with no
/// skeleton. Skinned and transparent passes keep their existing walks; shadow passes consume
/// <see cref="BuildShadowCasters"/> (§4.8), the same builder's caster subset. The builder's exclusions below
/// are exactly the filters those walks applied, collected in one place so the two backends cannot drift apart
/// on what the opaque static pass contains.
/// </para>
/// <para>
/// Building the list is pure arithmetic over transforms, bounds and material identity — no GPU, no resources — so
/// grouping, sorting and eligibility are pinned by unit tests. What a backend does with a run (bind, upload,
/// draw) is the part no test here proves; that boundary is the same one <c>docs/culling.md</c> §7 draws.
/// </para>
/// <para>
/// Runs appear in first-appearance order, so the list is deterministic for a given scene order; instances inside
/// an eligible run are sorted by view depth ascending (nearest first, the opaque early-z order both backends'
/// depth test rewards). Ineligible instances each get their own run at their encounter position and never merge,
/// whatever they share.
/// </para>
/// </remarks>
public sealed class RenderList
{
    private readonly List<RenderRun> _runs = [];
    private readonly List<ScriptRun> _scriptRuns = [];

    private RenderList()
    {
    }

    /// <summary>The runs to submit, in submission order.</summary>
    public IReadOnlyList<RenderRun> Runs => _runs;

    /// <summary>The script-submitted runs (§8 increment 6), in submission order.</summary>
    public IReadOnlyList<ScriptRun> ScriptRuns => _scriptRuns;

    /// <summary>Every submitted instance across all runs.</summary>
    public int TotalInstances { get; private set; }

    /// <summary>Runs submitted as one instanced draw.</summary>
    public int InstancedRunCount { get; private set; }

    /// <summary>Instances submitted one draw at a time (single-instance runs and ineligible runs).</summary>
    public int IndividualInstanceCount { get; private set; }

    /// <summary>Draw calls the opaque static pass will issue: one per run, instanced or not, script runs
    /// (§8 increment 6) included.</summary>
    public int DrawCallCount => _runs.Count + _scriptRuns.Count;

    /// <summary>Draw calls saved against drawing every instance separately — <see cref="DrawCallCount"/> against <see cref="TotalInstances"/>.</summary>
    public int DrawCallsSaved => TotalInstances - DrawCallCount;

    /// <summary>
    /// Builds the opaque static list for one frame: objects the colour pass draws statically, per visible
    /// submesh, grouped by (mesh, submesh, material, double-sided, receive-shadows). An enabled
    /// <see cref="LODGroup"/> claims its level renderers and submits exactly one level, picked by screen height
    /// (§4.7); claimed renderers never submit on their own.
    /// </summary>
    /// <param name="objects">The frame's objects, in scene order. Materialised by the caller, as both renderers already do.</param>
    /// <param name="culler">The frame's culling policy — whole-mesh and per-submesh tests, plus the eye and forward axis the depth sort reads.</param>
    /// <param name="scriptInstances">This frame's script-submitted instances (§8 increment 6), grouped into
    /// <see cref="ScriptRuns"/> by (mesh, material) in first-seen order. Null (the default) submits none.</param>
    /// <param name="occlusion">This camera's CPU occlusion grid (§4.7, increment 7), or null (the default)
    /// to submit everything frustum-culling kept. When supplied, opaque submissions are collected, stamped
    /// into the grid, and only unoccluded candidates submit; script instances are never occluded.</param>
    public static RenderList BuildOpaqueStatic(
        IReadOnlyList<GameObject> objects,
        ViewCuller culler,
        IReadOnlyList<ScriptInstance>? scriptInstances = null,
        OcclusionGrid? occlusion = null)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(culler);

        var list = new RenderList();
        var groups = new Dictionary<GroupKey, RenderRun>();

        // A local reflection probe resolves per submesh centre, which one instanced draw cannot vary per
        // instance in this increment — so its presence anywhere in the frame makes every instance ineligible
        // (still drawn, still grouped for ordering, just never merged into an instanced call). The check reads
        // the probe's authored cubemap as well as its cached environment, because the cache is filled lazily by
        // whichever backend resolves first.
        bool probesPresent = objects.Any(static gameObject =>
            gameObject.ActiveInHierarchy
            && gameObject.GetComponents<ReflectionProbe>().Any(probe =>
                probe.Enabled && (probe.Environment is not null || !string.IsNullOrWhiteSpace(probe.Cubemap))));

        // Occlusion collection (§4.7, increment 7): with a grid supplied, submissions are gathered here
        // (filters and whole-mesh cull already passed), stamped into the grid together, and only the
        // unoccluded ones reach SubmitCollected below — an occluder must be stamped before the objects
        // behind it are judged, which scene order cannot promise. Without a grid this stays null and
        // submission is exactly as before. A candidate with no opaque submesh never reaches the list, so
        // it must not stamp either: transparent geometry occludes nothing.
        List<(GameObject Go, MeshRenderer Renderer, int LodLevel, float ScreenHeight, Matrix4x4 Model, BoundingBox WorldBounds)>? pending = occlusion is null
            ? null
            : [];

        // One renderer's submission, shared by the ordinary path and the LOD-selected path below: the colour-pass
        // filters both backends applied (a ShadowsOnly caster draws in the depth pass alone; a skeleton draws
        // through the skinning stage; the sky occludes nothing), then grouping and instancing eligibility.
        void SubmitObject(GameObject go, MeshRenderer renderer, int lodLevel, float screenHeight)
        {
            if (!ShadowCasters.IsVisible(go)
                || go.GetComponent<SkinnedMesh>()?.Skeleton is not null
                || renderer.Mesh is null
                || !renderer.Enabled
                || !go.ActiveInHierarchy
                || go.GetComponent<Skybox>() is not null)
            {
                return;
            }

            Matrix4x4 model = go.Transform.GetModelMatrix();
            if (!culler.IsVisible(go, renderer.Mesh.AABB, model))
            {
                return;
            }

            if (pending is not null)
            {
                if (renderer.Mesh.Submeshes.Any(submesh => renderer.GetMaterial(submesh.MaterialIndex) is { AlphaMode: not MaterialAlphaMode.Blend }))
                {
                    (Vector3 min, Vector3 max) = Frustum.WorldBounds(renderer.Mesh.AABB, model);
                    pending.Add((Go: go, Renderer: renderer, LodLevel: lodLevel, ScreenHeight: screenHeight, Model: model, WorldBounds: new BoundingBox { Min = min, Max = max }));
                }

                return;
            }

            SubmitCollected(go, renderer, lodLevel, screenHeight, model);
        }

        void SubmitCollected(GameObject go, MeshRenderer renderer, int lodLevel, float screenHeight, Matrix4x4 model)
        {
            SkinnedMesh? skinnedMesh = go.GetComponent<SkinnedMesh>();
            foreach (MeshSubmesh submesh in renderer.Mesh.Submeshes)
            {
                Material? material = renderer.GetMaterial(submesh.MaterialIndex);
                if (material is null || material.AlphaMode == MaterialAlphaMode.Blend)
                {
                    continue;
                }

                SubmeshBounds bounds = renderer.Mesh.GetSubmeshBounds(submesh);
                if (!culler.IsSubmeshVisible(go, bounds.Center, bounds.Radius, model))
                {
                    continue;
                }

                Vector3 worldCenter = Vector3.Transform(bounds.Center, model);
                float viewDepth = Vector3.Dot(worldCenter - culler.Eye, culler.Forward);
                var instance = new RenderInstance(go, renderer, model, worldCenter, viewDepth, Vector4.One, lodLevel, screenHeight);

                // Instancing eligibility is per instance, and conservative on purpose (render-pipeline.md §4.2):
                // a custom shader compiles a different program per material *and* bends vertices in object space
                // the instanced stage does not reproduce yet; morphs mutate the shared vertex buffer per
                // renderer; a lightmap is a per-renderer texture; material opt-out is the author's escape hatch.
                bool eligible = !probesPresent
                    && material.EnableInstancing
                    && string.IsNullOrEmpty(material.ShaderName)
                    && string.IsNullOrEmpty(renderer.LightmapTextureName)
                    && renderer.LightmapTextureData is null
                    && renderer.Mesh.MorphTargets.Count == 0
                    && skinnedMesh is not { BlendShapeCount: > 0 };

                var key = new GroupKey(renderer.Mesh, submesh, material, material.DoubleSided, renderer.ReceiveShadows);
                if (!eligible)
                {
                    list._runs.Add(new RenderRun(renderer.Mesh, submesh, material, material.DoubleSided, renderer.ReceiveShadows, instancingEligible: false)
                    {
                        Instances = { instance }
                    });
                    continue;
                }

                if (!groups.TryGetValue(key, out RenderRun? run))
                {
                    run = new RenderRun(renderer.Mesh, submesh, material, material.DoubleSided, renderer.ReceiveShadows, instancingEligible: true);
                    groups.Add(key, run);
                    list._runs.Add(run);
                }

                run.Instances.Add(instance);
            }
        }

        // LOD claims (docs/render-pipeline.md §4.7): an enabled group's level renderers submit only through the
        // group — exactly one level per group per frame — never on their own. A disabled group claims nothing, so
        // its renderers submit as they did before LOD existed. The claim runs first because a level's object may
        // appear in scene order before its group object does.
        var lodGroups = new Dictionary<GameObject, LODGroup>(ReferenceEqualityComparer.Instance);
        var claimedByLod = new HashSet<MeshRenderer>(ReferenceEqualityComparer.Instance);
        foreach (GameObject candidate in objects)
        {
            if (candidate.GetComponent<LODGroup>() is { Enabled: true } lodGroup && candidate.ActiveInHierarchy)
            {
                lodGroups.Add(candidate, lodGroup);
                foreach (LODLevel level in lodGroup.Levels)
                {
                    claimedByLod.Add(level.Renderer);
                }
            }
        }

        foreach (GameObject gameObject in objects)
        {
            if (lodGroups.TryGetValue(gameObject, out LODGroup? lodGroup))
            {
                SubmitLodLevel(lodGroup);
            }

            // The group's own renderer submits here too when it is not itself a claimed level — a group on a
            // plain parent submits its selected level and nothing else; a group sharing its object with an
            // unclaimed renderer submits both, exactly as authored.
            if (gameObject.GetComponent<MeshRenderer>() is { } renderer && !claimedByLod.Contains(renderer))
            {
                SubmitObject(gameObject, renderer, lodLevel: -1, screenHeight: 0f);
            }
        }

        // A level the list may submit: the renderer's own filters, mirrored from SubmitObject so an invalid
        // level drops out of selection instead of being selected and then silently submitting nothing.
        bool IsValidLevelRenderer(MeshRenderer renderer) =>
            renderer.Mesh is not null
            && renderer.Enabled
            && renderer.GameObject.ActiveInHierarchy
            && ShadowCasters.IsVisible(renderer.GameObject)
            && renderer.GameObject.GetComponent<SkinnedMesh>()?.Skeleton is null
            && renderer.GameObject.GetComponent<Skybox>() is null;

        void SubmitLodLevel(LODGroup lodGroup)
        {
            var valid = new List<LODLevel>();
            var authoredIndices = new List<int>();
            IReadOnlyList<LODLevel> levels = lodGroup.Levels;
            for (int i = 0; i < levels.Count; i++)
            {
                if (IsValidLevelRenderer(levels[i].Renderer))
                {
                    valid.Add(levels[i]);
                    authoredIndices.Add(i);
                }
            }

            if (valid.Count == 0)
            {
                return;
            }

            // Screen height from the valid levels' combined world bounds — the sphere the frustum test already
            // works with, sized once per group rather than per level. No camera (TanHalfVerticalFov 0) means the
            // question has no answer and level 0 is the honest default, never the coarsest.
            Vector3 min = Vector3.PositiveInfinity;
            Vector3 max = Vector3.NegativeInfinity;
            foreach (LODLevel level in valid)
            {
                MeshRenderer levelRenderer = level.Renderer;
                (Vector3 levelMin, Vector3 levelMax) = Frustum.WorldBounds(
                    levelRenderer.Mesh.AABB, levelRenderer.GameObject!.Transform.GetModelMatrix());
                min = Vector3.Min(min, levelMin);
                max = Vector3.Max(max, levelMax);
            }

            Vector3 center = (min + max) * 0.5f;
            float radius = (max - min).Length() * 0.5f;
            float viewDepth = Vector3.Dot(center - culler.Eye, culler.Forward);
            float relativeHeight = culler.TanHalfVerticalFov > 0f
                ? radius / (Math.Max(viewDepth, 1e-4f) * culler.TanHalfVerticalFov)
                : float.PositiveInfinity;

            int selected = LODGroup.SelectLevelIndex(relativeHeight, valid);
            MeshRenderer selectedRenderer = valid[selected].Renderer;
            SubmitObject(selectedRenderer.GameObject, selectedRenderer, authoredIndices[selected], relativeHeight);
        }

        // Occlusion replay (§4.7, increment 7): stamp every candidate, then submit the survivors. The
        // bounds are the whole-mesh AABBs the candidates passed frustum culling with, so a candidate can
        // only be removed by geometry nearer than itself — never by the frustum's own verdict twice.
        if (pending is not null)
        {
            OcclusionGrid grid = occlusion!;
            foreach (var candidate in pending)
            {
                grid.Stamp(candidate.WorldBounds);
            }

            foreach (var candidate in pending)
            {
                if (!grid.IsOccluded(candidate.WorldBounds))
                {
                    SubmitCollected(candidate.Go, candidate.Renderer, candidate.LodLevel, candidate.ScreenHeight, candidate.Model);
                }
            }
        }

        // Script-submitted instances (§8 increment 6): grouped by (mesh, material) in first-seen order and
        // always drawn instanced. No culling and no depth sort — the caller owns placement, exactly as with
        // Unity's DrawMeshInstanced; a mesh with no submeshes submits nothing.
        if (scriptInstances is { Count: > 0 })
        {
            var scriptGroups = new Dictionary<(Mesh, Material), ScriptRun>();
            foreach (ScriptInstance instance in scriptInstances)
            {
                if (instance.Mesh is null || instance.Material is null || instance.Mesh.Submeshes.Count == 0)
                {
                    continue;
                }

                var key = (instance.Mesh, instance.Material);
                if (!scriptGroups.TryGetValue(key, out ScriptRun? scriptRun))
                {
                    scriptRun = new ScriptRun(instance.Mesh, instance.Material);
                    scriptGroups.Add(key, scriptRun);
                    list._scriptRuns.Add(scriptRun);
                }

                scriptRun.Instances.Add(instance);
            }
        }

        foreach (RenderRun run in list._runs)
        {
            if (run.IsInstanced)
            {
                // Front-to-back: the nearest instance pays the depth test first and the rest early-z reject
                // against it. Opaque only — transparent material never reaches this list.
                run.Instances.Sort(static (a, b) => a.ViewDepth.CompareTo(b.ViewDepth));
                list.InstancedRunCount++;
            }
        }

        list.InstancedRunCount += list._scriptRuns.Count;
        list.TotalInstances = list._runs.Sum(static run => run.Instances.Count)
            + list._scriptRuns.Sum(static run => run.Instances.Count);
        list.IndividualInstanceCount = list.TotalInstances
            - list._runs.Where(static run => run.IsInstanced).Sum(static run => run.Instances.Count)
            - list._scriptRuns.Sum(static run => run.Instances.Count);

        return list;
    }

    /// <summary>
    /// Builds the shadow passes' caster subset for one frame (§4.8): the objects the depth passes draw, decided
    /// once for both backends with the colour list's claim and filter policy. An object casts when
    /// <see cref="ShadowCasters.IsCaster"/> says so — mesh present, renderer enabled, active in hierarchy, not
    /// the sky, not blended-only, and <c>CastShadows</c> not <see cref="ShadowCastingMode.Off"/> — which unlike
    /// the colour list includes <see cref="ShadowCastingMode.ShadowsOnly"/> casters and skinned meshes (their
    /// depth passes handle both, as they always have). An enabled <see cref="LODGroup"/> claims its levels
    /// exactly as the colour list does and exactly one level casts, picked by the same screen-height test
    /// against <paramref name="culler"/> over the caster-valid levels; a disabled group claims nothing.
    /// </summary>
    /// <remarks>
    /// The culler's <em>layer</em> policy applies (a caster on a layer the camera does not draw casts no shadow —
    /// the rule <c>ShadowFrame.Culler</c> already enforced in the draw loop), but its frustum deliberately does
    /// not: a caster just outside the frustum still shadows into the slice, and the per-cascade/light fit tests
    /// the depth passes apply afterwards are what bound it. Per-light filtering is likewise left to the passes:
    /// this subset is what exists; <c>IsVisibleToLight</c>/<c>IsVisibleToCascade</c> still decide what each map draws.
    /// </remarks>
    /// <param name="objects">The frame's objects, in scene order.</param>
    /// <param name="culler">The frame camera's culling policy: layer mask, plus the eye/forward/FOV the LOD
    /// screen-height test reads. <see cref="ViewCuller.Everything"/> keeps every layer and picks level 0.</param>
    public static IReadOnlyList<ShadowCasterInstance> BuildShadowCasters(
        IReadOnlyList<GameObject> objects,
        ViewCuller culler)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(culler);

        var casters = new List<ShadowCasterInstance>();

        // The same LOD claim as the colour list (§4.7): enabled groups claim their level renderers so no level
        // submits on its own; a disabled group releases them to the ordinary path below.
        var lodGroups = new Dictionary<GameObject, LODGroup>(ReferenceEqualityComparer.Instance);
        var claimedByLod = new HashSet<MeshRenderer>(ReferenceEqualityComparer.Instance);
        foreach (GameObject candidate in objects)
        {
            if (candidate.GetComponent<LODGroup>() is { Enabled: true } lodGroup && candidate.ActiveInHierarchy)
            {
                lodGroups.Add(candidate, lodGroup);
                foreach (LODLevel level in lodGroup.Levels)
                {
                    claimedByLod.Add(level.Renderer);
                }
            }
        }

        foreach (GameObject gameObject in objects)
        {
            if (lodGroups.TryGetValue(gameObject, out LODGroup? lodGroup))
            {
                SubmitCasterLevel(lodGroup);
            }

            // The group's own renderer casts here too when it is not itself a claimed level, exactly as authored.
            if (gameObject.GetComponent<MeshRenderer>() is { } renderer
                && !claimedByLod.Contains(renderer)
                && IsCaster(renderer, gameObject))
            {
                casters.Add(new ShadowCasterInstance(
                    gameObject, renderer, gameObject.Transform.GetModelMatrix()));
            }
        }

        // A level the shadow subset may draw: the renderer's own caster filters, mirrored from the ordinary path
        // so an invalid level drops out of selection instead of being selected and silently casting nothing.
        // Unlike the colour list's validity, ShadowsOnly counts (it exists to cast) and a skeleton does not
        // disqualify (the depth passes draw skinned casters through their own program).
        bool IsCasterLevel(MeshRenderer renderer) =>
            renderer.Mesh is not null
            && renderer.Enabled
            && ShadowCasters.IsCaster(renderer.GameObject)
            && culler.IsOnVisibleLayer(renderer.GameObject);

        bool IsCaster(MeshRenderer renderer, GameObject gameObject) =>
            renderer.Mesh is not null
            && renderer.Enabled
            && ShadowCasters.IsCaster(gameObject)
            && culler.IsOnVisibleLayer(gameObject);

        void SubmitCasterLevel(LODGroup lodGroup)
        {
            var valid = new List<LODLevel>();
            var authoredIndices = new List<int>();
            IReadOnlyList<LODLevel> levels = lodGroup.Levels;
            for (int i = 0; i < levels.Count; i++)
            {
                if (IsCasterLevel(levels[i].Renderer))
                {
                    valid.Add(levels[i]);
                    authoredIndices.Add(i);
                }
            }

            if (valid.Count == 0)
            {
                return;
            }

            // Screen height from the valid levels' combined world bounds — the colour list's formula verbatim,
            // read against this culler. No camera (TanHalfVerticalFov 0) selects level 0, never the coarsest.
            Vector3 min = Vector3.PositiveInfinity;
            Vector3 max = Vector3.NegativeInfinity;
            foreach (LODLevel level in valid)
            {
                MeshRenderer levelRenderer = level.Renderer;
                (Vector3 levelMin, Vector3 levelMax) = Frustum.WorldBounds(
                    levelRenderer.Mesh.AABB, levelRenderer.GameObject!.Transform.GetModelMatrix());
                min = Vector3.Min(min, levelMin);
                max = Vector3.Max(max, levelMax);
            }

            Vector3 center = (min + max) * 0.5f;
            float radius = (max - min).Length() * 0.5f;
            float viewDepth = Vector3.Dot(center - culler.Eye, culler.Forward);
            float relativeHeight = culler.TanHalfVerticalFov > 0f
                ? radius / (Math.Max(viewDepth, 1e-4f) * culler.TanHalfVerticalFov)
                : float.PositiveInfinity;

            int selected = LODGroup.SelectLevelIndex(relativeHeight, valid);
            MeshRenderer selectedRenderer = valid[selected].Renderer;
            casters.Add(new ShadowCasterInstance(
                selectedRenderer.GameObject,
                selectedRenderer,
                selectedRenderer.GameObject.Transform.GetModelMatrix(),
                authoredIndices[selected],
                relativeHeight));
        }

        return casters;
    }

    /// <summary>
    /// The grouping key: everything one draw cannot vary. Mesh and material compare by reference (neither
    /// overrides equality), so two equal-valued but distinct materials correctly split — sharing is an authoring
    /// decision the scene makes by sharing the object, as instancing in Unity requires too.
    /// </summary>
    private readonly record struct GroupKey(
        Mesh Mesh,
        MeshSubmesh Submesh,
        Material Material,
        bool DoubleSided,
        bool ReceiveShadows);
}
