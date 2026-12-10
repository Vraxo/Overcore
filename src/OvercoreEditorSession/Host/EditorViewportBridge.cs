using Overcore;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Rendering.Headless;
using System.Net.WebSockets;

namespace OvercoreEditorSession.Host;

/// <summary>Bridges browser viewport traffic to the render thread and exposes the current viewport state.</summary>
internal sealed class EditorViewportBridge : IViewportSink, IViewportInputSink, ISceneSnapshotSink
{
    private const int MinimumViewport = 32;
    private const int MaximumViewportWidth = 2560;
    private const int MaximumViewportHeight = 1600;

    private readonly int _targetFrameRate;
    private ViewerConnection? _activeConnection;
    private int _width;
    private int _height;
    private int _showGrid = 1;
    private int _lookDragging;
    private int _lookReported;
    private SceneSnapshot? _latestScene;

    public EditorViewportBridge(EditorSessionOptions options)
    {
        _targetFrameRate = options.TargetFrameRate;
        _width = options.Width;
        _height = options.Height;
    }

    public (int Width, int Height) ViewportSize => (Volatile.Read(ref _width), Volatile.Read(ref _height));
    public bool ShowGrid
    {
        get => Volatile.Read(ref _showGrid) != 0;
        set => Volatile.Write(ref _showGrid, value ? 1 : 0);
    }
    public bool LookDragging => Volatile.Read(ref _lookDragging) != 0;
    public SceneSnapshot? LatestScene => Volatile.Read(ref _latestScene);

    public ViewerConnection CreateConnection(WebSocket socket)
    {
        (int width, int height) = ViewportSize;
        string greeting = ViewportProtocol.CreateGreeting(width, height, _targetFrameRate);
        ViewerConnection connection = new(socket, this, greeting);

        ViewerConnection? previous = Interlocked.Exchange(ref _activeConnection, connection);
        if (previous is not null)
        {
            // One editor window at a time: drop the old client instead of sharing the render loop.
            _ = previous.DisposeAsync().AsTask();
        }

        return connection;
    }

    public void Disconnect() => Interlocked.Exchange(ref _activeConnection, null);

    public void PublishScene(SceneSnapshot snapshot) => Volatile.Write(ref _latestScene, snapshot);

    public void PublishFrame(ReadOnlySpan<byte> rgba, int width, int height, long sequence)
    {
        ViewerConnection? connection = Volatile.Read(ref _activeConnection);
        if (connection is not null)
        {
            connection.PublishFrame(rgba, width, height, (int)(sequence & 0x7FFFFFFF));
        }
    }

    public void Resize(int width, int height)
    {
        Volatile.Write(ref _width, Math.Clamp(width, MinimumViewport, MaximumViewportWidth));
        Volatile.Write(ref _height, Math.Clamp(height, MinimumViewport, MaximumViewportHeight));
    }

    public void KeyChanged(string code, bool isDown)
    {
        if (BrowserKeyMap.TryMapKey(code, out Key key))
        {
            HeadlessInput.SetKey(key, isDown);
        }
    }

    public void GamepadChanged(int index, string name, float[] axes, float[] buttons, bool connected) =>
        HeadlessInput.SetGamepad(index, name, Overcore.InputSystem.GamepadState.FromBrowser(axes, buttons), connected);

    public void GamepadsDisconnected() => HeadlessInput.DisconnectGamepads();
    public void TextInput(string text) => HeadlessInput.TypeText(text);

    public void MouseButtonChanged(int button, bool isDown)
    {
        if (BrowserKeyMap.TryMapMouseButton(button, out MouseButton mapped))
        {
            HeadlessInput.SetMouseButton(mapped, isDown);
        }
    }

    public void MouseMoved(float deltaX, float deltaY) => HeadlessInput.MoveMouse(deltaX, deltaY);
    public void MouseMovedTo(float x, float y) => HeadlessInput.SetMousePosition(x, y);
    public void Wheel(float x, float y) => HeadlessInput.AddMouseWheel(x, y);
    public void MouseLockChanged(bool locked) => HeadlessInput.SetMouseLocked(locked);

    public void FocusLost()
    {
        // The look flag deliberately survives this. A pointer capture can take the focus with it, and a drag that
        // ended there would stop the camera the moment the capture succeeded; with no movement arriving, a flag
        // left set moves nothing anyway.
        HeadlessInput.Reset();
    }

    public void PageLog(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            Logger.Info($"[web-editor] page: {text}");
        }
    }

    public void LookChanged(bool isDown)
    {
        Interlocked.Exchange(ref _lookDragging, isDown ? 1 : 0);
        // Said once per session: a viewport that receives no drags at all and one whose drags are being dropped
        // elsewhere look the same from the outside, and one line in the console tells them apart.
        if (isDown && Interlocked.Exchange(ref _lookReported, 1) == 0)
        {
            Logger.Info("[web-editor] A look drag reached the render thread.");
        }
    }
}
