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

internal sealed class EditorSessionFrame
{
    private readonly EditorSession _session;
    internal EditorSessionFrame(EditorSession session) { _session = session; }

    internal static string DescribeRenderer()
    {
        try
        {
            string renderer = GL.GetString(StringName.Renderer) ?? "unknown renderer";
            string vendor = GL.GetString(StringName.Vendor) ?? "unknown vendor";
            string version = GL.GetString(StringName.Version) ?? "unknown version";
            return $"{renderer} ({vendor}) · GL {version}";
        }
        catch (Exception)
        {
            return "renderer details unavailable";
        }
    }

    internal void CaptureAndPublish()
    {
        _session._frameNumber++;
        PublishSceneSnapshot();

        OpenTKRenderer? renderer = _session._backend.OpenGLRenderer;

        if (renderer is null)
        {
            return;
        }

        (int width, int height) = _session._sink.ViewportSize;
        renderer.UIInputEnabled = _session._play.State == EditorPlayState.Playing;

        // The viewport's own options are the UI's to change and the renderer's to draw: the toggle is read here,
        // before _session frame is drawn, so the picture and the tick in the menu agree.
        renderer.ShowGrid = _session._sink.ShowGrid;

        // The renderer takes its off-screen path only when a viewport size was set for the frame, and the
        // capture buffer must match the composite texture it reads from.
        _session._backend.SetViewportSize(width, height);

        _session._capture ??= new SceneFrameCapture(width, height);

        if (!_session._capture.TryCapture(renderer.GetSceneTextureHandle(), width, height, out SceneFrame frame))
        {
            return;
        }

        _session._sink.PublishFrame(frame.Pixels, frame.Width, frame.Height, frame.Sequence);
    }

    /// <summary>
    /// Copies the hierarchy into an immutable snapshot every few frames. Snapshots are cheap relative to a
    /// frame, but a UI cannot use more than a handful per second, so _session deliberately throttles.
    /// </summary>
    internal void PublishSceneSnapshot()
    {
        if (_session._snapshotSink is null || _session._frameNumber % 15 != 0)
        {
            return;
        }

        // The prefab assets' values ride along in the snapshot, so the inspector can show what has drifted
        // from its source without ever reading a file on the UI thread.
        _session._prefabSources ??= new PrefabSourceIndex(_session.SceneLoader.LoadPrefab, _session._scene.ProjectRoot);

        // The selected data asset rides along the same way: its values are read here, on the thread that
        // owns the instance the edit commands write into, so the inspector never reflects over it.
        ScriptableObjectSnapshot? selectedAsset = null;
        if (_session.SelectedAssetPath is { } assetPath && _session._scene.ProjectRoot is { } assetRoot)
        {
            selectedAsset = ScriptableObjectAsset.FromPath(assetPath, assetRoot).Load() is { } asset
                ? ScriptableObjectSnapshotBuilder.Build(asset, assetPath)
                : null;
        }

        _session._snapshotSink.PublishScene(
            SceneSnapshotBuilder.Build(_session.SceneManager.ActiveScene, _session._frameNumber, DateTimeOffset.UtcNow, _session._prefabSources,
                _session.SelectedAssetPath, selectedAsset));
    }
}
