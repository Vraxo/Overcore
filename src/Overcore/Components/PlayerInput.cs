using Overcore.Core;
using Overcore.InputSystem;
using Overcore.Utils;

namespace Overcore.Components;

/// <summary>
/// Per-player action ownership, device pairing and context switching. No string-message dispatch and no shared
/// action state. An empty ActionsPath uses the engine's default Gameplay/UI asset.
/// </summary>
public sealed class PlayerInput : Component
{
    private static readonly List<PlayerInput> Players = [];
    private string _actionsPath = "";
    private string _actionsGuid = "";
    private InputActionAsset? _actions;
    private InputRuntime? _runtime;
    private List<InputDevice> _devices = [];
    private List<(InputDeviceLayout Layout, string Name)> _missingDevices = [];
    private bool _listening;
    private bool _inputActive;
    private bool _manualPairing;
    private bool _allowSharedDevices;

    [Overcore.Attributes.DragDropTarget(InputActionAsset.DragDropPayload)]
    public string ActionsPath
    {
        get => _actionsPath;
        set
        {
            string path = (value ?? "").Replace('\\', '/');
            if (_actionsPath != path) { _actionsPath = path; _actionsGuid = ""; }
        }
    }
    public string DefaultActionMap { get; set; } = "Gameplay";
    public string DefaultControlScheme { get; set; } = "";
    public bool AutoSwitchControlSchemes { get; set; } = true;
    [HideInInspector] public string ActionsGuid => _actionsGuid;
    [HideInInspector] public InputRuntime? Runtime => _runtime;
    [HideInInspector] public InputActionAsset? Actions => _actions;
    [HideInInspector] public InputActionMap? CurrentActionMap { get; private set; }
    [HideInInspector] public string CurrentControlScheme { get; private set; } = "";
    [HideInInspector] public IReadOnlyList<InputDevice> Devices => _devices;
    [HideInInspector] public bool InputActive => _inputActive;
    public event Action<InputActionCallbackContext>? ActionTriggered;
    public event Action<PlayerInput>? ControlsChanged;
    public event Action<InputDevice>? DeviceLost;
    public event Action<InputDevice>? DeviceRegained;

    /// <summary>Configure from code before or during play. The caller's asset is never enabled or modified.</summary>
    public void SetActions(InputActionAsset asset, InputRuntime? runtime = null)
    {
        ArgumentNullException.ThrowIfNull(asset);
        bool listening = _listening;
        StopListening();
        _actions?.Dispose();
        _actions = asset.Clone();
        _runtime = runtime ?? global::Overcore.InputSystem.InputSystem.Default;
        _devices = [];
        _manualPairing = _allowSharedDevices = false;
        CurrentActionMap = null;
        CurrentControlScheme = "";
        if (listening || IsActive) StartListening();
    }

    public override void OnEnable() => StartListening();
    public override void OnDisable() => StopListening();
    public override void OnDestroy()
    {
        StopListening();
        _actions?.Dispose();
        _actions = null;
    }

    private void StartListening()
    {
        if (_listening) return;
        _runtime ??= global::Overcore.InputSystem.InputSystem.Default;
        if (_actions is null)
        {
            string path = ResolveActionsPath();
            _actions = path.Length == 0 ? InputActionDefaults.CreateBuiltIn() : InputActionAsset.Load(path);
        }
        foreach (InputActionMap map in _actions.ActionMaps) map.ActionTriggered += ForwardAction;
        Players.Add(this);
        _runtime.DeviceChanged += OnDeviceChanged;
        _runtime.DeviceActivity += OnDeviceActivity;
        _listening = true;
        if (!_manualPairing) AutoPair(DefaultControlScheme);
        else ApplyDevices();
        ActivateInput();
    }

    private void StopListening()
    {
        if (!_listening) return;
        _listening = false;
        _inputActive = false;
        Players.Remove(this);
        if (_runtime is not null)
        {
            _runtime.DeviceChanged -= OnDeviceChanged;
            _runtime.DeviceActivity -= OnDeviceActivity;
        }
        if (_actions is not null)
        {
            foreach (InputActionMap map in _actions.ActionMaps) map.ActionTriggered -= ForwardAction;
            _actions.Disable();
        }
        _missingDevices.Clear();
    }

    public void ActivateInput()
    {
        if (_actions is null || _runtime is null || !_listening) return;
        InputActionMap map = CurrentActionMap ?? _actions.FindActionMap(DefaultActionMap)
            ?? throw new InvalidOperationException($"No action map '{DefaultActionMap}' exists.");
        _inputActive = true;
        CurrentActionMap = map;
        map.Enable(_runtime);
        foreach (InputAction action in map.Actions) action.WaitForNeutral();
    }

    public void DeactivateInput()
    {
        _inputActive = false;
        _actions?.Disable();
    }

    public void SwitchCurrentActionMap(string nameOrId)
    {
        InputActionMap target = _actions?.FindActionMap(nameOrId)
            ?? throw new ArgumentException($"No action map '{nameOrId}' exists.", nameof(nameOrId));
        if (CurrentActionMap == target) return;
        CurrentActionMap?.Disable();
        CurrentActionMap = target;
        if (_inputActive)
        {
            target.Enable(_runtime);
            foreach (InputAction action in target.Actions) action.WaitForNeutral();
        }
    }

    /// <summary>Explicit pairing opts out of automatic device switching. Devices are exclusive unless explicitly shared.</summary>
    public void PairDevices(IEnumerable<InputDevice> devices, bool allowSharedDevices = false)
    {
        if (_runtime is null || _actions is null) throw new InvalidOperationException("Configure or enable PlayerInput first.");
        InputDevice[] selected = devices.Distinct().ToArray();
        foreach (InputDevice device in selected)
        {
            if (!device.Connected || device.Runtime != _runtime) throw new ArgumentException("Pair connected devices from this player's runtime.", nameof(devices));
            if (!allowSharedDevices && ClaimedByAnother(device)) throw new InvalidOperationException($"{device} is already paired to another player.");
        }
        _devices = [.. selected];
        _manualPairing = true;
        _allowSharedDevices = allowSharedDevices;
        _missingDevices.Clear();
        InputControlScheme? scheme = _actions.ControlSchemes.FirstOrDefault(scheme => Supports(scheme, selected));
        SetScheme(scheme);
    }

    public void SwitchCurrentControlScheme(string schemeName, params InputDevice[] devices)
    {
        InputControlScheme scheme = _actions?.ControlSchemes.FirstOrDefault(item => string.Equals(item.Name, schemeName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"No control scheme '{schemeName}' exists.", nameof(schemeName));
        if (!Supports(scheme, devices)) throw new ArgumentException("The supplied devices do not satisfy this control scheme.", nameof(devices));
        PairDevices(devices);
        SetScheme(scheme);
    }

    private void AutoPair(string preferred = "", InputDevice? activeDevice = null)
    {
        if (_runtime is null || _actions is null) return;
        IEnumerable<InputControlScheme> schemes = _actions.ControlSchemes;
        if (preferred.Length > 0) schemes = schemes.Where(scheme => string.Equals(scheme.Name, preferred, StringComparison.OrdinalIgnoreCase));
        InputDevice[] available = _runtime.Devices.Where(device => device.Connected && !ClaimedByAnother(device)).ToArray();
        foreach (InputControlScheme scheme in schemes)
        {
            List<InputDevice> selected = [];
            foreach (InputDeviceLayout layout in scheme.RequiredDevices)
            {
                InputDevice? found = activeDevice is not null && activeDevice.Layout == layout && !selected.Contains(activeDevice)
                    ? activeDevice : available.FirstOrDefault(device => device.Layout == layout && !selected.Contains(device));
                if (found is not null) selected.Add(found);
            }
            if (!Supports(scheme, selected) || (activeDevice is not null && !selected.Contains(activeDevice))) continue;
            _devices = selected;
            SetScheme(scheme);
            return;
        }
        // An asset without schemes still works, with explicit device ownership instead of an accidental all-device filter.
        _devices = _actions.ControlSchemes.Count == 0 ? [.. available] : [];
        SetScheme(null);
    }

    private bool ClaimedByAnother(InputDevice device) => Players.Any(player => player != this && player._runtime == _runtime && player._devices.Contains(device));
    private static bool Supports(InputControlScheme scheme, IEnumerable<InputDevice> devices) =>
        scheme.RequiredDevices.GroupBy(layout => layout).All(group => devices.Count(device => device.Connected && device.Layout == group.Key) >= group.Count());

    private void SetScheme(InputControlScheme? scheme)
    {
        CurrentControlScheme = scheme?.Name ?? "";
        foreach (InputActionMap map in _actions!.ActionMaps) map.SetBindingMask(scheme?.BindingGroup);
        ApplyDevices();
        InputRuntime.InvokeSafely(ControlsChanged, this);
    }

    private void ApplyDevices()
    {
        if (_actions is null) return;
        foreach (InputActionMap map in _actions.ActionMaps) map.SetDevices(_devices.Where(device => device.Connected));
    }

    private void OnDeviceActivity(InputControl control)
    {
        if (_manualPairing || !AutoSwitchControlSchemes || !_inputActive || _runtime is null
            || Players.Count(player => player._runtime == _runtime) != 1 || _devices.Contains(control.Device)
            || ClaimedByAnother(control.Device)) return;
        AutoPair(activeDevice: control.Device);
    }

    private void OnDeviceChanged(InputDevice device, InputDeviceChange change)
    {
        if (change == InputDeviceChange.Removed && _devices.Remove(device))
        {
            _missingDevices.Add((device.Layout, device.Name));
            ApplyDevices();
            InputRuntime.InvokeSafely(DeviceLost, device);
            InputRuntime.InvokeSafely(ControlsChanged, this);
            // Device registration is immediate, whereas disconnects are timestamped. A replacement may already
            // have arrived in this same input pump before the old device's removal was processed.
            foreach (InputDevice replacement in _runtime!.Devices.Where(candidate => candidate.Connected).ToArray())
                TryRegainDevice(replacement);
        }
        else if (change == InputDeviceChange.Added && (_allowSharedDevices || !ClaimedByAnother(device)))
        {
            if (!TryRegainDevice(device) && _devices.Count == 0 && _missingDevices.Count == 0 && !_manualPairing)
                AutoPair(DefaultControlScheme);
        }
    }

    private bool TryRegainDevice(InputDevice device)
    {
        if (_devices.Contains(device) || (!_allowSharedDevices && ClaimedByAnother(device))) return false;
        int missing = _missingDevices.FindIndex(item => item.Layout == device.Layout && item.Name == device.Name);
        if (missing < 0) return false;
        _missingDevices.RemoveAt(missing);
        _devices.Add(device);
        ApplyDevices();
        InputRuntime.InvokeSafely(DeviceRegained, device);
        InputRuntime.InvokeSafely(ControlsChanged, this);
        return true;
    }

    private void ForwardAction(InputActionCallbackContext context) => InputRuntime.InvokeSafely(ActionTriggered, context);

    public string ResolveActionsPath()
    {
        string? root = ProjectFiles.ProjectRoot;
        if (_actionsGuid.Length > 0 && root is not null && AssetMeta.FindByGuid(root, _actionsGuid) is { } found)
            _actionsPath = Path.GetRelativePath(root, found).Replace('\\', '/');
        return _actionsPath;
    }

    internal string CaptureAssetGuid()
    {
        string path = ResolveActionsPath();
        if (path.Length > 0 && ProjectFiles.Find(path) is { } found)
        {
            _actionsGuid = AssetMeta.GetOrCreate(found);
            if (ProjectFiles.ProjectRoot is { } root)
            {
                string relative = Path.GetRelativePath(root, found);
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    _actionsPath = relative.Replace('\\', '/');
            }
        }
        return _actionsGuid;
    }
    internal void RestoreAssetGuid(string guid) { _actionsGuid = guid; ResolveActionsPath(); }

    internal override void OnInstantiated()
    {
        base.OnInstantiated();
        _actions = _actions?.Clone();
        _runtime = null;
        _devices = []; _missingDevices = [];
        _listening = _inputActive = _manualPairing = _allowSharedDevices = false;
        CurrentActionMap = null; CurrentControlScheme = "";
        ActionTriggered = null; ControlsChanged = null; DeviceLost = null; DeviceRegained = null;
    }
}
