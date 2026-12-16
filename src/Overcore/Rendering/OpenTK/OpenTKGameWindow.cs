using Overcore.RenderingInterface;
using ImGuiNET;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTKKey = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using OTKGameWindow = OpenTK.Windowing.Desktop.GameWindow;

namespace Overcore.Rendering.OpenTK;

public class OpenTKGameWindow : IGameWindow
{
    internal readonly OTKGameWindow _window;
    private Vector2 _lastMousePos;
    private ImGuiController _imGuiController;
    private readonly OpenTKGamepadSource _gamepads = new();

    public bool Exists => _window.Exists && !_window.IsExiting;
    public float Width => _window.ClientSize.X;
    public float Height => _window.ClientSize.Y;
    public event Action Resized;

    public Func<bool> IsViewportActive { get; set; } = () => false;

    public unsafe IntPtr Handle => (IntPtr)_window.WindowPtr;

    public bool IsMouseLocked
    {
        get => Input.IsMouseLocked;
        set => Input.IsMouseLocked = value;
    }

    public OpenTKGameWindow(string title, int width, int height, bool startWithMouseLocked)
    {
        var gameWindowSettings = GameWindowSettings.Default;
        var nativeWindowSettings = new NativeWindowSettings()
        {
            ClientSize = new Vector2i(width, height),
            Title = title,
            NumberOfSamples = 4,
            StencilBits = 8,
            AlphaBits = 8
        };
        _window = new OTKGameWindow(gameWindowSettings, nativeWindowSettings);
        Input.ReadClipboard = () => _window.ClipboardString;
        Input.WriteClipboard = text => _window.ClipboardString = text;

        _window.Load += OnLoad;
        _window.Resize += OnResize;
        _window.KeyDown += OnKeyDown;
        _window.KeyUp += OnKeyUp;
        _window.MouseDown += OnMouseDown;
        _window.MouseUp += OnMouseUp;
        _window.MouseMove += OnMouseMove;
        _window.TextInput += OnTextInput;
        _window.MouseWheel += OnMouseWheel;
        _window.FocusedChanged += e =>
        {
            _lastMousePos = new Vector2(_window.MouseState.X, _window.MouseState.Y);
            if (!e.IsFocused) Input.ClearState();
        };
        Input.OnLockStateChanged += OnLockStateChanged;

        _window.MakeCurrent();

        IsMouseLocked = startWithMouseLocked;
    }

    private void OnLockStateChanged(bool locked)
    {
        _window.CursorState = locked
            ? CursorState.Grabbed
            : CursorState.Normal;
    }

    public void SetImGuiController(ImGuiController controller)
    {
        _imGuiController = controller;
    }

    private void OnLoad()
    {
        Input.ClearState();
        _lastMousePos = new Vector2(_window.MouseState.X, _window.MouseState.Y);
    }

    private void OnResize(ResizeEventArgs obj)
    {
        _imGuiController?.WindowResized(obj.Width, obj.Height);
        Resized?.Invoke();
        GL.Viewport(0, 0, obj.Width, obj.Height);
    }

    public void ProcessEvents()
    {
        Input.FrameStarted();
        _window.ProcessEvents(0);
        global::Overcore.InputSystem.InputSystem.Default.SetTextInputFocus(this,
            _imGuiController is not null && ImGui.GetIO().WantTextInput && !(IsViewportActive?.Invoke() ?? false));
        if (_window.IsFocused) _gamepads.Poll();
        global::Overcore.InputSystem.InputSystem.Update();
    }

    public void SwapBuffers()
    {
        _window.SwapBuffers();
    }

    private void OnMouseMove(MouseMoveEventArgs e)
    {
        var currentPos = new Vector2(e.X, e.Y);
        _imGuiController?.MouseMove(currentPos);
        Input.SetMousePosition(new System.Numerics.Vector2(currentPos.X, currentPos.Y));

        // If ImGui wants the mouse, we suppress input unless the mouse is locked for gameplay.
        // In locked mode, we prioritize the game receiving raw deltas (e.g. for camera control).
        bool mouseLocked = Input.IsMouseLocked;

        if (!mouseLocked && ImGui.GetIO().WantCaptureMouse && !Input.IsMouseButtonDown(MouseButton.Right))
        {
            _lastMousePos = currentPos;
            return;
        }

        // Always calculate delta. Scripts/Controllers are responsible for deciding when to use it
        // (e.g., checking for Right Mouse Button or IsMouseLocked).
        var deltaX = currentPos.X - _lastMousePos.X;
        var deltaY = currentPos.Y - _lastMousePos.Y;
        var delta = new System.Numerics.Vector2(deltaX, deltaY);
        Input.SetMouseDelta(Input.MouseDelta + delta);

        if (Input.IsMouseButtonDown(MouseButton.Right))
        {
            // Optional: You could still have special handling here if needed,
            // but the general delta is now set above.
        }

        _lastMousePos = currentPos;
    }

    private void OnMouseDown(MouseButtonEventArgs e)
    {
        bool wantCapture = ImGui.GetIO().WantCaptureMouse;
        _imGuiController?.MouseButton(e.Button, true);

        bool pointerOverViewport = IsViewportActive?.Invoke() ?? false;
        if (e.Button == global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left
            && wantCapture
            && !pointerOverViewport)
        {
            return;
        }

        if (e.Button == global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right)
        {
            _lastMousePos = new Vector2(_window.MouseState.X, _window.MouseState.Y);
        }

        Input.SetMouseButtonState(MapButton(e.Button), true);
    }

    private void OnMouseUp(MouseButtonEventArgs e)
    {
        bool wantCapture = ImGui.GetIO().WantCaptureMouse;
        _imGuiController?.MouseButton(e.Button, false);

        bool pointerOverViewport = IsViewportActive?.Invoke() ?? false;
        bool wasForwarded = Input.IsMouseButtonDown(MapButton(e.Button));
        if (e.Button == global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left
            && wantCapture
            && !pointerOverViewport
            && !wasForwarded)
        {
            return;
        }

        Input.SetMouseButtonState(MapButton(e.Button), false);
    }

    private void OnKeyDown(KeyboardKeyEventArgs e)
    {
        _imGuiController?.KeyEvent(e.Key, e.IsRepeat, true);
        if (e.IsRepeat) return; // Text repeat arrives separately; a held key is not a new physical press.
        if (ImGui.GetIO().WantCaptureKeyboard && !(IsViewportActive?.Invoke() ?? false))
        {
            return;
        }

        Input.SetKeyState(MapKey(e.Key), true);
    }

    private void OnKeyUp(KeyboardKeyEventArgs e)
    {
        _imGuiController?.KeyEvent(e.Key, e.IsRepeat, false);
        // A release must reach the engine even if focus moved into the inspector after its press.
        Input.SetKeyState(MapKey(e.Key), false);
    }

    private void OnTextInput(TextInputEventArgs e)
    {
        _imGuiController?.PressChar((char)e.Unicode);
        if (!ImGui.GetIO().WantCaptureKeyboard || (IsViewportActive?.Invoke() ?? false))
        {
            Input.AddTextInput((int)e.Unicode);
        }
    }

    private void OnMouseWheel(MouseWheelEventArgs e)
    {
        // Fix: MouseScroll is a static method, so it must be called on the type ImGuiController.
        _imGuiController?.MouseWheel(new Vector2(e.OffsetX, e.OffsetY));

        bool ignoreImGui = IsViewportActive?.Invoke() ?? false;

        if (ImGui.GetIO().WantCaptureMouse && !ignoreImGui)
        {
            return;
        }

        Input.SetMouseWheelDelta(Input.MouseWheelDelta + new System.Numerics.Vector2(e.OffsetX, e.OffsetY));
    }

    public void Dispose()
    {
        Input.OnLockStateChanged -= OnLockStateChanged;
        Input.ReadClipboard = null;
        Input.WriteClipboard = null;
        _gamepads.Dispose();
        global::Overcore.InputSystem.InputSystem.Default.SetTextInputFocus(this, false);
        Input.ClearState();
        _window?.Dispose();
    }

    private static MouseButton MapButton(global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton button)
    {
        return button switch
        {
            global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Left => Overcore.MouseButton.Left,
            global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Right => Overcore.MouseButton.Right,
            global::OpenTK.Windowing.GraphicsLibraryFramework.MouseButton.Middle => Overcore.MouseButton.Middle,
            _ => (int)button is >= 3 and <= 7 ? (MouseButton)((int)MouseButton.Button1 + (int)button - 3) : MouseButton.LastButton
        };
    }

    private static Key MapKey(OpenTKKey key)
    {
        // GLFW's stable key codes cover the whole keyboard; the old hand-picked switch dropped most keys.
        int code = (int)key;
        if (code is >= 65 and <= 90) return (Key)((int)Key.A + code - 65);
        if (code is >= 48 and <= 57) return (Key)((int)Key.Number0 + code - 48);
        if (code is >= 290 and <= 314) return (Key)((int)Key.F1 + code - 290);
        if (code is >= 320 and <= 329) return (Key)((int)Key.Keypad0 + code - 320);
        return code switch
        {
            32 => Key.Space, 39 => Key.Quote, 44 => Key.Comma, 45 => Key.Minus, 46 => Key.Period, 47 => Key.Slash,
            59 => Key.Semicolon, 61 => Key.Plus, 91 => Key.BracketLeft, 92 => Key.BackSlash, 93 => Key.BracketRight, 96 => Key.Tilde,
            256 => Key.Escape, 257 => Key.Enter, 258 => Key.Tab, 259 => Key.BackSpace, 260 => Key.Insert, 261 => Key.Delete,
            262 => Key.Right, 263 => Key.Left, 264 => Key.Down, 265 => Key.Up, 266 => Key.PageUp, 267 => Key.PageDown,
            268 => Key.Home, 269 => Key.End, 280 => Key.CapsLock, 281 => Key.ScrollLock, 282 => Key.NumLock,
            283 => Key.PrintScreen, 284 => Key.Pause, 330 => Key.KeypadDecimal, 331 => Key.KeypadDivide,
            332 => Key.KeypadMultiply, 333 => Key.KeypadSubtract, 334 => Key.KeypadAdd, 335 => Key.KeypadEnter,
            340 => Key.ShiftLeft, 341 => Key.ControlLeft, 342 => Key.AltLeft, 343 => Key.WinLeft,
            344 => Key.ShiftRight, 345 => Key.ControlRight, 346 => Key.AltRight, 347 => Key.WinRight, 348 => Key.Menu,
            _ => Key.Unknown
        };
    }
}
