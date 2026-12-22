using Overcore;
using Overcore.Addressables;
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

internal sealed class EditorSessionScene
{
    private readonly EditorSession _session;
    internal EditorSessionScene(EditorSession session) { _session = session; }


    /// <summary>
    /// Asks the render thread to open a scene file in place of the one that is open. Safe from any thread; the
    /// switch happens at the top of the next frame, which is the only place the scene may change.
    /// </summary>
    /// <param name="scenePath">Absolute path of the file to open.</param>
    /// <returns>False when the session is already shutting down and the request will be ignored.</returns>
    public bool RequestSceneOpen(string scenePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scenePath);

        if (_session._stopRequested)
        {
            return false;
        }

        Interlocked.Exchange(ref _session._pendingScenePath, scenePath);

        return true;
    }

    /// <summary>Opens the scene the UI asked for, if one is waiting. Runs on the render thread, before the frame.</summary>
    internal void ApplySceneRequest()
    {
        string? path = Interlocked.Exchange(ref _session._pendingScenePath, null);

        if (path is not null)
        {
            SwitchScene(path);
        }
    }


    /// <inheritdoc />
    internal void LoadSceneContent()
    {
        global::Overcore.InputSystem.InputSystem.Default.SetGameInputEnabled(false);
        _session._rendererInfo = EditorSessionFrame.DescribeRenderer();

        _session.ResourceManager.LoadInitialAssets();

        (Scene scene, string? notice) = OpenRequestedScene();
        _session._sceneNotice = notice;
        _session.SceneManager.OpenScene(scene);

        // Only the built-in demo spins, and only while play is running; a project's objects must sit exactly
        // where they were authored.
        _session._spinTarget = scene.GameObjects.FirstOrDefault(gameObject => gameObject.Name == "Cube")
            is { } cube && _session._scene.ProjectRoot is null ? cube : null;
    }

    /// <summary>
    /// Loads the project's start scene, or the demo scene when no project is open. The file is opened as it is,
    /// empty included; only a file that is not a scene at all falls back to the demo scene, and either way what
    /// happened comes back as a notice for the UI.
    /// </summary>
    internal (Scene Scene, string? Notice) OpenRequestedScene()
    {
        if (_session._scene.IsJointsDemo)
        {
            return (new Scene(string.Empty, Overcore.Components.JointDemoScene.Create(_session.ResourceManager)), null);
        }

        if (_session._scene.ProjectRoot is null || string.IsNullOrEmpty(_session._scene.ScenePath))
        {
            return (DemoScene.Create(_session.ResourceManager), null);
        }

        // The notices name the file rather than the project: it is the file's contents being explained.
        string fileName = Path.GetFileName(_session._scene.ScenePath);

        if (string.IsNullOrEmpty(fileName))
        {
            fileName = _session._scene.DisplayName;
        }

        SceneRead? read;

        try
        {
            read = ReadSceneFile(_session._scene.ScenePath, out string failure);

            if (read is null)
            {
                Logger.Warning($"[web-editor] '{_session._scene.ScenePath}' {failure}; showing the demo scene.");

                return (DemoScene.Create(_session.ResourceManager),
                    $"{fileName} {failure}, so the demo scene is open instead.");
            }
        }
        catch (Exception exception)
        {
            Logger.Error(
                $"[web-editor] Could not open '{_session._scene.ScenePath}': {exception.Message}; showing the demo scene.");

            return (DemoScene.Create(_session.ResourceManager),
                $"{fileName} could not be opened, so the demo scene is showing.");
        }

        SceneRead scene = read.Value;

        if (scene.WasEmpty)
        {
            Logger.Info(
                $"[web-editor] '{_session._scene.ScenePath}' has no objects yet; opened it empty" +
                (scene.AddedCamera ? " with a camera the editor added." : "."));
        }
        else
        {
            Logger.Info($"[web-editor] Opened '{_session._scene.DisplayName}' ({scene.Scene.GameObjects.Count} objects).");
        }

        return (scene.Scene, NoticeFor(fileName, scene));
    }

    /// <summary>What reading a scene file produced.</summary>
    /// <param name="Scene">The scene, with a camera added when the file had none.</param>
    /// <param name="WasEmpty">The file parsed as a scene and described no objects at all.</param>
    /// <param name="AddedCamera">The editor had to add a camera so the viewport can draw.</param>
    internal readonly record struct SceneRead(Scene Scene, bool WasEmpty, bool AddedCamera);

    /// <summary>
    /// Reads a scene file as it is — empty included, no fallback — and adds a camera when it has none. The file's
    /// own contents decide everything else.
    /// </summary>
    /// <param name="path">Absolute path of the scene file.</param>
    /// <param name="failure">Why the file could not be used, when _session returns null.</param>
    /// <returns>The scene, or null when the file is not there or is not a scene.</returns>
    internal SceneRead? ReadSceneFile(string path, out string failure)
    {
        failure = string.Empty;

        AssetHandle<string>? sceneBundleHandle = null;
        if (_session._scene.ProjectRoot is { } projectRoot)
        {
            // Asset paths in the scene are relative to the project, and a packaged project keeps them in
            // Assets.pak or split bundles, so both have to be pointed at the project folder first.
            ProjectFiles.ProjectRoot = projectRoot;
            ProjectFiles.Initialize(projectRoot);
            _session.AssetService.Initialize(projectRoot);
            _session.AssetService.ResourceManager = _session.ResourceManager;
            _session.AssetService.SceneManager = _session.SceneManager;

            // For split-bundle builds, acquire the scene's bundle and its dependency closure before
            // SceneLoader reads the scene and its references. Loose projects fall through to disk.
            string relative = Path.GetRelativePath(projectRoot, path).Replace('\\', '/');
            try
            {
                sceneBundleHandle = _session.AssetService.LoadTextAsync(relative).GetAwaiter().GetResult();
            }
            catch (FileNotFoundException)
            {
            }
        }

        List<GameObject> objects;
        try
        {
            objects = _session.SceneLoader.LoadScene(path);
        }
        finally
        {
            sceneBundleHandle?.Release();
        }

        // An empty scene and a file that is not a scene both load as no objects, and they are not the same
        // thing: the first is a project with nothing in it yet, the second is a broken start scene.
        SceneFileKind kind = objects.Count == 0 ? Inspect(path) : SceneFileKind.Scene;

        if (kind != SceneFileKind.Scene)
        {
            failure = kind == SceneFileKind.Missing ? "could not be found" : "is not a scene";
            return null;
        }

        Scene scene = new(path, objects);
        bool addedCamera = EnsureCamera(scene);

        return new SceneRead(scene, objects.Count == 0, addedCamera);
    }

    /// <summary>
    /// What a scene needs to say for itself, or null when it opened exactly as it is on disk. The tree shows what
    /// the session holds, so a camera the editor added is said out loud rather than left to be discovered.
    /// </summary>
    internal static string? NoticeFor(string fileName, SceneRead read)
    {
        if (read.WasEmpty)
        {
            return $"{fileName} has no objects yet." +
                (read.AddedCamera ? " The editor added a camera so the viewport can draw." : string.Empty);
        }

        return read.AddedCamera
            ? "The scene has no camera, so the editor added one at the default view."
            : null;
    }

    /// <summary>
    /// Replaces the open scene with the one in a file, keeping the session — the viewport, the port, the panels —
    /// as it is. The old scene is closed, play goes back to editing, and the undo stack is dropped, because its
    /// commands name objects of the scene that has just gone.
    /// </summary>
    /// <remarks>
    /// A file that cannot be used leaves the open scene alone and says why in the hierarchy. Unlike a session's
    /// first scene, there is nothing to fall back to: the demo scene would be a second surprise on top of a
    /// file that failed.
    /// </remarks>
    internal void SwitchScene(string path)
    {
        string fileName = Path.GetFileName(path);

        if (string.IsNullOrEmpty(fileName))
        {
            fileName = path;
        }

        // The file is read first: a switch that cannot happen must not also cost the user their play state.
        SceneRead? read;

        try
        {
            read = ReadSceneFile(path, out string failure);

            if (read is null)
            {
                Logger.Warning($"[web-editor] '{path}' {failure}; keeping the open scene.");
                _session._sceneNotice = $"{fileName} {failure}, so the open scene is still showing.";
                return;
            }
        }
        catch (Exception exception)
        {
            Logger.Error($"[web-editor] Could not open '{path}': {exception.Message}; keeping the open scene.");
            _session._sceneNotice = $"{fileName} could not be opened: {exception.Message}";
            return;
        }

        // Stop while the old scene is still the active one: the play session puts its snapshot back into the scene
        // it captured it from, and that scene is about to go.
        if (_session._play.Apply(PlaybackRequest.Stop))
        {
            Volatile.Write(ref _session._playState, (int)_session._play.State);
        }

        SceneRead loaded = read.Value;
        Scene? previous = _session.SceneManager.ActiveScene;

        _session.SceneManager.OpenScene(loaded.Scene);

        try
        {
            // The scene is started exactly as a session starts the scene it opens, so its scripts and physics are
            // in the same state afterwards.
            _session.SceneManager.Start();
        }
        catch (Exception exception)
        {
            // A script that throws on start is the script's failure, not the file's: the scene stays open and the
            // console says what happened.
            Logger.Error($"[web-editor] A script threw while '{fileName}' started: {exception.Message}");
        }

        if (previous is not null)
        {
            _session.SceneManager.CloseScene(previous);
        }

        _session._commands?.History.Clear();
        _session._spinTarget = null;
        _session._sceneNotice = NoticeFor(fileName, loaded);

        Logger.Info($"[web-editor] Opened '{fileName}' ({loaded.Scene.GameObjects.Count} objects).");
    }

    /// <summary>
    /// What a scene file that loaded as no objects actually is: a scene with nothing in it yet
    /// (<c>GameObjects: []</c>, which is what a new project's start scene is), something else entirely, or a
    /// file that is not there at all. The parser that answers it is the one the content browser previews scenes
    /// with, so a tile and the hierarchy cannot disagree about whether a file is a scene.
    /// </summary>
    internal static SceneFileKind Inspect(string path)
    {
        string? text;

        try
        {
            // The project may keep its scenes in Assets.pak, so they are read the way the loader reads them.
            using Stream? stream = ProjectFiles.Open(path);

            if (stream is null)
            {
                return SceneFileKind.Missing;
            }

            using StreamReader reader = new(stream);
            text = reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return SceneFileKind.Missing;
        }

        return SceneThumbnail.Parse(text) is null ? SceneFileKind.NotAScene : SceneFileKind.Scene;
    }

    /// <summary>What a start scene turned out to be when loading it produced no objects.</summary>
    internal enum SceneFileKind
    {
        /// <summary>A scene, even if it has no objects in it yet.</summary>
        Scene,

        /// <summary>A file that parses, but not as a scene.</summary>
        NotAScene,

        /// <summary>No such file, or it could not be opened.</summary>
        Missing
    }

    /// <summary>
    /// Adds a camera to a scene that has none. A new project's start scene is empty, and the renderer needs
    /// a camera to draw anything at all.
    /// </summary>
    /// <returns>True when a camera had to be added, so the caller can say so.</returns>
    internal static bool EnsureCamera(Scene scene)
    {
        if (scene.MainCamera is not null)
        {
            return false;
        }

        // The same camera a new scene starts with, so a repaired scene and a new one look alike.
        scene.AddGameObject(SceneTemplate.CreateCamera());
        scene.FindMainComponents();

        Logger.Warning("[web-editor] The scene has no camera; added one at the default view.");

        return true;
    }
}
