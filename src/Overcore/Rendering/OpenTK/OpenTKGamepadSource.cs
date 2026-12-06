using System.Numerics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Overcore.InputSystem;
using GamepadState = Overcore.InputSystem.GamepadState;

namespace Overcore.Rendering.OpenTK;

/// <summary>GLFW's standard gamepad mapping (not vendor-specific raw joystick axis numbers).</summary>
internal sealed class OpenTKGamepadSource : IDisposable
{
    private readonly GamepadDeviceAdapter _adapter = new(global::Overcore.InputSystem.InputSystem.Default);

    public unsafe void Poll()
    {
        HashSet<int> connected = [];
        for (int index = 0; index < 16; index++)
        {
            if (!GLFW.JoystickIsGamepad(index) || !GLFW.GetGamepadState(index, out var native)) continue;
            connected.Add(index);
            GamepadButtons buttons = GamepadButtons.None;
            for (int bit = 0; bit < 11; bit++) if (native.Buttons[bit] != 0) buttons |= (GamepadButtons)(1 << bit);
            Vector2 dpad = new((native.Buttons[12] != 0 ? 1 : 0) - (native.Buttons[14] != 0 ? 1 : 0),
                (native.Buttons[11] != 0 ? 1 : 0) - (native.Buttons[13] != 0 ? 1 : 0));
            GamepadState state = new(new(native.Axes[0], -native.Axes[1]), new(native.Axes[2], -native.Axes[3]),
                dpad, (native.Axes[4] + 1) * 0.5f, (native.Axes[5] + 1) * 0.5f, buttons);
            _adapter.Submit(index, GLFW.GetGamepadName(index) ?? $"Gamepad {index + 1}", state);
        }
        _adapter.Retain(connected);
    }
    public void Dispose() => _adapter.Dispose();
}
