using Overcore.Animation;
using Overcore.Components;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Terrain;
using System.Numerics;

namespace Overcore.Core;

/// <summary>
/// A running world: the objects in it, the camera and lights it is drawn with, and the order its components are
/// ticked in.
/// </summary>
/// <remarks>
/// <para>
/// One frame is Unity's: <see cref="Script.FixedUpdate"/> at every physics step, <see cref="Script.Update"/> once,
/// then coroutines, then <see cref="Script.LateUpdate"/>. Objects that were destroyed during the frame go away at
/// the end of it, so a script can destroy something it is still holding.
/// </para>
/// <para>
/// Starting a scene wakes every component (<see cref="Component.Awake"/>, then <see cref="Component.OnEnable"/>)
/// before any script's <see cref="Script.Start"/>, and a script that is switched on later starts on the frame it is
/// switched on, before its first tick.
/// </para>
/// </remarks>
public class Scene : IDisposable
{
    /// <summary>
    /// The scene new objects join: the one an instantiated clone or
    /// <see cref="GameObject.Find(string)"/> reaches for when it is not told which scene to use. The last scene
    /// opened, or the last one built by hand.
    /// </summary>
    public static Scene? Active { get; internal set; }

    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; set; }
    public string FilePath { get; set; }
    private readonly SceneObjectList _gameObjects;

    /// <summary>
    /// The authored object list. Mutation stays public because editor undo/redo deliberately inserts and removes
    /// objects in place; the list notifies the scene so runtime-only systems stay in sync.
    /// </summary>
    public SceneObjectList GameObjects => _gameObjects;

    /// <summary>
    /// Reconciles runtime-only state after direct edits to <see cref="GameObjects"/>. Scene ownership follows the
    /// authored list; generated Terrain chunks never appear in it.
    /// </summary>
    internal void NotifyGameObjectsChanged()
    {
        IsDirty = true;
        foreach (GameObject gameObject in _gameObjects)
        {
            gameObject.AssignScene(this);
        }

        TerrainRuntime.SyncScene(this, _gameObjects);
    }
    public List<Light> Lights { get; } = [];
    public Camera? MainCamera { get; set; }
    public Skybox? Skybox { get; private set; }

    /// <summary>The scene's fog (the first enabled <see cref="SceneFog"/> found), or null for clear air.</summary>
    public SceneFog? Fog { get; private set; }

    /// <summary>The scene's storm volume (the first enabled <see cref="SceneStorm"/> found), or null for no storm.</summary>
    public SceneStorm? Storm { get; private set; }

    /// <summary>
    /// The scene's procedural sky (the first enabled <see cref="ProceduralSky"/> found), drawn when the
    /// scene has no <see cref="Skybox"/> cubemap and baked for image-based lighting either way when it does not.
    /// </summary>
    public ProceduralSky? ProceduralSky { get; private set; }
    public bool IsDirty { get; set; }

    /// <summary>True once the scene has been started: its components woken and its scripts started.</summary>
    public bool IsStarted => _physicsSystem is not null;

    /// <summary>The physics world the scene was started with, for the ticker that runs its scripts.</summary>
    internal PhysicsSystem? PhysicsWorld => _physicsSystem;

    /// <summary>Scaled seconds the scene has been running, which is the clock coroutines and timed calls count on.</summary>
    public float Clock => _clock;

    // Kept from the last Start(): a script or audio source switched on later starts with the same systems.
    private PhysicsSystem? _physicsSystem;
    private AudioSystem? _audioSystem;

    private float _debugLogTimer;
    private float _clock;
    private readonly SceneScriptTicker _ticker;

    public Scene(string filePath, List<GameObject> gameObjects)
    {
        _ticker = new SceneScriptTicker(this);
        FilePath = filePath;

        Name = string.IsNullOrEmpty(filePath)
            ? "Untitled Scene"
            : Path.GetFileName(filePath);

        _gameObjects = new SceneObjectList(this);
        _gameObjects.AddRangeSilently(gameObjects);

        foreach (GameObject gameObject in _gameObjects)
        {
            gameObject.AssignScene(this);
        }

        Active = this;
        FindMainComponents();
        TerrainRuntime.SyncScene(this, _gameObjects);
    }

    public void AddGameObject(GameObject go)
    {
        ArgumentNullException.ThrowIfNull(go);

        go.AssignScene(this);
        _gameObjects.Add(go);

        Light? light = go.GetComponent<Light>();

        if (light is not null)
        {
            Lights.Add(light);
        }

        // An object added to a scene that is already running is woken at once, the way Unity treats a clone or a
        // prefab dropped in at run time.
        if (IsStarted && go.ActiveInHierarchy)
        {
            go.AwakeComponents();
            if (_audioSystem is not null)
            {
                foreach (AudioSource audioSource in go.GetComponents<AudioSource>())
                {
                    if (!audioSource.Enabled) continue;
                    audioSource.Initialize(_audioSystem);
                    audioSource.Start();
                }
            }
        }

        IsDirty = true;
    }

    public void RemoveGameObject(GameObject go)
    {
        foreach (Transform? childTransform in go.Transform.Children.ToList())
        {
            RemoveGameObject(childTransform.GameObject);
        }

        // Whatever is on the object hears about it while the object is still there to be looked at.
        go.DestroyComponents();

        go.Transform.Parent = null!;
        _gameObjects.Remove(go);

        if (go.scene == this)
        {
            go.AssignScene(null);
        }

        Light? light = go.GetComponent<Light>();
        
        if (light is not null)
        {
            Lights.Remove(light);
        }

        go.GetComponent<MeshRenderer>()?.Dispose();

        // The object left through the scene API; generated chunks must go with it even if they were already
        // unregistered while the terrain was disabled.
        TerrainRuntime.SyncScene(this, _gameObjects);
        IsDirty = true;
    }

    /// <summary>
    /// Takes an object and its children out of the scene without destroying them, which is how an object that asked
    /// to outlive its scene is carried into the next one.
    /// </summary>
    /// <param name="go">The object to detach.</param>
    internal void DetachGameObject(GameObject go)
    {
        foreach (Transform child in go.Transform.Children.ToList())
        {
            DetachGameObject(child.GameObject);
        }

        _gameObjects.Remove(go);

        if (go.GetComponent<Light>() is { } light)
        {
            Lights.Remove(light);
        }

        if (go.scene == this)
        {
            go.AssignScene(null);
        }

        IsDirty = true;
    }

    /// <summary>
    /// Starts the scene: wakes every component — <see cref="Component.Awake"/> for each, then
    /// <see cref="Component.OnEnable"/> — and then runs each script's <see cref="Script.Start"/> once. A script that
    /// is switched off is left for <see cref="Update"/>, which starts it on the frame it is switched on, before its
    /// first tick. A script the editor holds back (<see cref="Script.IsSuspended"/>) does start, because this is
    /// also how a scene is started on its way into Play.
    /// </summary>
    public void Start(PhysicsSystem physicsSystem, AudioSystem audioSystem)
    {
        Logger.Info($"[Scene] Starting scene '{Name}' with {GameObjects.Count} objects.");
        FindMainComponents();
        _physicsSystem = physicsSystem;
        _audioSystem = audioSystem;
        _clock = 0.0f;

        physicsSystem.MakeActive();
        audioSystem.MakeActive();

        // One handler per scene start, however often the scene is started.
        physicsSystem.FixedStep -= _ticker.OnFixedStep;
        physicsSystem.FixedStep += _ticker.OnFixedStep;

        // Unity's order: everything wakes, everything switches on, then scripts start.
        for (int index = 0; index < GameObjects.Count; index++)
        {
            GameObject gameObject = GameObjects[index];

            if (gameObject.ActiveInHierarchy)
            {
                gameObject.AwakeComponents();
            }
        }

        for (int index = 0; index < GameObjects.Count; index++)
        {
            GameObject gameObject = GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            // Snapshot: a script's Start may add components to this object (the island
            // builder wiring its stack, a rig building its Animator), and those added
            // scripts start on the tick loop's next pass instead.
            foreach (Script script in gameObject.GetComponents<Script>().ToList())
            {
                if (!script.Enabled || script.HasStarted)
                {
                    continue;
                }

                SceneScriptTicker.StartScript(gameObject, script, physicsSystem);
            }

            foreach (AudioSource audioSource in gameObject.GetComponents<AudioSource>().ToList())
            {
                if (!audioSource.Enabled)
                {
                    continue;
                }

                audioSource.Initialize(audioSystem);
                audioSource.Start();
            }
        }

        if (MainCamera is not null)
        {
            return;
        }

        CreateDefaultCamera();
    }

    /// <summary>
    /// Runs one frame: <see cref="Script.Update"/> on every active script, then the coroutines and timed calls that
    /// are due, then <see cref="Script.LateUpdate"/>, then whatever was destroyed during the frame.
    /// </summary>
    /// <param name="deltaTime">Seconds since the previous frame, already scaled by <c>Time.TimeScale</c>.</param>
    public void Update(float deltaTime)
    {
        _clock += deltaTime;

        _debugLogTimer += deltaTime;

        if (_debugLogTimer >= 2.0f)
        {
            _debugLogTimer = 0;
            // Logger.Info($"[Scene] Heartbeat - Updating {GameObjects.Count} objects.");
        }

        int count = GameObjects.Count;

        for (int index = 0; index < count && index < GameObjects.Count; index++)
        {
            GameObject gameObject = GameObjects[index];

            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Script script in gameObject.GetComponents<Script>().ToList())
            {
                _ticker.TickUpdate(gameObject, script, deltaTime);
            }
        }

        _ticker.AdvanceCoroutines(CoroutinePhase.Update, deltaTime);
        SceneNavigationStep.Advance(this, deltaTime);
        SceneAnimationStep.Advance(this, deltaTime);
        SceneParticleStep.Advance(this, deltaTime);
        SceneBillboardStep.Advance(this);
        _ticker.AdvanceLateUpdate();
        SceneStreamingStep.Advance(this, deltaTime);
        _ticker.AdvanceCoroutines(CoroutinePhase.EndOfFrame, 0.0f);

        PendingDestruction.Flush(deltaTime);
    }

    public void FindMainComponents()
    {
        MainCamera = null;
        Skybox = null;
        Fog = null;
        Storm = null;
        ProceduralSky = null;
        Lights.Clear();

        foreach (GameObject gameObject in GameObjects)
        {
            // An object that is switched off is no candidate at all, and neither is a component the author
            // switched off: a disabled camera is not the main one, a disabled light does not light, and a
            // disabled skybox lets the engine's own background show.
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            MainCamera ??= gameObject.GetComponents<Camera>().FirstOrDefault(camera => camera.Enabled);
            Skybox ??= gameObject.GetComponents<Skybox>().FirstOrDefault(skybox => skybox.Enabled);
            Fog ??= gameObject.GetComponents<SceneFog>().FirstOrDefault(fog => fog.Enabled);
            Storm ??= gameObject.GetComponents<SceneStorm>().FirstOrDefault(storm => storm.Enabled);
            ProceduralSky ??= gameObject.GetComponents<ProceduralSky>().FirstOrDefault(sky => sky.Enabled);
            Lights.AddRange(gameObject.GetComponents<Light>().Where(light => light.Enabled));
        }
    }

    private void CreateDefaultCamera()
    {
        Console.WriteLine("Warning: No active camera found in scene. Creating a default one.");
        
        GameObject go = new("Default Camera");
        go.Transform.Position = new(0, 1, 3);
        MainCamera = go.AddComponent(new Camera());
        AddGameObject(go);
    }

    public void Dispose()
    {
        if (_physicsSystem is { } physicsSystem)
        {
            physicsSystem.FixedStep -= _ticker.OnFixedStep;
        }

        foreach (GameObject gameObject in GameObjects.ToList())
        {
            gameObject.DestroyComponents();
            gameObject.GetComponent<MeshRenderer>()?.Dispose();

            // Everything still in the scene goes with it: the objects are destroyed, not merely forgotten.
            gameObject.IsDestroyed = true;
            gameObject.AssignScene(null);
        }

        _gameObjects.Clear();
        Lights.Clear();
        MainCamera = null;
        Skybox = null;
        Fog = null;
        Storm = null;
        ProceduralSky = null;
        _physicsSystem = null;
        _audioSystem = null;

        if (ReferenceEquals(Active, this))
        {
            Active = null;
        }
    }
}
