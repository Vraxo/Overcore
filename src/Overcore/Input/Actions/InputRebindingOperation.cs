using System.Numerics;

namespace Overcore.InputSystem;

/// <summary>
/// Captures a newly actuated control, ignoring controls held at Start and noisy pointer motion.
/// Temporarily disables only the target action, restores its enable state, and requires neutral before reuse.
/// Dispose/cancel always removes the runtime subscription.
/// </summary>
public sealed class InputRebindingOperation : IDisposable
{
    private readonly InputAction _action;
    private readonly Guid _bindingId;
    private readonly InputRuntime _runtime;
    private readonly HashSet<(int, string)> _heldAtStart = [];
    private bool _resume;
    private bool _disposed;
    private double _startedAt;
    public bool IsStarted { get; private set; }
    public bool IsCompleted { get; private set; }
    public bool IsCanceled { get; private set; }
    public InputDeviceLayout? ExpectedDevice { get; set; }
    public string CancelPath { get; set; } = "<Keyboard>/escape";
    public double Timeout { get; set; } = 10;
    public float MagnitudeThreshold { get; set; } = 0.5f;
    public HashSet<string> ExcludedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public InputControl? SelectedControl { get; private set; }
    public event Action<InputRebindingOperation>? Completed;
    public event Action<InputRebindingOperation>? Canceled;

    internal InputRebindingOperation(InputAction action, Guid bindingId, InputRuntime runtime)
    {
        if (!action.Bindings.Any(binding => (binding.Id == bindingId && binding.Composite == InputCompositeType.None)
            || binding.Parts.Any(part => part.Id == bindingId)))
            throw new ArgumentException("Choose a simple binding or a composite part.", nameof(bindingId));
        _action = action; _bindingId = bindingId; _runtime = runtime;
    }

    public InputRebindingOperation Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(_runtime.IsDisposed, _runtime);
        if (IsStarted) throw new InvalidOperationException("A rebinding operation can only start once.");
        if (_action.RebindingOperation is not null) throw new InvalidOperationException("This action is already being rebound.");
        if (_action.Runtime is { } runtime && runtime != _runtime) throw new InvalidOperationException("The action belongs to another runtime.");
        if (!double.IsFinite(Timeout) || Timeout <= 0 || !float.IsFinite(MagnitudeThreshold) || MagnitudeThreshold <= 0)
            throw new InvalidOperationException("Rebinding timeout and threshold must be positive.");
        _ = InputControlPath.Normalize(CancelPath);
        foreach (string excluded in ExcludedPaths) _ = InputControlPath.Normalize(excluded);
        if (ExpectedDevice is { } layout && !Enum.IsDefined(layout)) throw new InvalidOperationException("Invalid expected device layout.");
        _resume = _action.Enabled;
        _action.Disable();
        _action.RebindingOperation = this;
        _startedAt = _runtime.Time;
        foreach (InputDevice device in _runtime.Devices.Where(device => device.Connected))
            foreach ((string name, Vector2 value) in device.State)
                if (!device.IsNeutral(name, value)) _heldAtStart.Add((device.Id, name));
        IsStarted = true;
        _runtime.Register(this);
        return this;
    }

    internal void Observe(InputControl control, Vector2 value, double time)
    {
        if (!IsStarted || IsCompleted || IsCanceled) return;
        if (time - _startedAt >= Timeout) { Cancel(); return; }
        var key = (control.Device.Id, control.Name);
        if (_heldAtStart.Contains(key))
        {
            if (control.Device.IsNeutral(control.Name, value)) _heldAtStart.Remove(key);
            return;
        }
        if (value.LengthSquared() < MagnitudeThreshold * MagnitudeThreshold) return;
        if (string.Equals(InputControlPath.Normalize(CancelPath), control.Path, StringComparison.OrdinalIgnoreCase)) { Cancel(); return; }
        if ((_action.Map?.Devices is { } devices && !devices.Contains(control.Device.Id))
            || (ExpectedDevice is { } layout && control.Device.Layout != layout)
            || ExcludedPaths.Any(path => string.Equals(InputControlPath.Normalize(path), control.Path, StringComparison.OrdinalIgnoreCase))) return;
        if (control.Device.Layout == InputDeviceLayout.Mouse && control.Name is "position" or "delta" or "scroll") return;
        bool part = _action.Bindings.Any(binding => binding.Parts.Any(item => item.Id == _bindingId));
        bool vectorControl = control.Name is "leftstick" or "rightstick" or "dpad";
        if (_action.ValueType == InputValueType.Vector2 && !part && !vectorControl) return;
        if ((_action.ValueType == InputValueType.Axis || part) && vectorControl)
        {
            if (_action.Type == InputActionType.Button) return;
            control = control with { Name = control.Name + (MathF.Abs(value.X) >= MathF.Abs(value.Y) ? "/x" : "/y") };
        }
        SelectedControl = control;
        _action.ApplyBindingOverride(_bindingId, control.Path);
        IsCompleted = true;
        Finish();
        InputRuntime.InvokeSafely(Completed, this);
    }

    internal void Tick(double time)
    {
        if (IsStarted && !IsCompleted && !IsCanceled && time - _startedAt >= Timeout) Cancel();
    }

    public void Cancel()
    {
        if (!IsStarted || IsCompleted || IsCanceled) return;
        IsCanceled = true;
        Finish();
        InputRuntime.InvokeSafely(Canceled, this);
    }

    internal void CancelForDisable() { _resume = false; Cancel(); }

    private void Finish()
    {
        _runtime.Unregister(this);
        _action.RebindingOperation = null;
        if (_resume)
        {
            _action.Enable(_runtime);
            _action.WaitForNeutral();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Cancel();
        Completed = null; Canceled = null;
        _disposed = true;
    }
}
