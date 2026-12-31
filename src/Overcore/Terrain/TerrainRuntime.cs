using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

/// <summary>
/// The terrain-owned objects that should participate in rendering and physics without belonging to the scene's
/// authored object list.
/// </summary>
/// <remarks>
/// <para>
/// Terrain chunks must not be added to <see cref="Scene.GameObjects"/>: that list is what the hierarchy, scene
/// serializer, snapshots and picking enumerate. Chunks must also not be transform children of the terrain, because
/// prefab saving walks transform descendants even though it does not walk the scene list.
/// </para>
/// <para>
/// Authored objects remain the source of truth. <see cref="Scene.NotifyGameObjectsChanged"/> calls
/// <see cref="SyncScene"/> after direct editor mutations (including undo/redo), so generated chunks cannot leak
/// between scenes while ordinary component state stays untouched. Per-frame discovery is intentionally avoided.
/// </para>
/// </remarks>
public static class TerrainRuntime
{
    private static readonly List<Terrain> Terrains = [];
    private static readonly HashSet<Terrain> TerrainSet = [];
    private static readonly Dictionary<Terrain, Scene?> TerrainScenes = [];
    private static readonly List<GameObject> RenderObjects = [];
    private static Scene? _activeScene;
    private static bool _renderListDirty = true;
    private static bool _physicsSuspended = true;

    /// <summary>
    /// Reconciles a scene's terrains and selects the scene the engine will submit this frame. Direct list edits
    /// notify with their own scene; the engine calls this once per frame with the scene it is actually drawing.
    /// </summary>
    public static void SetSceneObjects(Scene? scene, IEnumerable<GameObject> sceneObjects)
    {
        ArgumentNullException.ThrowIfNull(sceneObjects);

        bool sceneChanged = !ReferenceEquals(_activeScene, scene);
        _activeScene = scene;

        if (scene is not null)
        {
            SyncScene(scene, sceneObjects);
        }
        else if (sceneChanged)
        {
            // No scene is being submitted: every terrain loses its render submission and its colliders.
            _renderListDirty = true;
            SyncPhysics();
        }
    }

    /// <summary>
    /// Compatibility entry point for callers that only have the authored objects. It never switches scenes: an
    /// object that belongs to a scene not currently active must not make that scene the rendered one.
    /// </summary>
    public static void SetSceneObjects(IEnumerable<GameObject> sceneObjects)
    {
        ArgumentNullException.ThrowIfNull(sceneObjects);

        // There is no scene argument, so only the caller that owns the active scene's exact list may sync it. In
        // particular an empty scene is still a scene: it must unregister the terrain that just left it.
        if (_activeScene is null || !ReferenceEquals(_activeScene.GameObjects, sceneObjects))
        {
            return;
        }

        SyncScene(_activeScene, sceneObjects);
    }

    /// <summary>
    /// True while generated terrain colliders may participate in the active physics world. Physics only runs
    /// while a transport advances the scene (or in a runtime game), not while a web editor merely opens a
    /// scene for editing.
    /// </summary>
    public static bool PhysicsEnabled
    {
        get => !_physicsSuspended;
        private set => _physicsSuspended = !value;
    }

    /// <summary>Registers a terrain and its generated chunks for rendering and physics.</summary>
    public static void Register(Terrain terrain)
    {
        ArgumentNullException.ThrowIfNull(terrain);

        if (TerrainSet.Add(terrain))
        {
            Terrains.Add(terrain);
        }

        TerrainScenes[terrain] = terrain.GameObject?.scene;
        _renderListDirty = true;
    }

    /// <summary>Removes a terrain and all of its generated chunks from rendering and physics.</summary>
    public static void Unregister(Terrain terrain)
    {
        if (terrain is null || !TerrainSet.Remove(terrain))
        {
            return;
        }

        Terrains.Remove(terrain);
        TerrainScenes.Remove(terrain);
        _renderListDirty = true;
    }

    /// <summary>
    /// Reconciles the terrains of a scene after its authored list changed. Objects not in the list lose their
    /// generated chunks, even if they were removed through a direct list write rather than
    /// <see cref="Scene.RemoveGameObject"/>.
    /// </summary>
    internal static void SyncScene(Scene scene, IEnumerable<GameObject> sceneObjects)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(sceneObjects);

        HashSet<Terrain> present = [];
        // Terrains may sit anywhere in the hierarchy, not only on scene roots (the Lootopia island nests
        // its terrain under the Island root): reconciliation must see nested terrains, or it would read
        // them as removed, suspend them, and never register their colliders.
        foreach (GameObject gameObject in sceneObjects.SelectMany(SelfAndDescendants))
        {
            foreach (Terrain terrain in gameObject.GetComponents<Terrain>())
            {
                present.Add(terrain);
                if (terrain.ShouldRender)
                {
                    terrain.EnsureRuntimePresence();
                }
                else
                {
                    terrain.SuspendForSceneChange();
                }
            }
        }

        foreach (Terrain terrain in Terrains.ToArray())
        {
            if (terrain.IsDestroyed)
            {
                Unregister(terrain);
                continue;
            }

            if (present.Contains(terrain))
            {
                continue;
            }

            if (TerrainScenes.TryGetValue(terrain, out Scene? owner) && ReferenceEquals(owner, scene))
            {
                terrain.SuspendForSceneChange();
                Unregister(terrain);
                TerrainScenes.Remove(terrain);
            }
        }

        _renderListDirty = true;

        if (ReferenceEquals(scene, _activeScene))
        {
            SyncPhysics();
        }
    }


    /// <summary>Yields an object and everything under it, depth first.</summary>
    private static IEnumerable<GameObject> SelfAndDescendants(GameObject root)
    {
        yield return root;

        foreach (Transform child in root.Transform.Children)
        {
            foreach (GameObject descendant in SelfAndDescendants(child.GameObject))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Destroys generated chunks for a scene that is closing. Scene disposal destroys authored components first,
    /// but generated colliders can outlive those calls if the terrain was never started or the scene was already
    /// detached, so their cleanup is anchored to the scene lifetime instead.
    /// </summary>
    internal static void ReleaseScene(Scene scene)
    {
        foreach (Terrain terrain in Terrains.ToArray())
        {
            if (!TerrainScenes.TryGetValue(terrain, out Scene? owner) || !ReferenceEquals(owner, scene))
            {
                continue;
            }

            terrain.DestroyGeneratedChunks();
            Unregister(terrain);
        }

        if (ReferenceEquals(_activeScene, scene))
        {
            // The scene is gone; the next opened scene must be selected explicitly rather than inheriting it.
            _activeScene = null;
            _renderListDirty = true;
            SyncPhysics();
        }
    }

    /// <summary>
    /// The terrain-owned objects to append to the renderer's ordinary scene submission for this frame. Empty when
    /// no terrain is active.
    /// </summary>
    public static IReadOnlyList<GameObject> RenderObjectsForFrame()
    {
        if (!_renderListDirty)
        {
            return RenderObjects;
        }

        RenderObjects.Clear();
        if (_activeScene is not null)
        {
            foreach (Terrain terrain in Terrains)
            {
                if (terrain.IsDestroyed || !terrain.ShouldRender || terrain.TerrainData is null)
                {
                    continue;
                }

                // A terrain from an open-but-not-active scene is not part of this frame.
                if (!TerrainScenes.TryGetValue(terrain, out Scene? owner)
                    || !ReferenceEquals(owner, _activeScene))
                {
                    continue;
                }

                terrain.AppendRenderObjects(RenderObjects);
            }
        }

        _renderListDirty = false;
        return RenderObjects;
    }

    /// <summary>Marks the cached render list stale. Called when a terrain rebuilds its chunks.</summary>
    internal static void InvalidateRenderObjects()
    {
        _renderListDirty = true;
    }

    /// <summary>Rebuilds any terrain whose source asset changed since its last build.</summary>
    public static void SyncDirty()
    {
        foreach (Terrain terrain in Terrains.ToArray())
        {
            if (terrain.IsDestroyed)
            {
                Unregister(terrain);
                continue;
            }

            terrain.SyncDirtyData();
        }
    }

    /// <summary>
    /// Enables or disables physics for generated terrain colliders. This is deliberately separate from
    /// <see cref="Scene.IsStarted"/>: web editing starts a scene when it opens it, but the transport controls
    /// whether the simulation is advancing.
    /// </summary>
    public static void SetPhysicsEnabled(bool enabled)
    {
        if (PhysicsEnabled == enabled)
        {
            return;
        }

        PhysicsEnabled = enabled;
        SyncPhysics();
    }

    /// <summary>
    /// Brings every active terrain's generated colliders in line with the current physics world. Registration is
    /// idempotent; this exists because a terrain may build its chunks before a physics world is active.
    /// </summary>
    public static void SyncPhysics()
    {
        PhysicsSystem? world = PhysicsSystem.Active;
        foreach (Terrain terrain in Terrains.ToArray())
        {
            if (terrain.IsDestroyed)
            {
                continue;
            }

            // One manager owns one physics world, so only the scene it is currently presenting may put shapes in
            // it. A terrain from another open scene stays render-ready but must not collide with the active one.
            bool ownsActiveScene = _activeScene is not null
                && ReferenceEquals(terrain.GameObject?.scene, _activeScene);
            terrain.SyncPhysicsRegistration(world, PhysicsEnabled && ownsActiveScene);
        }
    }

    /// <summary>True when <paramref name="scene"/> is the one currently submitted for rendering/physics.</summary>
    internal static bool IsActiveScene(Scene? scene) =>
        scene is not null && ReferenceEquals(scene, _activeScene);

    /// <summary>
    /// Whether a generated chunk collider may be in the physics world at all. The owner scene, the transport and
    /// the collider's own component/object state all have to agree; the terrain sync supplies the fine-grained
    /// per-chunk decision.
    /// </summary>
    internal static bool CanRegisterChunk(TerrainChunkRenderer chunk)
    {
        if (!PhysicsEnabled || chunk.IsDestroyed || !chunk.Enabled || chunk.GameObject is not { } owner)
        {
            return false;
        }

        if (owner.GetComponent<MeshCollider>() is not { Enabled: true, IsDestroyed: false } collider)
        {
            return false;
        }

        if (!owner.ActiveInHierarchy)
        {
            return false;
        }

        Terrain? terrain = Terrains.FirstOrDefault(candidate => candidate.OwnsChunk(owner));
        if (terrain is null || !terrain.ShouldRender || terrain.TerrainData is null)
        {
            return false;
        }

        Scene? scene = terrain.GameObject?.scene;
        return scene is not null
            && ReferenceEquals(scene, _activeScene)
            && scene.IsStarted
            && terrain.GenerateCollider;
    }

    /// <summary>
    /// Destroys every registered terrain's generated objects and drops all registrations. Scene teardown uses this
    /// so static colliders cannot outlive the physics world, including for a terrain whose component was already
    /// destroyed.
    /// </summary>
    internal static void Clear()
    {
        foreach (Terrain terrain in Terrains.ToArray())
        {
            terrain.DestroyGeneratedChunks();
        }

        Terrains.Clear();
        TerrainSet.Clear();
        TerrainScenes.Clear();
        RenderObjects.Clear();
        _activeScene = null;
        _renderListDirty = true;
        _physicsSuspended = true;
    }
}
