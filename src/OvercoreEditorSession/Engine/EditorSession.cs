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
public sealed partial class EditorSession : Engine, IDisposable
{
    private readonly HeadlessBackend _backend;
    private readonly IViewportSink _sink;
    private readonly ISceneSnapshotSink? _snapshotSink;
    private readonly EditorSceneRequest _scene;
    private readonly EditorCommandDispatcher? _commands;

    /// <summary>The prefab assets' values, kept warm for the snapshot's override diff. The render thread's alone.</summary>
    private PrefabSourceIndex? _prefabSources;
    private readonly EditorPlaySession _play;

    private SceneFrameCapture? _capture;
    private GameObject? _spinTarget;
    private float _spinAngle;
    private volatile bool _stopRequested;
    private volatile string? _rendererInfo;
    private volatile string? _selectedAssetPath;
    private long _frameNumber;
    private int _playRequest = NoPlayRequest;
    private int _scriptReloadRequested;
    private int _playState;

    private AssemblyLoadContext _scriptContext = NewScriptContext();
    private readonly ProjectScriptWatcher? _scriptWatcher;
    private readonly List<Type> _scriptTypes = [];
    private readonly List<Type> _scriptableObjectTypes = [];
    private IReadOnlyList<ComponentCatalog.Entry> _scriptComponents = [];
    private volatile string? _sceneNotice;

    /// <summary>
    /// The project-relative path of the data asset the inspector has open for editing: the UI writes it,
    /// and the render thread reads it when it takes a snapshot, the way it reads every other UI request.
    /// </summary>
    public string? SelectedAssetPath
    {
        get => Volatile.Read(ref _selectedAssetPath);
        set => Volatile.Write(ref _selectedAssetPath, value);
    }
    private readonly ViewportCameraController _camera = new();

    private GameObject? _cameraOwner;

    /// <summary>The rotation the camera was left in last frame, so a rotation from anywhere else can be noticed.</summary>
    private Quaternion _cameraRotation;

    /// <summary>Path of a scene the UI asked for, waiting for the next frame. Consumed by <see cref="ApplySceneRequest"/>.</summary>
    private string? _pendingScenePath;

    /// <summary>Sentinel for "no transport action is waiting"; every <see cref="PlaybackRequest"/> is zero or more.</summary>
    private const int NoPlayRequest = -1;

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
        LoadProjectScripts();

        if (_commands is not null)
        {
            // A command that writes a C# script attaches it in the same drain, which is only possible if it can ask
            // for a compile first.
            _commands.ReloadScripts = ReloadProjectScripts;

            // A command that instantiates a prefab reads the asset through the engine's loader, so the
            // factory-built components come back whole.
            _commands.LoadPrefabAsset = SceneLoader.LoadPrefab;
        }

        if (_scene.ProjectRoot is { } projectRoot)
        {
            // Saving a script in another window is the usual way one changes, so the folder is the trigger. What the
            // watcher calls is a *request*: the compile still happens at the top of a frame, on the thread that owns
            // the scene.
            _scriptWatcher = new ProjectScriptWatcher(projectRoot, OnScriptsChangedOnDisk);
        }

        OnDrawUI = _ =>
        {
            // Everything the UI asked for lands at the top of the frame, before the snapshot below is taken:
            // which scene is open decides what the transport and the edits apply to, so it comes first.
            ApplySceneRequest();
            ApplyPlaybackRequest();
            ApplyScriptReload();
            ExecuteCommands();
            CaptureAndPublish();
        };
    }
}
