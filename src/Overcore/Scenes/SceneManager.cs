using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Serialization;
using Overcore.Utils;

namespace Overcore.Core;

/// <summary>
/// The scenes that are open, which of them is running, and the world they run in — Unity's <c>SceneManager</c> plus
/// the frame loop that drives it.
/// </summary>
/// <remarks>
/// <para>
/// A frame is one call to <see cref="Update(float, bool)"/>: the clock is advanced, physics steps, audio follows the
/// active scene, and then the scene ticks. Time scaling happens here, once, so everything downstream moves at the
/// same speed.
/// </para>
/// <para>
/// <see cref="LoadScene(string)"/> is Unity's scene change: the scene that was running is closed, its objects
/// destroyed, and the new file loaded and started. Whatever asked for <see cref="DontDestroyOnLoad(GameObject)"/>
/// is carried across rather than destroyed.
/// </para>
/// </remarks>
public class SceneManager : IDisposable
{
    private readonly List<Scene> _openScenes = [];
    private readonly List<GameObject> _persistentObjects = [];
    private bool _started;

    public event Action<Scene> OnActiveSceneChanged;

    public Scene? ActiveScene { get; private set; }
    public IReadOnlyList<Scene> OpenScenes => _openScenes;

    /// <summary>Objects asked to outlive the scene they are in, Unity's "don't destroy on load" set.</summary>
    public IReadOnlyList<GameObject> PersistentObjects => _persistentObjects;

    public PhysicsSystem PhysicsSystem { get; }
    public AudioSystem AudioSystem { get; }

    /// <summary>
    /// How a scene file is read. The engine sets this when it starts; without it
    /// <see cref="LoadScene(string)"/> has nothing to read the file with.
    /// </summary>
    public SceneLoader? SceneLoader { get; set; }

    // Additive scenes contribute to the running world: the active scene wins for global settings,
    // and any open scene supplies a fallback when the active one has none.
    public Camera? MainCamera => ActiveScene?.MainCamera
        ?? _openScenes.Select(s => s.MainCamera).FirstOrDefault(c => c is not null);
    public Skybox? Skybox => ActiveScene?.Skybox
        ?? _openScenes.Select(s => s.Skybox).FirstOrDefault(s => s is not null);
    public SceneFog? Fog => ActiveScene?.Fog
        ?? _openScenes.Select(s => s.Fog).FirstOrDefault(f => f is not null);
    public SceneStorm? Storm => ActiveScene?.Storm
        ?? _openScenes.Select(s => s.Storm).FirstOrDefault(s => s is not null);
    public ProceduralSky? ProceduralSky => ActiveScene?.ProceduralSky
        ?? _openScenes.Select(s => s.ProceduralSky).FirstOrDefault(s => s is not null);
    public IEnumerable<GameObject> GameObjects => _openScenes.SelectMany(s => s.GameObjects);
    public IEnumerable<Light> Lights => _openScenes.SelectMany(s => s.Lights);

    /// <param name="enableAudioOutput">False opens no audio device, for a dedicated server.</param>
    public SceneManager(bool enableAudioOutput = true)
    {
        PhysicsSystem = new PhysicsSystem();
        AudioSystem = new AudioSystem();
        if (enableAudioOutput)
        {
            AudioSystem.Initialize();
        }
    }

    public void AddGameObject(GameObject go)
    {
        ActiveScene?.AddGameObject(go);
    }

    public void RemoveGameObject(GameObject go)
    {
        if (ActiveScene is null)
        {
            return;
        }

        var rb = go.GetComponent<RigidBody>();

        // BEPUphysics v2: Use BepuBodyHandle/BepuStaticHandle instead of JitterBody
        if (rb?.BepuBodyHandle.HasValue == true)
        {
            PhysicsSystem.Simulation.Bodies.Remove(rb.BepuBodyHandle.Value);
            PhysicsSystem.UnregisterBody(rb);
            rb.BepuBodyHandle = null;
        }

        if (rb?.BepuStaticHandle.HasValue == true)
        {
            PhysicsSystem.Simulation.Statics.Remove(rb.BepuStaticHandle.Value);
            PhysicsSystem.UnregisterBody(rb);
            rb.BepuStaticHandle = null;
        }

        ActiveScene.RemoveGameObject(go);
    }

    public void OpenScene(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);

        if (_openScenes.All(s => s.Id != scene.Id))
        {
            _openScenes.Add(scene);
        }

        ActiveScene = scene;
        Scene.Active = scene;
        global::Overcore.Terrain.TerrainRuntime.SetSceneObjects(scene, scene.GameObjects);
        OnActiveSceneChanged?.Invoke(ActiveScene);
    }

    /// <summary>Opens an additive scene as a guest in the running world: it joins the open set (and starts with
    /// it when the manager has started) without taking over as the active scene, so the host scene keeps winning
    /// camera/skybox/fog and stays the static <see cref="Scene.Active"/> that scripts instantiate into. Only when
    /// nothing is active does the additive scene become active — it is the world, after all. The
    /// <see cref="Scene"/> constructor names every new scene as the static active one; this puts the host back.</summary>
    private void OpenAdditiveScene(Scene scene)
    {
        if (_openScenes.All(s => s.Id != scene.Id))
        {
            _openScenes.Add(scene);
        }

        if (ActiveScene is null)
        {
            ActiveScene = scene;
            Scene.Active = scene;
            global::Overcore.Terrain.TerrainRuntime.SetSceneObjects(scene, scene.GameObjects);
            OnActiveSceneChanged?.Invoke(ActiveScene);
            return;
        }

        Scene.Active = ActiveScene;
        global::Overcore.Terrain.TerrainRuntime.SyncScene(scene, scene.GameObjects);
    }

    public void CloseScene(Scene scene)
    {
        UnloadScene(scene);
    }

    /// <summary>
    /// Closes a scene and destroys everything in it — Unity's <c>UnloadScene</c>. The active scene becomes the one
    /// opened before it, or nothing when it was the last.
    /// </summary>
    /// <param name="scene">The scene to unload.</param>
    /// <returns>True when the scene was open and is now closed.</returns>
    public bool UnloadScene(Scene scene)
    {
        if (scene is null)
        {
            return false;
        }

        int sceneIndex = _openScenes.IndexOf(scene);

        if (sceneIndex == -1)
        {
            return false;
        }

        scene.Dispose();
        _openScenes.RemoveAt(sceneIndex);

        // Chunks live outside the authored list, but their static shapes share this manager's physics world.
        global::Overcore.Terrain.TerrainRuntime.ReleaseScene(scene);

        if (ActiveScene == scene)
        {
            ActiveScene = _openScenes.Count > 0
                ? _openScenes[Math.Max(0, sceneIndex - 1)]
                : null;

            Scene.Active = ActiveScene;
            OnActiveSceneChanged?.Invoke(ActiveScene!);
        }

        return true;
    }

    /// <summary>Closes the scene with the given name or file path — Unity's <c>UnloadScene</c> by name.</summary>
    /// <param name="nameOrPath">The scene's name, its file name, or its full path.</param>
    /// <returns>True when a scene matched and is now closed.</returns>
    public bool UnloadScene(string nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath))
        {
            return false;
        }

        Scene? scene = _openScenes.FirstOrDefault(open =>
            string.Equals(open.Name, nameOrPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(open.FilePath, nameOrPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(open.FilePath), nameOrPath, StringComparison.OrdinalIgnoreCase));

        return scene is not null && UnloadScene(scene);
    }

    /// <summary>
    /// Loads a scene file and runs it, closing the scene that was running first — Unity's <c>LoadScene</c>.
    /// </summary>
    /// <param name="scenePath">The scene file to load.</param>
    /// <returns>The new scene, or null when there is no loader or the file could not be read.</returns>
    public Scene? LoadScene(string scenePath)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            throw new ArgumentException("A scene path is needed to load a scene.", nameof(scenePath));
        }

        if (SceneLoader is null)
        {
            Logger.Error("[SceneManager] No scene loader is set, so no scene can be loaded.");
            return null;
        }

        List<GameObject> loaded = SceneLoader.LoadScene(scenePath);

        if (loaded.Count == 0)
        {
            // The loader has already said why; nothing is loaded, so nothing is closed either.
            return null;
        }

        // Whatever was told to outlive the scene is taken out of it before it goes, and put into the new one after.
        Scene? previous = ActiveScene;

        if (previous is not null)
        {
            foreach (GameObject keep in _persistentObjects.ToList())
            {
                previous.DetachGameObject(keep);
                keep.Transform.Parent = null!;
            }

            UnloadScene(previous);
        }

        Scene scene = new(scenePath, loaded);
        OpenScene(scene);

        foreach (GameObject keep in _persistentObjects)
        {
            keep.AssignScene(scene);
            scene.AddGameObject(keep);
        }

        Start();
        return scene;
    }

    /// <summary>
    /// Loads a scene file asynchronously, either replacing the active scene or adding to it — Unity's
    /// <c>SceneManager.LoadSceneAsync</c>. The YAML is read on a thread-pool thread and the objects are
    /// constructed on the caller's thread.
    /// </summary>
    public async Task<Scene?> LoadSceneAsync(
        string scenePath,
        LoadSceneMode mode = LoadSceneMode.Single,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scenePath);

        if (SceneLoader is null)
        {
            Logger.Error("[SceneManager] No scene loader is set, so no scene can be loaded.");
            return null;
        }

        string? yaml = await Task.Run(() =>
        {
            using Stream? stream = ProjectFiles.Open(scenePath);
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }, cancellationToken);

        if (yaml is null)
        {
            Logger.Error($"[SceneManager] Scene not found: {scenePath}");
            return null;
        }

        return await LoadSceneFromYamlAsync(scenePath, yaml, mode, cancellationToken);
    }

    /// <summary>
    /// Opens already-read scene YAML in <paramref name="mode"/>. This is what <see cref="Overcore.Addressables.AssetService"/>
    /// uses so a buffered scene can be opened without reading its file twice.
    /// </summary>
    public Task<Scene?> LoadSceneFromYamlAsync(
        string scenePath,
        string yamlContent,
        LoadSceneMode mode = LoadSceneMode.Single,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (SceneLoader is null)
        {
            Logger.Error("[SceneManager] No scene loader is set, so no scene can be loaded.");
            return Task.FromResult<Scene?>(null);
        }

        List<GameObject> loaded = SceneLoader.LoadSceneFromYaml(yamlContent);
        if (loaded.Count == 0)
        {
            return Task.FromResult<Scene?>(null);
        }

        if (mode == LoadSceneMode.Single)
        {
            Scene? previous = ActiveScene;
            if (previous is not null)
            {
                foreach (GameObject keep in _persistentObjects.ToList())
                {
                    previous.DetachGameObject(keep);
                    keep.Transform.Parent = null!;
                }

                UnloadScene(previous);
            }
        }

        Scene scene = new(scenePath, loaded);
        if (mode == LoadSceneMode.Additive)
        {
            // A guest fragment (a streaming cell's scene) must not dethrone the host: see OpenAdditiveScene.
            OpenAdditiveScene(scene);
        }
        else
        {
            OpenScene(scene);
        }

        if (mode == LoadSceneMode.Single)
        {
            foreach (GameObject keep in _persistentObjects)
            {
                keep.AssignScene(scene);
                scene.AddGameObject(keep);
            }
        }

        if (_started)
        {
            StartScene(scene);
        }

        return Task.FromResult<Scene?>(scene);
    }

    /// <summary>Unity-shaped async unload; scene teardown itself is synchronous so state is consistent at once.</summary>
    public Task<bool> UnloadSceneAsync(Scene scene) => Task.FromResult(UnloadScene(scene));

    private void StartScene(Scene scene)
    {
        scene.Start(PhysicsSystem, AudioSystem);
        global::Overcore.Terrain.TerrainRuntime.SetSceneObjects(
            ActiveScene,
            ActiveScene?.GameObjects ?? Enumerable.Empty<GameObject>());
        global::Overcore.Terrain.TerrainRuntime.SyncDirty();
    }

    /// <summary>
    /// Keeps an object when its scene is unloaded, Unity's <c>DontDestroyOnLoad</c>: it is carried into whichever
    /// scene is loaded next instead of going away with the one it was in.
    /// </summary>
    /// <param name="target">The object to keep.</param>
    public void DontDestroyOnLoad(GameObject target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!_persistentObjects.Contains(target))
        {
            _persistentObjects.Add(target);
        }
    }

    /// <summary>Forgets that an object was meant to outlive its scene.</summary>
    /// <param name="target">The object to stop carrying across.</param>
    public bool UndoDontDestroyOnLoad(GameObject target) => _persistentObjects.Remove(target);

    public void SetActiveScene(Scene scene)
    {
        if (scene is not null && _openScenes.Contains(scene) && ActiveScene != scene)
        {
            ActiveScene = scene;
            Scene.Active = scene;
            global::Overcore.Terrain.TerrainRuntime.SetSceneObjects(scene, scene.GameObjects);
            OnActiveSceneChanged?.Invoke(ActiveScene);
        }
    }

    public void SetMainCamera(Camera camera)
    {
        ActiveScene?.MainCamera = camera;
    }

    public void Start()
    {
        _started = true;

        // Start every open scene when entering play mode, including additively loaded ones.
        foreach (Scene scene in _openScenes.ToList())
        {
            if (!scene.IsStarted)
            {
                scene.Start(PhysicsSystem, AudioSystem);
            }
        }
    }

    /// <summary>
    /// Runs one frame. The clock is advanced first and everything else moves by the scaled delta it hands back, so
    /// <c>Time.TimeScale</c> slows the physics, the scripts and the coroutines together.
    /// </summary>
    /// <param name="deltaTime">Seconds since the previous frame, as the host measured them.</param>
    /// <param name="stepPhysics">False to hold physics still — the editor does this while it is not playing.</param>
    public void Update(float deltaTime, bool stepPhysics = true)
    {
        float scaledDeltaTime = Time.Advance(deltaTime);

        if (stepPhysics)
        {
            PhysicsSystem.Update(scaledDeltaTime);
        }

        AudioSystem.Update(ActiveScene, Time.UnscaledDeltaTime);

        // Snapshot the scene list: a script may load or unload a scene mid-frame.
        foreach (Scene scene in _openScenes.ToList())
        {
            // Edit mode ticks every open scene with suspended scripts; play mode ticks started ones.
            if (scene.IsStarted || !_started)
            {
                scene.Update(scaledDeltaTime);
            }
        }
    }

    /// <summary>
    /// Closes every open scene, drops the objects kept across changes, and disposes the world and the audio system
    /// this manager owns.
    /// </summary>
    public void Dispose()
    {
        foreach (var scene in _openScenes)
        {
            scene.Dispose();
        }

        _openScenes.Clear();
        _persistentObjects.Clear();
        ActiveScene = null;
        _started = false;
        PendingDestruction.Clear();

        // Terrain chunks live outside Scene.GameObjects, so the scene cannot reach them. Destroy them while the
        // physics world still exists and can remove their static shapes, then dispose the world.
        global::Overcore.Terrain.TerrainRuntime.Clear();

        AudioSystem.Dispose();
        PhysicsSystem.Dispose();

        GC.SuppressFinalize(this);
    }
}
