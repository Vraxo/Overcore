using System.Numerics;

namespace Overcore.InputSystem;

[Flags]
public enum GamepadButtons
{
    None = 0, South = 1 << 0, East = 1 << 1, West = 1 << 2, North = 1 << 3,
    LeftShoulder = 1 << 4, RightShoulder = 1 << 5, Select = 1 << 6, Start = 1 << 7,
    Guide = 1 << 8, LeftStick = 1 << 9, RightStick = 1 << 10
}

/// <summary>Standard layout: sticks/dpad use +Y up; triggers are [0,1]. Backend adapters normalize their native conventions.</summary>
public readonly record struct GamepadState(
    Vector2 LeftStick, Vector2 RightStick, Vector2 Dpad,
    float LeftTrigger, float RightTrigger, GamepadButtons Buttons)
{
    public static GamepadState FromBrowser(IReadOnlyList<float> axes, IReadOnlyList<float> buttons)
    {
        float Axis(int index) => index < axes.Count && float.IsFinite(axes[index]) ? Math.Clamp(axes[index], -1, 1) : 0;
        float Button(int index) => index < buttons.Count && float.IsFinite(buttons[index]) ? Math.Clamp(buttons[index], 0, 1) : 0;
        GamepadButtons flags = GamepadButtons.None;
        int[] indices = [0, 1, 2, 3, 4, 5, 8, 9, 16, 10, 11];
        for (int bit = 0; bit < indices.Length; bit++) if (Button(indices[bit]) >= 0.5f) flags |= (GamepadButtons)(1 << bit);
        return new(new(Axis(0), -Axis(1)), new(Axis(2), -Axis(3)),
            new(Button(15) - Button(14), Button(12) - Button(13)), Button(6), Button(7), flags);
    }
}

/// <summary>Connection tracking and change-only state submission shared by native and browser gamepads.
/// Newly connected controllers must return to neutral before their first actuation is accepted.</summary>
public sealed class GamepadDeviceAdapter(InputRuntime runtime) : IDisposable
{
    private sealed class Entry(InputDevice device)
    {
        public InputDevice Device { get; } = device;
        public GamepadState? Last;
        public bool WaitingForNeutral = true;
    }
    private readonly Dictionary<int, Entry> _devices = [];
    private bool _disposed;
    public InputDevice? GetDevice(int sourceId) => _devices.TryGetValue(sourceId, out var entry) ? entry.Device : null;

    public void Submit(int sourceId, string name, GamepadState state, double? time = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // A browser/GLFW slot can be reused for a different controller between polls.
        if (_devices.TryGetValue(sourceId, out var previous) && previous.Device.Name != name) Remove(sourceId, time);
        if (!_devices.TryGetValue(sourceId, out var entry))
        {
            entry = new(runtime.AddDevice(InputDeviceLayout.Gamepad, name));
            _devices.Add(sourceId, entry);
        }
        state = state with
        {
            LeftStick = Sanitize(state.LeftStick), RightStick = Sanitize(state.RightStick), Dpad = Sanitize(state.Dpad),
            LeftTrigger = Sanitize(new Vector2(state.LeftTrigger, 0)).X, RightTrigger = Sanitize(new Vector2(state.RightTrigger, 0)).X
        };
        state = state with { LeftTrigger = MathF.Max(0, state.LeftTrigger), RightTrigger = MathF.Max(0, state.RightTrigger) };
        if (entry.WaitingForNeutral)
        {
            if (state.LeftStick.LengthSquared() <= 0.0225f && state.RightStick.LengthSquared() <= 0.0225f
                && state.Dpad == Vector2.Zero && state.LeftTrigger <= 0.15f && state.RightTrigger <= 0.15f && state.Buttons == GamepadButtons.None)
                entry.WaitingForNeutral = false;
            else state = default;
        }
        if (entry.Last == state) return;
        double timestamp = time ?? runtime.CurrentTime;
        void Axis(string control, Vector2 value, Vector2? previous)
        {
            if (previous != value) runtime.QueueStateEvent(entry.Device, control, Sanitize(value), timestamp);
        }
        Axis("leftStick", state.LeftStick, entry.Last?.LeftStick);
        Axis("rightStick", state.RightStick, entry.Last?.RightStick);
        Axis("dpad", state.Dpad, entry.Last?.Dpad);
        Axis("leftTrigger", new(Math.Clamp(state.LeftTrigger, 0, 1), 0), entry.Last is { } lastLeft ? new(lastLeft.LeftTrigger, 0) : null);
        Axis("rightTrigger", new(Math.Clamp(state.RightTrigger, 0, 1), 0), entry.Last is { } lastRight ? new(lastRight.RightTrigger, 0) : null);
        string[] names = ["buttonSouth", "buttonEast", "buttonWest", "buttonNorth", "leftShoulder", "rightShoulder", "select", "start", "guide", "leftStickPress", "rightStickPress"];
        for (int bit = 0; bit < names.Length; bit++)
        {
            GamepadButtons flag = (GamepadButtons)(1 << bit);
            bool down = (state.Buttons & flag) != 0;
            if (entry.Last is null || ((entry.Last.Value.Buttons & flag) != 0) != down)
                runtime.QueueStateEvent(entry.Device, names[bit], down ? 1 : 0, timestamp);
        }
        entry.Last = state;
    }

    private static Vector2 Sanitize(Vector2 value) => new(
        float.IsFinite(value.X) ? Math.Clamp(value.X, -1, 1) : 0,
        float.IsFinite(value.Y) ? Math.Clamp(value.Y, -1, 1) : 0);

    public void Remove(int sourceId, double? time = null)
    {
        if (_devices.Remove(sourceId, out var entry) && entry.Device.Connected) runtime.RemoveDevice(entry.Device, time);
    }

    public void Retain(IReadOnlySet<int> connected, double? time = null)
    {
        foreach (int id in _devices.Keys.ToArray()) if (!connected.Contains(id)) Remove(id, time);
    }
    public void Dispose()
    {
        if (_disposed) return;
        foreach (int id in _devices.Keys.ToArray()) Remove(id);
        _disposed = true;
    }
}
