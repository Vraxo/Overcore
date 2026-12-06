using Overcore.RenderingInterface;
using System.Numerics;
using Veldrid;
using Veldrid.Sdl2;
using Veldrid.StartupUtilities;
using System.Runtime.InteropServices;

namespace Overcore.Core;

public class GameWindow : IGameWindow
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SDLTextInputAction();

    private static readonly Lazy<SDLTextInputAction> s_startTextInput = new(() => Sdl2Native.LoadFunction<SDLTextInputAction>("SDL_StartTextInput"));
    private static readonly Lazy<SDLTextInputAction> s_stopTextInput = new(() => Sdl2Native.LoadFunction<SDLTextInputAction>("SDL_StopTextInput"));

    public Sdl2Window SdlWindow { get; }
    private readonly Vector2 _windowCenter;
    private GraphicsDevice _graphicsDevice;
    private readonly Overcore.InputSystem.SdlGamepadSource _gamepads = new();

    public bool Exists => SdlWindow.Exists;
    public float Width => SdlWindow.Width;
    public float Height => SdlWindow.Height;
    public event Action Resized;

    public Func<bool> IsViewportActive { get; set; } = () => false;

    public bool IsMouseLocked
    {
        get => Input.IsMouseLocked;
        set
        {
            Input.IsMouseLocked = value;
            Sdl2Native.SDL_ShowCursor(Input.IsMouseLocked ? 0 : 1);
            if (Input.IsMouseLocked)
            {
                Sdl2Native.SDL_WarpMouseInWindow(SdlWindow.SdlWindowHandle, (int)_windowCenter.X, (int)_windowCenter.Y);
            }
        }
    }

    public GameWindow(string title, int width, int height, bool startWithMouseLocked)
    {
        WindowCreateInfo windowCI = new()
        {
            X = 100,
            Y = 100,
            WindowWidth = width,
            WindowHeight = height,
            WindowTitle = title
        };

        SdlWindow = VeldridStartup.CreateWindow(ref windowCI);
        s_startTextInput.Value();
        SdlWindow.Resized += () => Resized?.Invoke();
        _windowCenter = new Vector2(SdlWindow.Width / 2f, SdlWindow.Height / 2f);

        SubscribeToEvents();

        IsMouseLocked = startWithMouseLocked;
        Input.ClearState();
    }

    private void SubscribeToEvents()
    {
        SdlWindow.KeyDown += e => { if (!e.Repeat) Input.SetKeyState(VeldridKeyMapper.ToEngineKey(e.Key), true); };
        SdlWindow.KeyUp += (e) => Input.SetKeyState(VeldridKeyMapper.ToEngineKey(e.Key), false);
        SdlWindow.MouseDown += (e) => Input.SetMouseButtonState(VeldridKeyMapper.ToEngineButton(e.MouseButton), true);
        SdlWindow.MouseUp += (e) => Input.SetMouseButtonState(VeldridKeyMapper.ToEngineButton(e.MouseButton), false);
        SdlWindow.MouseMove += OnMouseMove;
        SdlWindow.FocusLost += () => Input.ClearState();
    }

    public void SetGraphicsDevice(GraphicsDevice gd)
    {
        _graphicsDevice = gd;
    }

    private void OnMouseMove(MouseMoveEventArgs e)
    {
        Input.SetMousePosition(e.MousePosition);
        if (IsMouseLocked)
        {
            Input.SetMouseDelta(e.MousePosition - _windowCenter);
        }
    }

    public void ProcessEvents()
    {
        Input.FrameStarted();
        InputSnapshot inputSnapshot = SdlWindow.PumpEvents();
        if (inputSnapshot.KeyCharPresses.Count > 0)
        {
            Input.AddTextInput(new string(inputSnapshot.KeyCharPresses.ToArray()));
        }

        Input.SetMouseWheelDelta(new Vector2(0, inputSnapshot.WheelDelta));
        if (SdlWindow.Focused) _gamepads.Poll();
        global::Overcore.InputSystem.InputSystem.Update();

        if (Input.WasKeyPressed(Key.Escape))
        {
            IsMouseLocked = !IsMouseLocked;
        }

        if (IsMouseLocked && SdlWindow.Exists)
        {
            Sdl2Native.SDL_WarpMouseInWindow(SdlWindow.SdlWindowHandle, (int)_windowCenter.X, (int)_windowCenter.Y);
        }
    }

    public void SwapBuffers()
    {
        _graphicsDevice?.SwapBuffers();
    }

    public void Dispose()
    {
        _gamepads.Dispose();
        Input.ClearState();
        if (!SdlWindow.Exists)
        {
            return;
        }

        s_stopTextInput.Value();
        SdlWindow.Close();
    }
}