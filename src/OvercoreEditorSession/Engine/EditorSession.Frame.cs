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

public sealed partial class EditorSession : Engine, IDisposable
{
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

        HandleViewportClick();
        UpdateEditorCamera(deltaTime);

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

    private static string DescribeRenderer()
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

    private void CaptureAndPublish()
    {
        _frameNumber++;
        PublishSceneSnapshot();

        OpenTKRenderer? renderer = _backend.OpenGLRenderer;

        if (renderer is null)
        {
            return;
        }

        (int width, int height) = _sink.ViewportSize;
        renderer.UIInputEnabled = _play.State == EditorPlayState.Playing;

        // The viewport's own options are the UI's to change and the renderer's to draw: the toggle is read here,
        // before this frame is drawn, so the picture and the tick in the menu agree.
        renderer.ShowGrid = _sink.ShowGrid;

        // The renderer takes its off-screen path only when a viewport size was set for the frame, and the
        // capture buffer must match the composite texture it reads from.
        _backend.SetViewportSize(width, height);

        _capture ??= new SceneFrameCapture(width, height);

        if (!_capture.TryCapture(renderer.GetSceneTextureHandle(), width, height, out SceneFrame frame))
        {
            return;
        }

        _sink.PublishFrame(frame.Pixels, frame.Width, frame.Height, frame.Sequence);
    }

    /// <summary>
    /// Copies the hierarchy into an immutable snapshot every few frames. Snapshots are cheap relative to a
    /// frame, but a UI cannot use more than a handful per second, so this deliberately throttles.
    /// </summary>
    private void PublishSceneSnapshot()
    {
        if (_snapshotSink is null || _frameNumber % 15 != 0)
        {
            return;
        }

        // The prefab assets' values ride along in the snapshot, so the inspector can show what has drifted
        // from its source without ever reading a file on the UI thread.
        _prefabSources ??= new PrefabSourceIndex(SceneLoader.LoadPrefab, _scene.ProjectRoot);

        // The selected data asset rides along the same way: its values are read here, on the thread that
        // owns the instance the edit commands write into, so the inspector never reflects over it.
        ScriptableObjectSnapshot? selectedAsset = null;
        if (SelectedAssetPath is { } assetPath && _scene.ProjectRoot is { } assetRoot)
        {
            selectedAsset = ScriptableObjectAsset.FromPath(assetPath, assetRoot).Load() is { } asset
                ? ScriptableObjectSnapshotBuilder.Build(asset, assetPath)
                : null;
        }

        _snapshotSink.PublishScene(
            SceneSnapshotBuilder.Build(SceneManager.ActiveScene, _frameNumber, DateTimeOffset.UtcNow, _prefabSources,
                SelectedAssetPath, selectedAsset));
    }
}
