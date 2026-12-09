using Overcore;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Projects;
using Overcore.Rendering.Headless;
using Overcore.Rendering.OpenTK;
using Overcore.Scripting;
using Overcore.Utils;
using OvercoreEditorSession.Host;
using OpenTK.Graphics.OpenGL4;
using System.Numerics;
using System.Runtime.Loader;

namespace OvercoreEditorSession;

/// <summary>
/// Engine host that renders off-screen and publishes each frame to an <see cref="IViewportSink"/> instead
/// of presenting it to a window.
/// </summary>
/// <remarks>
/// <para>
/// Frames are captured from <see cref="Engine.OnDrawUI"/>, which runs at the start of the engine's update:
/// at that point the previous frame is still in the renderer's composite texture, so the capture reads a
/// complete, unmodified frame while the current one has not been drawn yet.
/// </para>
/// <para>
/// The demo scene is a placeholder; swap <see cref="LoadContent"/> for the project/scene loading the
/// desktop editor performs once the web UI can open projects.
/// </para>
/// </remarks>
public sealed class EditorSession : Engine, IDisposable
{
    internal readonly HeadlessBackend _backend;
    internal readonly IViewportSink _sink;
    internal readonly ISceneSnapshotSink? _snapshotSink;
    internal readonly EditorSceneRequest _scene;
    internal readonly EditorCommandDispatcher? _commands;

    /// <summary>The prefab assets' values, kept warm for the snapshot's override diff. The render thread's alone.</summary>
    internal PrefabSourceIndex? _prefabSources;
    internal readonly EditorPlaySession _play;

    internal SceneFrameCapture? _capture;
    internal GameObject? _spinTarget;
    internal float _spinAngle;
    internal volatile bool _stopRequested;
    internal volatile string? _rendererInfo;
    internal volatile string? _selectedAssetPath;
    internal long _frameNumber;
    internal int _session._playRequest = NoPlayRequest;
    internal int _scriptReloadRequested;
    internal int _session._playState;

    internal AssemblyLoadContext _scriptContext = EditorSessionScripts.NewScriptContext();
    internal readonly ProjectScriptWatcher? _scriptWatcher;
    internal readonly List<Type> _scriptTypes = [];
    internal readonly List<Type> _scriptableObjectTypes = [];
    internal IReadOnlyList<ComponentCatalog.Entry> _scriptComponents = [];
    internal volatile string? _session._sceneNotice;

    /// <summary>
    /// The project-relative path of the data asset the inspector has open for editing: the UI writes it,
    /// and the render thread reads it when it takes a snapshot, the way it reads every other UI request.
    /// </summary>
    public string? SelectedAssetPath
    {
        get => Volatile.Read(ref _selectedAssetPath);
        set => Volatile.Write(ref _selectedAssetPath, value);
    }
    internal readonly ViewportCameraController _camera = new();

    internal GameObject? _session._cameraOwner;

    /// <summary>The rotation the camera was left in last frame, so a rotation from anywhere else can be noticed.</summary>
    internal Quaternion _session._cameraRotation;

    /// <summary>Path of a scene the UI asked for, waiting for the next frame. Consumed by <see cref="ApplySceneRequest"/>.</summary>
    internal string? _pendingScenePath;

    /// <summary>Sentinel for "no transport action is waiting"; every <see cref="PlaybackRequest"/> is zero or more.</summary>
    internal const int NoPlayRequest = -1;

    internal EditorSessionScripts ScriptsService { get; }
    internal EditorSessionPlayback PlaybackService { get; }
    internal EditorSessionScene SceneService { get; }
    internal EditorSessionFrame FrameService { get; }
    internal EditorSessionInput InputService { get; }
    internal EditorSessionEditing EditingService { get; }
    internal EditorSessionLifecycle LifecycleService { get; }


    /// <param name="backend">Off-screen rendering backend.</param>
    /// <param name="sink">Receives captured frames and the desired viewport size.</param>
    /// <param name="snapshotSink">Optional receiver of scene snapshots for the UI.</param>
    /// <param name="scene">Project scene to open; the demo scene when omitted.</param>
    /// <param name="commands">Edits to apply each frame, from the UI thread.</param>
    public EditorSession(
        HeadlessBackend backend,
        IViewportSink sink,
        ISceneSnapshotSink? snapshotSink = null,
        EditorSceneRequest? scene = null,
        EditorCommandDispatcher? commands = null)
        : base("Overcore Web Editor", false, backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _snapshotSink = snapshotSink;
        _scene = scene ?? EditorSceneRequest.Demo;
        _commands = commands;

        Exposure = 0.5f;

        // Play mode owns the world: physics and scripts only advance while the transport says so, which is
        // what makes pause and stop possible at all. The scene is still started when it loads, as in a game.
        AutoUpdateScene = false;
        _play = new EditorPlaySession(SceneManager, Logger.Info);

        // Before the first frame, because the first frame reads the scene: a factory that arrives afterwards would
        // be missing from the components the file names.
        ScriptsService = new EditorSessionScripts(this);
        PlaybackService = new EditorSessionPlayback(this);
        SceneService = new EditorSessionScene(this);
        FrameService = new EditorSessionFrame(this);
        InputService = new EditorSessionInput(this);
        EditingService = new EditorSessionEditing(this);
        LifecycleService = new EditorSessionLifecycle(this);

        ScriptsService.LoadProjectScripts();

        if (_commands is not null)
        {
            // A command that writes a C# script attaches it in the same drain, which is only possible if it can ask
            // for a compile first.
            _commands.ReloadScripts = ScriptsService.ReloadProjectScripts;

            // A command that instantiates a prefab reads the asset through the engine's loader, so the
            // factory-built components come back whole.
            _commands.LoadPrefabAsset = SceneLoader.LoadPrefab;
        }

        if (_scene.ProjectRoot is { } projectRoot)
        {
            // Saving a script in another window is the usual way one changes, so the folder is the trigger. What the
            // watcher calls is a *request*: the compile still happens at the top of a frame, on the thread that owns
            // the scene.
            _scriptWatcher = new ProjectScriptWatcher(projectRoot, ScriptsService.OnScriptsChangedOnDisk);
        }

        OnDrawUI = _ =>
        {
            // Everything the UI asked for lands at the top of the frame, before the snapshot below is taken:
            // which scene is open decides what the transport and the edits apply to, so it comes first.
            SceneService.ApplySceneRequest();
            PlaybackService.ApplyPlaybackRequest();
            ScriptsService.ApplyScriptReload();
            EditingService.ExecuteCommands();
            FrameService.CaptureAndPublish();
        };
    }

    /// <summary>Raised after a click in the viewport picked an object or nothing.</summary>
    public event Action<Guid?>? ObjectPicked
    {
        add => EditingService.ObjectPicked += value;
        remove => EditingService.ObjectPicked -= value;
    }

    public string? RendererInfo => EditingService.RendererInfo;
    public string? SceneNotice => EditingService.SceneNotice;

    public void RequestStop() => LifecycleService.RequestStop();
    public void Dispose() => LifecycleService.Dispose();

    public bool RequestPlayback(PlaybackRequest request) => PlaybackService.RequestPlayback(request);
    public EditorPlayState PlayState => PlaybackService.PlayState;

    public bool RequestSceneOpen(string scenePath) => SceneService.RequestSceneOpen(scenePath);

    public IReadOnlyList<Type> ScriptTypes => ScriptsService.ScriptTypes;
    public IReadOnlyList<Type> ScriptableObjectTypes => ScriptsService.ScriptableObjectTypes;
    public IReadOnlyList<ComponentCatalog.Entry> ScriptComponents => ScriptsService.ScriptComponents;
    public bool RequestScriptReload() => ScriptsService.RequestScriptReload();
    public IReadOnlyList<ComponentCatalog.Entry> ReloadProjectScripts() => ScriptsService.ReloadProjectScripts();

    protected override void Update(float deltaTime)
    {
        if (_stopRequested)
        {
            // Dispose GL objects while the context is still current, then end the game loop.
            _capture?.Dispose();
            _capture = null;
            _backend.Close();
            return;
        }

        InputService.HandleViewportClick();
        InputService.UpdateEditorCamera(deltaTime);

        base.Update(deltaTime);

        //Physics, audio and scripts advance only while play is running; a paused or edited scene stands still.
        _play.Tick(deltaTime);

        // Preview selected ParticleSystem in edit mode so VFX tweaks give immediate feedback.
        if (!_play.IsRunning
            && _play.State == EditorPlayState.Editing
            && SceneManager.ActiveScene is { } editScene)
        {
            foreach (GameObject go in editScene.GameObjects)
            {
                if (!go.ActiveInHierarchy)
                {
                    continue;
                }

                foreach (ParticleSystem ps in go.GetComponents<ParticleSystem>())
                {
                    if (ps.Enabled && ps.PlayOnAwake)
                    {
                        ps.Step(deltaTime);
                    }
                }
            }
        }

        if (_spinTarget is null || !_play.IsRunning)
        {
            return;
        }

        _spinAngle += deltaTime * 0.4f;
        _spinTarget.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _spinAngle);
    }
    protected override void LoadContent() => SceneService.LoadSceneContent();
}
