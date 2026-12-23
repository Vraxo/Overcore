namespace Overcore.Components;

/// <summary>
/// One LOD level: the renderer to draw while the object's screen-height fraction stays at or above
/// <see cref="ScreenHeight"/>, finest first. Thresholds descend (0.5, 0.25, 0.1, …); the boundary is inclusive —
/// exactly at the threshold the finer level is still the one drawn (<c>docs/render-pipeline.md</c> §4.7, §10).
/// </summary>
/// <param name="ScreenHeight">Relative screen height (projected height ÷ screen height) below which the next,
/// coarser level takes over. A fraction, so it is resolution- and distance-independent: the same authored ladder
/// steps at the same apparent sizes on every display.</param>
/// <param name="Renderer">The level's renderer, whose mesh, material and transform are what the level draws with.
/// Levels are ordinary renderers living on ordinary objects; the group only decides which one submits.</param>
public readonly record struct LODLevel(float ScreenHeight, MeshRenderer Renderer);

/// <summary>
/// Swaps a static object's mesh by apparent size: the render list asks this group which level to submit for the
/// frame (<c>docs/render-pipeline.md</c> §4.2, §4.7), instead of submitting the object's own renderer directly.
/// </summary>
/// <remarks>
/// <para>
/// Place the group on a parent object and one <see cref="MeshRenderer"/> per level on child objects (or on the
/// group object itself). While the group is enabled, its level renderers are claimed by the list builder: they do
/// not submit on their own — exactly one level draws per group per frame, chosen by the screen-height fraction of
/// the levels' combined bounds. Disabling the group releases the claim and every renderer submits as it did before
/// LOD existed. A level whose renderer is missing, disabled, mesh-less or inactive in hierarchy is skipped before
/// selection; if no level is valid the group submits nothing that frame.
/// </para>
/// <para>
/// The colour list and the shadow caster subset (§4.8) both honour the group: each submits exactly one level,
/// picked by the same screen-height test over its own valid levels, so colour and depth cannot disagree about
/// which mesh exists. Skinned and transparent draws ignore it — they keep their passes, level and all. Hybrids
/// "too small to matter" collapse to the
/// coarsest level here; an impostor-billboard final level is authored as an ordinary level whose renderer draws
/// one (the billboard behaviour lives in that renderer, not in this group).
/// </para>
/// <para>
/// Four slots, not a list, is a serializer constraint, not a design preference: the scene writer reflects over
/// public properties, serialises component references and primitives generically, and has keyed bespoke branches
/// for every collection property in the engine (MeshRenderer.Materials, ParticleSystem, Terrain). Four
/// (<c>MeshRenderer</c>, <c>float</c>) property pairs round-trip through the generic path today, remap with prefabs
/// for free, and expose themselves to the inspector the same way. <see cref="Levels"/> is the list-shaped runtime
/// view over the slots; widening to a true list belongs to a serializer increment.
/// </para>
/// </remarks>
public sealed class LODGroup : Component
{
    private MeshRenderer? _level0Renderer;
    private MeshRenderer? _level1Renderer;
    private MeshRenderer? _level2Renderer;
    private MeshRenderer? _level3Renderer;
    private float _level0ScreenHeight = 0.5f;
    private float _level1ScreenHeight = 0.25f;
    private float _level2ScreenHeight = 0.1f;
    private float _level3ScreenHeight;
    private IReadOnlyList<LODLevel>? _levels;

    /// <summary>The finest level's renderer (LOD0).</summary>
    public MeshRenderer? Level0Renderer
    {
        get => _level0Renderer;
        set { _level0Renderer = value; _levels = null; }
    }

    /// <summary>Screen-height fraction at and above which level 0 draws. Default 0.5 — half the screen height.</summary>
    public float Level0ScreenHeight
    {
        get => _level0ScreenHeight;
        set { _level0ScreenHeight = value; _levels = null; }
    }

    /// <summary>The second level's renderer (LOD1).</summary>
    public MeshRenderer? Level1Renderer
    {
        get => _level1Renderer;
        set { _level1Renderer = value; _levels = null; }
    }

    /// <summary>Screen-height fraction at and above which level 1 draws (and below level 0's). Default 0.25.</summary>
    public float Level1ScreenHeight
    {
        get => _level1ScreenHeight;
        set { _level1ScreenHeight = value; _levels = null; }
    }

    /// <summary>The third level's renderer (LOD2).</summary>
    public MeshRenderer? Level2Renderer
    {
        get => _level2Renderer;
        set { _level2Renderer = value; _levels = null; }
    }

    /// <summary>Screen-height fraction at and above which level 2 draws. Default 0.1.</summary>
    public float Level2ScreenHeight
    {
        get => _level2ScreenHeight;
        set { _level2ScreenHeight = value; _levels = null; }
    }

    /// <summary>The coarsest level's renderer (LOD3).</summary>
    public MeshRenderer? Level3Renderer
    {
        get => _level3Renderer;
        set { _level3Renderer = value; _levels = null; }
    }

    /// <summary>Screen-height fraction at and above which level 3 draws; below it, level 3 draws anyway, because
    /// there is nothing coarser to fall back to. Default 0 — the catch-all.</summary>
    public float Level3ScreenHeight
    {
        get => _level3ScreenHeight;
        set { _level3ScreenHeight = value; _levels = null; }
    }

    /// <summary>The authored levels with a renderer, finest first — slots without a renderer drop out, so a
    /// three-level group is three slots filled. Thresholds are expected descending; selection is first-match in
    /// authored order, so a misordered ladder still steps deterministically, just not where its author meant.</summary>
    public IReadOnlyList<LODLevel> Levels => _levels ??= BuildLevels();

    private LODLevel[] BuildLevels()
    {
        var levels = new List<LODLevel>(4);
        if (_level0Renderer is not null) levels.Add(new LODLevel(_level0ScreenHeight, _level0Renderer));
        if (_level1Renderer is not null) levels.Add(new LODLevel(_level1ScreenHeight, _level1Renderer));
        if (_level2Renderer is not null) levels.Add(new LODLevel(_level2ScreenHeight, _level2Renderer));
        if (_level3Renderer is not null) levels.Add(new LODLevel(_level3ScreenHeight, _level3Renderer));
        return [.. levels];
    }

    /// <summary>The level index <paramref name="relativeHeight"/> (projected height ÷ screen height) selects from
    /// this group's <see cref="Levels"/>.</summary>
    public int SelectLevel(float relativeHeight) => SelectLevelIndex(relativeHeight, Levels);

    /// <summary>
    /// The pure selection the render list runs per group per frame: the first level whose threshold the relative
    /// height still reaches. Boundary inclusive — exactly at a threshold the finer level draws; below every
    /// threshold the coarsest level draws; an empty ladder has no level to draw.
    /// </summary>
    /// <param name="relativeHeight">Projected height ÷ screen height for the group's bounds; +∞ when the frame has
    /// no camera, which selects level 0.</param>
    /// <param name="levels">The candidate levels, finest first, thresholds descending.</param>
    /// <returns>Index into <paramref name="levels"/>, or -1 when there are no levels.</returns>
    public static int SelectLevelIndex(float relativeHeight, IReadOnlyList<LODLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);

        for (int i = 0; i < levels.Count; i++)
        {
            if (relativeHeight >= levels[i].ScreenHeight)
            {
                return i;
            }
        }

        return levels.Count - 1;
    }
}
