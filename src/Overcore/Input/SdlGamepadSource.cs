using System.Numerics;
using System.Runtime.InteropServices;
using Overcore.Core.Logging;
using Veldrid.Sdl2;

namespace Overcore.InputSystem;

/// <summary>SDL2 standard GameController mapping for the Veldrid host. SDL owns vendor mapping and hot-plug discovery.</summary>
internal sealed class SdlGamepadSource : IDisposable
{
    private readonly GamepadDeviceAdapter _adapter = new(global::Overcore.InputSystem.InputSystem.Default);
    private readonly Dictionary<int, (IntPtr Handle, string Name)> _open = [];
    private Api? _api;
    private bool _attempted;

    public void Poll()
    {
        if (!_attempted)
        {
            _attempted = true;
            try
            {
                _api = new Api();
                if (_api.Init(0x2000) != 0) _api = null; // SDL_INIT_GAMECONTROLLER; balanced by QuitSubSystem.
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or TypeInitializationException)
            {
                Logger.Warning($"[Input] SDL gamepads are unavailable: {exception.Message}");
            }
        }
        if (_api is null) return;
        _api.Update();
        foreach (var (id, entry) in _open.ToArray())
        {
            if (_api.Attached(entry.Handle) != 0) continue;
            _api.Close(entry.Handle);
            _open.Remove(id);
            _adapter.Remove(id);
        }
        for (int index = 0; index < _api.Count(); index++)
        {
            if (_api.IsController(index) == 0) continue;
            int id = _api.InstanceId(index);
            if (id < 0 || _open.ContainsKey(id)) continue;
            IntPtr handle = _api.Open(index);
            if (handle != IntPtr.Zero) _open.Add(id, (handle, Marshal.PtrToStringUTF8(_api.Name(handle)) ?? "SDL Gamepad"));
        }
        foreach (var (id, entry) in _open)
        {
            float Axis(int axis) => Math.Clamp(_api.Axis(entry.Handle, axis) / 32767f, -1, 1);
            int Button(int button) => _api.Button(entry.Handle, button) != 0 ? 1 : 0;
            int[] buttons = [0, 1, 2, 3, 9, 10, 4, 6, 5, 7, 8];
            GamepadButtons flags = GamepadButtons.None;
            for (int bit = 0; bit < buttons.Length; bit++) if (Button(buttons[bit]) != 0) flags |= (GamepadButtons)(1 << bit);
            _adapter.Submit(id, entry.Name, new(new(Axis(0), -Axis(1)), new(Axis(2), -Axis(3)),
                new(Button(14) - Button(13), Button(11) - Button(12)), MathF.Max(0, Axis(4)), MathF.Max(0, Axis(5)), flags));
        }
    }

    public void Dispose()
    {
        if (_api is null) return;
        foreach (var entry in _open.Values) _api.Close(entry.Handle);
        _open.Clear(); _adapter.Dispose();
        _api.Quit(0x2000);
        _api = null;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitFn(uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void QuitFn(uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CountFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IndexFn(int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr OpenFn(int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr NameFn(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AttachedFn(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ButtonFn(IntPtr handle, int button);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate short AxisFn(IntPtr handle, int axis);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CloseFn(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UpdateFn();
    private sealed class Api
    {
        // Veldrid returns null for a missing SDL export rather than throwing. Fail this optional adapter cleanly.
        private static T Load<T>(string name) where T : Delegate => Sdl2Native.LoadFunction<T>(name)
            ?? throw new EntryPointNotFoundException(name);
        public readonly InitFn Init = Load<InitFn>("SDL_InitSubSystem");
        public readonly QuitFn Quit = Load<QuitFn>("SDL_QuitSubSystem");
        public readonly CountFn Count = Load<CountFn>("SDL_NumJoysticks");
        public readonly IndexFn IsController = Load<IndexFn>("SDL_IsGameController");
        public readonly IndexFn InstanceId = Load<IndexFn>("SDL_JoystickGetDeviceInstanceID");
        public readonly OpenFn Open = Load<OpenFn>("SDL_GameControllerOpen");
        public readonly NameFn Name = Load<NameFn>("SDL_GameControllerName");
        public readonly AttachedFn Attached = Load<AttachedFn>("SDL_GameControllerGetAttached");
        public readonly ButtonFn Button = Load<ButtonFn>("SDL_GameControllerGetButton");
        public readonly AxisFn Axis = Load<AxisFn>("SDL_GameControllerGetAxis");
        public readonly CloseFn Close = Load<CloseFn>("SDL_GameControllerClose");
        public readonly UpdateFn Update = Load<UpdateFn>("SDL_GameControllerUpdate");
    }
}
