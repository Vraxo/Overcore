using System.Numerics;

namespace Overcore.InputSystem;

/// <summary>
/// A semantic input operation. The strongest eligible binding wins (authored order breaks ties).
/// Callbacks run on the runtime's Update thread. Button interactions use unscaled event time.
/// </summary>
public sealed class InputAction : IDisposable
{
    private readonly List<InputBinding> _bindings = [];
    private Vector2 _value;
    private bool _pressed;
    private bool _inProgress;
    private bool _interactionPerformed;
    private bool _tapDown;
    private int _tapCount;
    private double _startedAt;
    private double _lastTapAt;
    private bool _waitForNeutral;
    private int _enableVersion;
    private bool _pressedFrame, _releasedFrame, _performedFrame, _canceledFrame;
    private bool _pendingPressed, _pendingReleased, _pendingPerformed, _pendingCanceled;
    private bool _fixedPressed, _fixedReleased, _fixedPerformed, _fixedCanceled;

    internal InputRebindingOperation? RebindingOperation { get; set; }

    public Guid Id { get; internal set; } = Guid.NewGuid();
    public string Name { get; }
    public InputActionType Type { get; }
    public InputValueType ValueType { get; }
    public InputInteraction Interaction { get; set; } = new();
    public float PressPoint { get; set; } = 0.5f;
    public float ReleaseThreshold { get; set; } = 0.75f;
    public IReadOnlyList<InputBinding> Bindings => _bindings;
    public InputActionMap? Map { get; internal set; }
    public InputRuntime? Runtime { get; private set; }
    public bool Enabled => Runtime is not null;
    public InputActionPhase Phase { get; private set; } = InputActionPhase.Disabled;
    public InputControl? ActiveControl { get; private set; }
    public InputBinding? ActiveBinding { get; private set; }
    public double LastTriggerTime { get; private set; }
    public bool IsPressed => _pressed;
    public bool InProgress => _inProgress;
    public bool WaitingForNeutral => _waitForNeutral;
    public Vector2 Value => _value;

    public event Action<InputActionCallbackContext>? Started;
    public event Action<InputActionCallbackContext>? Performed;
    public event Action<InputActionCallbackContext>? Canceled;

    public InputAction(string name, InputActionType type = InputActionType.Button, InputValueType valueType = InputValueType.Axis)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('/')) throw new ArgumentException("Input map/action names cannot contain '/'.", nameof(name));
        if (!Enum.IsDefined(type) || !Enum.IsDefined(valueType)) throw new ArgumentException("Invalid action or value type.");
        Name = name;
        Type = type;
        ValueType = valueType;
    }

    public InputBinding AddBinding(string path, string groups = "")
    {
        EnsureDisabled();
        InputBinding binding = new() { Path = InputControlPath.Normalize(path), Groups = groups };
        _bindings.Add(binding);
        return binding;
    }

    public InputBinding AddCompositeBinding(InputCompositeType type, string groups = "")
    {
        EnsureDisabled();
        if (type == InputCompositeType.None || !Enum.IsDefined(type)) throw new ArgumentException("Choose a composite type.", nameof(type));
        InputBinding binding = new() { Composite = type, Groups = groups };
        _bindings.Add(binding);
        return binding;
    }

    internal void AddBinding(InputBinding binding) => _bindings.Add(binding);
    public T ReadValue<T>() where T : struct => typeof(T) == typeof(bool) ? (T)(object)_pressed : InputValues.Read<T>(_value);
    public bool WasPressedThisFrame() => Runtime?.IsInFixedUpdate == true ? _fixedPressed : _pressedFrame;
    public bool WasReleasedThisFrame() => Runtime?.IsInFixedUpdate == true ? _fixedReleased : _releasedFrame;
    public bool WasPerformedThisFrame() => Runtime?.IsInFixedUpdate == true ? _fixedPerformed : _performedFrame;
    public bool WasCanceledThisFrame() => Runtime?.IsInFixedUpdate == true ? _fixedCanceled : _canceledFrame;

    public void Enable(InputRuntime? runtime = null)
    {
        runtime ??= InputSystem.Default;
        if (Runtime == runtime) return;
        if (Enabled) throw new InvalidOperationException("Disable an action before moving it to another runtime.");
        if (!float.IsFinite(PressPoint) || PressPoint <= 0 || !float.IsFinite(ReleaseThreshold)
            || ReleaseThreshold <= 0 || ReleaseThreshold > 1)
            throw new InvalidOperationException("PressPoint must be positive and ReleaseThreshold must be in (0, 1].");
        if (Interaction is null || !Enum.IsDefined(Interaction.Type) || !Enum.IsDefined(Interaction.PressBehavior))
            throw new InvalidOperationException("Choose a valid action interaction.");
        if (!double.IsFinite(Interaction.Duration) || Interaction.Duration <= 0
            || !double.IsFinite(Interaction.TapDelay) || Interaction.TapDelay <= 0 || Interaction.TapCount < 1)
            throw new InvalidOperationException("Interaction durations and tap count must be positive.");
        Map?.ValidateRuntime(runtime);
        runtime.Register(this);
        Runtime = runtime;
        _enableVersion++;
        Phase = InputActionPhase.Waiting;
    }

    public void Disable()
    {
        RebindingOperation?.CancelForDisable();
        InputRuntime? runtime = Runtime;
        if (runtime is null) return;
        // Clear the old state before callbacks: a canceled handler may enable the action again.
        runtime.Unregister(this);
        Runtime = null;
        _enableVersion++;
        bool passThroughActive = Type == InputActionType.PassThrough && _value != Vector2.Zero;
        _pressed = false;
        _value = Vector2.Zero;
        _waitForNeutral = false;
        _pressedFrame = _releasedFrame = _performedFrame = false;
        DiscardFixedEdges();
        Cancel(runtime.Time, passThroughActive);
        if (Runtime is null) Phase = InputActionPhase.Disabled;
    }

    public void ApplyBindingOverride(Guid bindingOrPartId, string path)
    {
        if (path.Length > 0) path = InputControlPath.Normalize(path);
        InputBinding? binding = _bindings.FirstOrDefault(item => item.Id == bindingOrPartId);
        InputBindingPart? part = _bindings.SelectMany(item => item.Parts).FirstOrDefault(item => item.Id == bindingOrPartId);
        if (binding is { Composite: not InputCompositeType.None })
            throw new ArgumentException("Rebind a composite part, not its root.", nameof(bindingOrPartId));
        if (binding is not null) binding.OverridePath = path;
        else if (part is not null) part.OverridePath = path;
        else throw new ArgumentException("No binding or composite part has this ID.", nameof(bindingOrPartId));
        Reset(Runtime?.Time ?? 0);
        _waitForNeutral = true;
    }

    public void RemoveBindingOverride(Guid bindingOrPartId)
    {
        InputBinding? binding = _bindings.FirstOrDefault(item => item.Id == bindingOrPartId);
        InputBindingPart? part = _bindings.SelectMany(item => item.Parts).FirstOrDefault(item => item.Id == bindingOrPartId);
        if (binding is not null) binding.OverridePath = null;
        else if (part is not null) part.OverridePath = null;
        else throw new ArgumentException("No binding or composite part has this ID.", nameof(bindingOrPartId));
        Reset(Runtime?.Time ?? 0);
        _waitForNeutral = true;
    }

    public InputRebindingOperation PerformInteractiveRebinding(Guid bindingOrPartId, InputRuntime? runtime = null) =>
        new(this, bindingOrPartId, runtime ?? Runtime ?? InputSystem.Default);

    internal void BeginUpdate() => _pressedFrame = _releasedFrame = _performedFrame = _canceledFrame = false;

    internal void PublishFixedEdges()
    {
        _fixedPressed = _pendingPressed; _fixedReleased = _pendingReleased; _fixedPerformed = _pendingPerformed; _fixedCanceled = _pendingCanceled;
        _pendingPressed = _pendingReleased = _pendingPerformed = _pendingCanceled = false;
    }

    internal void Evaluate(double time, bool physicalEdges = true)
    {
        if (Runtime is null) return;
        int version = _enableVersion;
        Vector2 next = Vector2.Zero;
        InputControl? source = null;
        InputBinding? selected = null;
        foreach (InputBinding binding in _bindings)
        {
            if (!binding.MatchesGroup(Map?.BindingMask)) continue;
            (Vector2 value, InputControl? control) = binding.Read(this);
            if (value.LengthSquared() > next.LengthSquared())
            {
                next = value;
                source = control;
                selected = binding;
            }
        }

        if (_waitForNeutral)
        {
            if (next.LengthSquared() > 0.000001f) return;
            _waitForNeutral = false;
        }

        Vector2 previous = _value;
        bool wasPressed = _pressed;
        float threshold = wasPressed ? PressPoint * ReleaseThreshold : PressPoint;
        _pressed = next.LengthSquared() >= threshold * threshold;
        _value = next;
        if (source is not null) ActiveControl = source;
        ActiveBinding = selected;
        if (physicalEdges)
        {
            if (_pressed && !wasPressed) _pressedFrame = _pendingPressed = true;
            if (!_pressed && wasPressed) _releasedFrame = _pendingReleased = true;
        }

        if (Type == InputActionType.PassThrough)
        {
            if (next != previous) Emit(InputActionPhase.Performed, time);
            return;
        }
        if (Type == InputActionType.Value)
        {
            if (next != Vector2.Zero)
            {
                if (!_inProgress)
                {
                    _inProgress = true;
                    Emit(InputActionPhase.Started, time);
                }
                if (_enableVersion == version && Enabled && next != previous) Emit(InputActionPhase.Performed, time);
            }
            else Cancel(time);
            return;
        }

        if (_pressed && !wasPressed)
        {
            if (!_inProgress)
            {
                _inProgress = true;
                _interactionPerformed = false;
                _tapCount = 0;
                Emit(InputActionPhase.Started, time);
                if (!Enabled || _enableVersion != version) return;
            }
            _startedAt = time;
            _tapDown = true;
            if (Interaction.Type == InputInteractionType.Press && Interaction.PressBehavior != InputPressBehavior.ReleaseOnly)
            {
                _interactionPerformed = true;
                Emit(InputActionPhase.Performed, time);
            }
        }
        else if (!_pressed && wasPressed && _inProgress)
        {
            _tapDown = false;
            switch (Interaction.Type)
            {
                case InputInteractionType.Press:
                    if (Interaction.PressBehavior != InputPressBehavior.PressOnly) Emit(InputActionPhase.Performed, time);
                    if (_enableVersion == version) Cancel(time);
                    break;
                case InputInteractionType.Hold:
                    Cancel(time);
                    break;
                case InputInteractionType.Tap:
                case InputInteractionType.MultiTap:
                    if (time - _startedAt <= Interaction.Duration)
                    {
                        _tapCount++;
                        _lastTapAt = time;
                        if (Interaction.Type == InputInteractionType.Tap || _tapCount >= Interaction.TapCount)
                        {
                            Emit(InputActionPhase.Performed, time);
                            if (_enableVersion == version) FinishInteraction();
                        }
                    }
                    else Cancel(time);
                    break;
            }
        }
        if (_enableVersion == version) Tick(time);
    }

    internal void Tick(double time)
    {
        if (!_inProgress || !Enabled || Type != InputActionType.Button) return;
        switch (Interaction.Type)
        {
            case InputInteractionType.Hold when _pressed && !_interactionPerformed && time - _startedAt >= Interaction.Duration:
                _interactionPerformed = true;
                Emit(InputActionPhase.Performed, _startedAt + Interaction.Duration);
                break;
            case InputInteractionType.Tap:
            case InputInteractionType.MultiTap:
                if ((_tapDown && time - _startedAt > Interaction.Duration)
                    || (!_tapDown && time - _lastTapAt > Interaction.TapDelay)) Cancel(time);
                break;
        }
    }

    internal void Reset(double time)
    {
        bool passThroughActive = Type == InputActionType.PassThrough && _value != Vector2.Zero;
        _value = Vector2.Zero;
        _pressed = false;
        Cancel(time, passThroughActive);
        ActiveControl = null;
        ActiveBinding = null;
        _pressedFrame = _releasedFrame = _performedFrame = false;
        // Preserve this cancellation for a fixed consumer, but discard any previously buffered actuation.
        _pendingPressed = _pendingReleased = _pendingPerformed = false;
        _fixedPressed = _fixedReleased = _fixedPerformed = _fixedCanceled = false;
    }

    internal void DiscardFixedEdges()
    {
        _pendingPressed = _pendingReleased = _pendingPerformed = _pendingCanceled = false;
        _fixedPressed = _fixedReleased = _fixedPerformed = _fixedCanceled = false;
    }

    internal void WaitForNeutral() => _waitForNeutral = true;

    private void Cancel(double time, bool passThroughActive = false)
    {
        bool notify = _inProgress || passThroughActive;
        FinishInteraction();
        if (notify) Emit(InputActionPhase.Canceled, time);
        if (Phase == InputActionPhase.Canceled) Phase = Enabled ? InputActionPhase.Waiting : InputActionPhase.Disabled;
    }

    private void FinishInteraction()
    {
        _inProgress = _interactionPerformed = _tapDown = false;
        _tapCount = 0;
        Phase = Enabled ? InputActionPhase.Waiting : InputActionPhase.Disabled;
    }

    private void Emit(InputActionPhase phase, double time)
    {
        Phase = phase;
        LastTriggerTime = time;
        if (phase == InputActionPhase.Performed) _performedFrame = _pendingPerformed = true;
        if (phase == InputActionPhase.Canceled) _canceledFrame = _pendingCanceled = true;
        InputActionCallbackContext context = new(this, phase, time, ActiveControl,
            phase == InputActionPhase.Canceled ? Vector2.Zero : _value) { IsPressed = phase != InputActionPhase.Canceled && _pressed };
        Action<InputActionCallbackContext>? handlers = phase switch
        {
            InputActionPhase.Started => Started,
            InputActionPhase.Performed => Performed,
            InputActionPhase.Canceled => Canceled,
            _ => null
        };
        InputRuntime.InvokeSafely(handlers, context);
        Map?.Notify(context);
    }

    private void EnsureDisabled()
    {
        if (Enabled) throw new InvalidOperationException("Disable an action before changing its binding structure.");
    }

    internal InputAction Clone()
    {
        InputAction clone = new(Name, Type, ValueType)
        {
            Id = Id, Interaction = Interaction.Clone(), PressPoint = PressPoint, ReleaseThreshold = ReleaseThreshold
        };
        foreach (InputBinding binding in _bindings) clone._bindings.Add(binding.Clone());
        return clone;
    }

    public void Dispose() => Disable();
    public override string ToString() => Map is null ? Name : $"{Map.Name}/{Name}";
}
