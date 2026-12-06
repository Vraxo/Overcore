using System.Numerics;
using System.Text.Json;

namespace Overcore.InputSystem;

/// <summary>
/// Bounded input recording, with initial device state and relative timestamps. Replay feeds the same event queue
/// as hardware. It reproduces input, not the determinism of physics, scripts or the rest of a game.
/// </summary>
public sealed class InputEventTrace : IDisposable
{
    private InputRuntime? _runtime;
    private double _start;
    public int Version { get; set; } = 1;
    public List<DeviceRecord> Devices { get; set; } = [];
    public List<EventRecord> Events { get; set; } = [];
    public bool Truncated { get; set; }
    public int Capacity { get; set; } = 100_000;

    public static InputEventTrace Record(InputRuntime runtime, int capacity = 100_000)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        InputEventTrace trace = new() { _runtime = runtime, _start = runtime.Time, Capacity = capacity };
        foreach (InputDevice device in runtime.Devices.Where(device => device.Connected))
        {
            trace.AddDevice(device);
            foreach ((string control, Vector2 value) in device.State)
                trace.RecordEvent(new(device.Id, control, value, runtime.Time));
        }
        runtime.EventProcessed += trace.RecordEvent;
        runtime.DeviceChanged += trace.OnDeviceChanged;
        return trace;
    }

    private void AddDevice(InputDevice device)
    {
        if (Devices.All(item => item.Id != device.Id)) Devices.Add(new() { Id = device.Id, Layout = device.Layout, Name = device.Name });
    }
    private void OnDeviceChanged(InputDevice device, InputDeviceChange change)
    {
        if (change == InputDeviceChange.Added) AddDevice(device);
    }
    private void RecordEvent(InputStateEvent input)
    {
        if (Events.Count >= Capacity) { Truncated = true; return; }
        Events.Add(new()
        {
            DeviceId = input.DeviceId, Control = input.Control, X = input.Value.X, Y = input.Value.Y,
            Time = Math.Max(0, input.Time - _start), Kind = input.Kind
        });
    }

    public void Stop()
    {
        if (_runtime is null) return;
        _runtime.EventProcessed -= RecordEvent;
        _runtime.DeviceChanged -= OnDeviceChanged;
        _runtime = null;
    }

    /// <summary>Queues the trace on a fresh runtime and returns recorded-ID to playback-device mapping.</summary>
    public IReadOnlyDictionary<int, InputDevice> Replay(InputRuntime runtime, double startTime = 0)
    {
        Validate();
        if (!double.IsFinite(startTime) || startTime < runtime.Time) throw new ArgumentOutOfRangeException(nameof(startTime));
        Dictionary<int, InputDevice> devices = [];
        bool keyboardUsed = false, mouseUsed = false;
        foreach (DeviceRecord source in Devices)
        {
            InputDevice device;
            if (source.Layout == InputDeviceLayout.Keyboard && !keyboardUsed) { device = runtime.Keyboard; keyboardUsed = true; }
            else if (source.Layout == InputDeviceLayout.Mouse && !mouseUsed) { device = runtime.Mouse; mouseUsed = true; }
            else device = runtime.AddDevice(source.Layout, source.Name);
            devices.Add(source.Id, device);
        }
        foreach (EventRecord input in Events)
        {
            double time = startTime + input.Time;
            if (input.Kind == InputEventKind.ResetAll) { runtime.Reset(time); continue; }
            InputDevice device = devices[input.DeviceId];
            switch (input.Kind)
            {
                case InputEventKind.Reset: runtime.ResetDevice(device, time); break;
                case InputEventKind.Disconnect: runtime.RemoveDevice(device, time); break;
                case InputEventKind.Button: runtime.QueueButtonEvent(device, input.Control, input.X > 0, time); break;
                case InputEventKind.Delta: runtime.QueueDeltaEvent(device, input.Control, new Vector2(input.X, input.Y), time); break;
                default: runtime.QueueStateEvent(device, input.Control, new Vector2(input.X, input.Y), time); break;
            }
        }
        return devices;
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    public static InputEventTrace FromJson(string json)
    {
        InputEventTrace trace = JsonSerializer.Deserialize<InputEventTrace>(json) ?? throw new FormatException("Empty input trace.");
        trace.Validate();
        return trace;
    }

    private void Validate()
    {
        if (Version != 1 || Devices is null || Events is null || Capacity <= 0) throw new FormatException("Invalid input trace.");
        HashSet<int> ids = [];
        foreach (DeviceRecord device in Devices)
            if (device.Id <= 0 || !ids.Add(device.Id) || !Enum.IsDefined(device.Layout)) throw new FormatException("Invalid trace device.");
        foreach (EventRecord input in Events)
        {
            if ((input.Kind == InputEventKind.ResetAll ? input.DeviceId != 0 : !ids.Contains(input.DeviceId)) || !double.IsFinite(input.Time) || input.Time < 0
                || !float.IsFinite(input.X) || !float.IsFinite(input.Y) || !Enum.IsDefined(input.Kind)
                || (input.Kind is InputEventKind.State or InputEventKind.Delta or InputEventKind.Button && string.IsNullOrWhiteSpace(input.Control))
                || (input.Kind == InputEventKind.Button && (input.Y != 0 || input.X is not (0 or 1))))
                throw new FormatException("Invalid trace event.");
        }
    }

    public sealed class DeviceRecord
    {
        public int Id { get; set; }
        public InputDeviceLayout Layout { get; set; }
        public string Name { get; set; } = "";
    }
    public sealed class EventRecord
    {
        public int DeviceId { get; set; }
        public string Control { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public double Time { get; set; }
        public InputEventKind Kind { get; set; }
    }
    public void Dispose() => Stop();
}
