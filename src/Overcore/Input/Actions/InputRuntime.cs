using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Overcore.Core.Logging;

namespace Overcore.InputSystem;

public enum InputEventKind { State, Delta, Reset, Disconnect, ResetAll, Button }

/// <summary>A timestamped, backend-neutral event. Times are unscaled seconds on its runtime's clock.</summary>
public readonly record struct InputStateEvent(
    int DeviceId, string Control, Vector2 Value, double Time, InputEventKind Kind = InputEventKind.State);

/// <summary>
/// Owns devices, event buffering and enabled actions. QueueStateEvent is thread-safe; device/action configuration
/// and Update belong to one engine thread. Create an independent runtime for tests, tools or replay.
/// </summary>
public sealed class InputRuntime : IDisposable
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<InputDevice> _devices = [];
    private readonly List<InputAction> _actions = [];
    private readonly ConcurrentQueue<(InputStateEvent Event, long Sequence)> _incoming = new();
    private readonly List<(InputStateEvent Event, long Sequence)> _pending = [];
    private readonly HashSet<(int Device, string Control)> _blocked = [];
    private readonly HashSet<object> _textFocusOwners = [];
    private readonly List<InputRebindingOperation> _rebindings = [];
    private long _sequence;
    private int _nextDeviceId;
    private bool _updating;
    private bool _disposed;

    public InputDevice Keyboard { get; }
    public InputDevice Mouse { get; }
    public IReadOnlyList<InputDevice> Devices => _devices;
    public IReadOnlyList<InputAction> EnabledActions => _actions;
    public double Time { get; private set; }
    public double CurrentTime => Math.Max(Time, _clock.Elapsed.TotalSeconds);
    public long UpdateCount { get; private set; }
    public bool IsInFixedUpdate { get; private set; }
    public bool GameInputEnabled { get; private set; } = true;
    public bool TextInputFocused => _textFocusOwners.Count > 0;
    internal bool IsDisposed => _disposed;
    public event Action<InputDevice, InputDeviceChange>? DeviceChanged;
    public event Action<InputStateEvent>? EventProcessed;
    public event Action<InputControl>? DeviceActivity;

    public InputRuntime()
    {
        Keyboard = AddDevice(InputDeviceLayout.Keyboard, "Keyboard");
        Mouse = AddDevice(InputDeviceLayout.Mouse, "Mouse");
    }

    public InputDevice AddDevice(InputDeviceLayout layout, string? name = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Enum.IsDefined(layout)) throw new ArgumentOutOfRangeException(nameof(layout));
        InputDevice device = new(this, ++_nextDeviceId, layout, name ?? layout.ToString());
        _devices.Add(device);
        InvokeSafely(DeviceChanged, device, InputDeviceChange.Added);
        return device;
    }

    public void RemoveDevice(InputDevice device, double? time = null) =>
        Queue(device, "", Vector2.Zero, time, InputEventKind.Disconnect);

    public void ResetDevice(InputDevice device, double? time = null) =>
        Queue(device, "", Vector2.Zero, time, InputEventKind.Reset);

    /// <summary>Focus loss: cancel actions without inventing release edges. Held controls must return to neutral.</summary>
    public void Reset(double? time = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        double timestamp = time ?? CurrentTime;
        if (!double.IsFinite(timestamp) || timestamp < 0) throw new ArgumentOutOfRangeException(nameof(time));
        _incoming.Enqueue((new(0, "", Vector2.Zero, timestamp, InputEventKind.ResetAll), Interlocked.Increment(ref _sequence)));
    }

    public void QueueStateEvent(InputDevice device, string control, float value, double? time = null) =>
        QueueStateEvent(device, control, new Vector2(value, 0), time);

    public void QueueStateEvent(InputDevice device, string control, Vector2 value, double? time = null) =>
        Queue(device, control, value, time, InputEventKind.State);

    public void QueueDeltaEvent(InputDevice device, string control, Vector2 delta, double? time = null) =>
        Queue(device, control, delta, time, InputEventKind.Delta);

    /// <summary>
    /// An actual non-repeat key/mouse button edge, as opposed to a held-state snapshot. A fresh down edge can
    /// follow a release outside the window, so it clears a focus-loss neutral gate. Hosts must discard key repeats.
    /// Polling adapters should use QueueStateEvent instead, to prevent held controls becoming new presses.
    /// </summary>
    public void QueueButtonEvent(InputDevice device, string control, bool down, double? time = null) =>
        Queue(device, control, new Vector2(down ? 1 : 0, 0), time, InputEventKind.Button);

    private void Queue(InputDevice device, string control, Vector2 value, double? time, InputEventKind kind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(device);
        if (device.Runtime != this) throw new ArgumentException("This device belongs to a different runtime.", nameof(device));
        double timestamp = time ?? CurrentTime;
        if (!double.IsFinite(timestamp) || timestamp < 0) throw new ArgumentOutOfRangeException(nameof(time));
        if (!InputValues.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        string normalized = InputControlPath.NormalizeControl(device.Layout, control);
        if (kind is InputEventKind.State or InputEventKind.Delta or InputEventKind.Button && string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("A state event needs a control name.", nameof(control));
        _incoming.Enqueue((new(device.Id, normalized, value, timestamp, kind), Interlocked.Increment(ref _sequence)));
    }

    /// <summary>
    /// Resolves every event in timestamp/arrival order, including down+up between frames, then advances timers.
    /// Future events remain buffered. Late events are applied at the current time, never backwards.
    /// </summary>
    public void Update(double? time = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        double now = time ?? CurrentTime;
        if (!double.IsFinite(now) || now < Time) throw new ArgumentOutOfRangeException(nameof(time), "Input time must be monotonic.");
        if (_updating || IsInFixedUpdate) throw new InvalidOperationException("Input updates cannot be nested or run inside a fixed step.");
        _updating = true;
        try
        {
            UpdateCount++;
            foreach (InputAction action in _actions.ToArray()) action.BeginUpdate();
            // Relative controls belong to one dynamic input update, unlike absolute pointer position and sticks.
            foreach (InputDevice device in _devices.Where(device => device.Connected && device.Layout == InputDeviceLayout.Mouse))
            {
                device.SetValue("delta", Vector2.Zero);
                device.SetValue("scroll", Vector2.Zero);
            }
            Evaluate(Time);
            while (_incoming.TryDequeue(out var queued)) _pending.Add(queued);
            _pending.Sort((a, b) =>
            {
                int order = a.Event.Time.CompareTo(b.Event.Time);
                return order != 0 ? order : a.Sequence.CompareTo(b.Sequence);
            });
            int consumed = 0;
            while (consumed < _pending.Count && _pending[consumed].Event.Time <= now)
            {
                InputStateEvent input = _pending[consumed++].Event;
                double eventTime = Math.Max(Time, input.Time);
                Time = eventTime;
                foreach (InputAction action in _actions.ToArray()) action.Tick(eventTime);
                Process(input with { Time = eventTime });
            }
            if (consumed > 0) _pending.RemoveRange(0, consumed);
            Time = now;
            Evaluate(now);
            foreach (InputRebindingOperation operation in _rebindings.ToArray()) operation.Tick(now);
        }
        finally { _updating = false; }
    }

    private void Process(InputStateEvent input)
    {
        if (input.Kind == InputEventKind.ResetAll)
        {
            // Clear all physical state atomically. Sequential device resets could hand a held action to another
            // controller and briefly perform it during focus loss before that second controller was reset.
            _textFocusOwners.Clear();
            foreach (InputDevice resetDevice in _devices.Where(device => device.Connected))
            {
                foreach ((string control, Vector2 value) in resetDevice.State)
                    if (resetDevice.NeedsNeutralAfterReset(control) && !resetDevice.IsNeutral(control, value)) _blocked.Add((resetDevice.Id, control));
                resetDevice.Clear();
            }
            foreach (InputAction action in _actions.ToArray()) action.Reset(input.Time);
            foreach (InputRebindingOperation operation in _rebindings.ToArray()) operation.Cancel();
            foreach (InputDevice resetDevice in _devices.ToArray().Where(device => device.Connected))
                InvokeSafely(DeviceChanged, resetDevice, InputDeviceChange.Reset);
            InvokeSafely(EventProcessed, input);
            return;
        }
        InputDevice? device = _devices.FirstOrDefault(device => device.Id == input.DeviceId);
        if (device is null || !device.Connected) return;
        bool reset = input.Kind is InputEventKind.Reset or InputEventKind.Disconnect;
        if (reset)
        {
            foreach ((string control, Vector2 value) in device.State)
                if (device.NeedsNeutralAfterReset(control) && !device.IsNeutral(control, value)) _blocked.Add((device.Id, control));
            device.Clear();
            foreach (InputAction action in _actions.ToArray().Where(action => action.ActiveControl?.Device == device)) action.Reset(input.Time);
            if (input.Kind == InputEventKind.Disconnect)
            {
                device.Connected = false;
                _devices.Remove(device);
                _blocked.RemoveWhere(item => item.Device == device.Id);
            }
            Evaluate(input.Time, physicalEdges: false);
            InvokeSafely(DeviceChanged, device, input.Kind == InputEventKind.Disconnect ? InputDeviceChange.Removed : InputDeviceChange.Reset);
        }
        else
        {
            var key = (device.Id, input.Control);
            if (input.Kind == InputEventKind.Button && input.Value.X > 0) _blocked.Remove(key);
            if (_blocked.Contains(key))
            {
                if (device.IsNeutral(input.Control, input.Value)) _blocked.Remove(key);
            }
            else
            {
                Vector2 value = input.Kind == InputEventKind.Delta ? device.ReadValue(input.Control) + input.Value : input.Value;
                device.SetValue(input.Control, value);
                if (value.LengthSquared() >= 0.25f && !(device.Layout == InputDeviceLayout.Mouse && input.Control == "position"))
                    InvokeSafely(DeviceActivity, new InputControl(device, input.Control));
                foreach (InputRebindingOperation operation in _rebindings.ToArray())
                    operation.Observe(new InputControl(device, input.Control), value, input.Time);
                Evaluate(input.Time);
            }
        }
        InvokeSafely(EventProcessed, input);
    }

    private void Evaluate(double time, bool physicalEdges = true)
    {
        foreach (InputAction action in _actions.ToArray())
            if (action.Runtime == this) action.Evaluate(time, physicalEdges);
    }

    internal (Vector2 Value, InputControl? Control) ReadBinding(string path, InputActionMap? map)
    {
        if (!InputControlPath.TryParse(path, out InputDeviceLayout layout, out string name)
            || (!GameInputEnabled && map?.Context != InputActionContext.Always)
            || (TextInputFocused && map?.Context == InputActionContext.Gameplay)) return (Vector2.Zero, null);
        Vector2 strongest = Vector2.Zero;
        InputControl? source = null;
        foreach (InputDevice device in _devices)
        {
            if (!device.Connected || device.Layout != layout || (map?.Devices is { } ids && !ids.Contains(device.Id))) continue;
            Vector2 value = device.ReadValue(name);
            if (value.LengthSquared() > strongest.LengthSquared())
            {
                strongest = value;
                source = new InputControl(device, name);
            }
        }
        return (strongest, source);
    }

    /// <summary>Editor transport gate. Always-context tool maps keep working; gameplay callbacks cannot run while editing/paused.</summary>
    public void SetGameInputEnabled(bool enabled)
    {
        if (GameInputEnabled == enabled) return;
        GameInputEnabled = enabled;
        foreach (InputAction action in _actions.ToArray().Where(action => action.Map?.Context != InputActionContext.Always))
        {
            action.Reset(Time);
            action.WaitForNeutral();
        }
    }

    /// <summary>Text focus is a lease, so one UI surface cannot release another surface's focus.</summary>
    public void SetTextInputFocus(object owner, bool focused)
    {
        ArgumentNullException.ThrowIfNull(owner);
        bool wasFocused = TextInputFocused;
        if (focused) _textFocusOwners.Add(owner); else _textFocusOwners.Remove(owner);
        if (wasFocused == TextInputFocused) return;
        foreach (InputAction action in _actions.ToArray().Where(action => action.Map?.Context == InputActionContext.Gameplay))
        {
            action.Reset(Time);
            action.WaitForNeutral();
        }
    }

    /// <summary>
    /// Publishes edges accumulated since the previous fixed step, once. Multiple dynamic frames with no physics
    /// do not lose a tap; multiple physics steps in one frame do not repeat it. Values remain the latest state.
    /// </summary>
    public void BeginFixedUpdate()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsInFixedUpdate || _updating) throw new InvalidOperationException("Fixed input steps cannot be nested.");
        IsInFixedUpdate = true;
        foreach (InputAction action in _actions.ToArray()) action.PublishFixedEdges();
    }

    public void EndFixedUpdate() => IsInFixedUpdate = false;
    internal void Register(InputAction action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_actions.Contains(action)) _actions.Add(action);
    }
    internal void Unregister(InputAction action) => _actions.Remove(action);
    internal void Register(InputRebindingOperation operation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _rebindings.Add(operation);
    }
    internal void Unregister(InputRebindingOperation operation) => _rebindings.Remove(operation);

    internal static void InvokeSafely<T>(Action<T>? handlers, T value)
    {
        if (handlers is null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(value); }
            catch (Exception exception) { Logger.Error($"[Input] Callback failed: {exception}"); }
        }
    }

    internal static void InvokeSafely<T1, T2>(Action<T1, T2>? handlers, T1 first, T2 second)
    {
        if (handlers is null) return;
        foreach (Action<T1, T2> handler in handlers.GetInvocationList())
        {
            try { handler(first, second); }
            catch (Exception exception) { Logger.Error($"[Input] Callback failed: {exception}"); }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (InputRebindingOperation operation in _rebindings.ToArray()) { operation.CancelForDisable(); operation.Dispose(); }
        foreach (InputAction action in _actions.ToArray()) action.Disable();
        _actions.Clear();
        _incoming.Clear(); _pending.Clear(); _blocked.Clear(); _textFocusOwners.Clear();
        foreach (InputDevice device in _devices) { device.Clear(); device.Connected = false; }
        DeviceChanged = null; EventProcessed = null; DeviceActivity = null;
    }
}
