namespace Overcore.InputSystem;

/// <summary>A named, independently switchable context. A null device filter means all connected devices; empty means none.</summary>
public sealed class InputActionMap : IDisposable
{
    private readonly List<InputAction> _actions = [];
    private InputRuntime? _deviceRuntime;
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public string Name { get; }
    public InputActionContext Context { get; set; } = InputActionContext.Gameplay;
    public IReadOnlyList<InputAction> Actions => _actions;
    public bool Enabled => _actions.Any(action => action.Enabled);
    public IReadOnlySet<int>? Devices { get; private set; }
    public string? BindingMask { get; private set; }
    public event Action<InputActionCallbackContext>? ActionTriggered;

    public InputActionMap(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('/')) throw new ArgumentException("Input map/action names cannot contain '/'.", nameof(name));
        Name = name;
    }

    public InputAction AddAction(string name, InputActionType type = InputActionType.Button, InputValueType valueType = InputValueType.Axis)
    {
        if (Enabled) throw new InvalidOperationException("Disable a map before adding actions.");
        if (_actions.Any(action => string.Equals(action.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Action '{name}' already exists in '{Name}'.", nameof(name));
        InputAction action = new(name, type, valueType) { Map = this };
        _actions.Add(action);
        return action;
    }

    public InputAction? FindAction(string nameOrId) => _actions.FirstOrDefault(action =>
        string.Equals(action.Name, nameOrId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(action.Id.ToString(), nameOrId, StringComparison.OrdinalIgnoreCase));

    public InputAction this[string nameOrId] => FindAction(nameOrId)
        ?? throw new KeyNotFoundException($"No action '{nameOrId}' exists in '{Name}'.");

    public void Enable(InputRuntime? runtime = null)
    {
        foreach (InputAction action in _actions) action.Enable(runtime);
    }

    public void Disable()
    {
        foreach (InputAction action in _actions.ToArray()) action.Disable();
    }

    public void SetDevices(IEnumerable<InputDevice>? devices)
    {
        InputDevice[]? selected = devices?.ToArray();
        InputRuntime? runtime = _actions.FirstOrDefault(action => action.Enabled)?.Runtime;
        InputRuntime? selectedRuntime = selected?.FirstOrDefault()?.Runtime;
        if (selected?.Any(device => device.Runtime != selectedRuntime || !device.Connected) == true
            || runtime is not null && selectedRuntime is not null && selectedRuntime != runtime)
            throw new ArgumentException("Device filters must use connected devices from this map's runtime.", nameof(devices));
        _deviceRuntime = selectedRuntime;
        Devices = selected is null ? null : selected.Select(device => device.Id).ToHashSet();
        ResetActions();
    }

    internal void ValidateRuntime(InputRuntime runtime)
    {
        if (_deviceRuntime is not null && _deviceRuntime != runtime)
            throw new InvalidOperationException("This map's device filter belongs to a different runtime. Clear or replace its devices first.");
    }

    public void SetBindingMask(string? group)
    {
        BindingMask = string.IsNullOrWhiteSpace(group) ? null : group;
        ResetActions();
    }

    private void ResetActions()
    {
        foreach (InputAction action in _actions.Where(action => action.Enabled).ToArray()) action.Reset(action.Runtime!.Time);
    }

    internal void Notify(InputActionCallbackContext context) => InputRuntime.InvokeSafely(ActionTriggered, context);
    internal InputActionMap Clone()
    {
        InputActionMap clone = new(Name) { Id = Id, Context = Context };
        foreach (InputAction action in _actions)
        {
            InputAction copy = action.Clone();
            copy.Map = clone;
            clone._actions.Add(copy);
        }
        return clone;
    }

    public void Dispose() => Disable();
}
