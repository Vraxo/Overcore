using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Overcore.InputSystem;

/// <summary>The engine's default action runtime. Hosts update it after pumping hardware and before running scripts.</summary>
public static class InputSystem
{
    public static InputRuntime Default { get; } = new();
    private static InputActionAsset? _uiAsset;
    public static InputActionMap UIActions
    {
        get
        {
            if (_uiAsset is null)
            {
                _uiAsset = InputActionDefaults.CreateBuiltIn();
                _uiAsset.FindActionMap("UI")!.Context = InputActionContext.Always;
                _uiAsset.FindActionMap("UI")!.Enable(Default);
            }
            return _uiAsset.FindActionMap("UI")!;
        }
    }

    public static void Update() => Default.Update();

    internal static void KeyChanged(Key key, bool down, double? time = null)
    {
        if (key == Key.Unknown || key == Key.LastKey) return;
        Default.QueueButtonEvent(Default.Keyboard,
            InputControlPath.NormalizeControl(InputDeviceLayout.Keyboard, key.ToString()), down, time);
    }

    internal static void MouseButtonChanged(MouseButton button, bool down, double? time = null)
    {
        string? name = button switch
        {
            MouseButton.Left => "leftButton", MouseButton.Middle => "middleButton", MouseButton.Right => "rightButton",
            MouseButton.Button1 => "backButton", MouseButton.Button2 => "forwardButton",
            _ => button is >= MouseButton.Button3 and < MouseButton.LastButton ? button.ToString() : null
        };
        if (name is not null) Default.QueueButtonEvent(Default.Mouse, name, down, time);
    }

    internal static void MouseValue(string control, Vector2 value, double? time = null) =>
        Default.QueueStateEvent(Default.Mouse, control, value, time);
}

/// <summary>Usable keyboard/mouse + standard gamepad bindings, shared by asset creation and the built-in UI router.</summary>
public static class InputActionDefaults
{
    /// <summary>Fresh state with stable built-in configuration IDs, so an unassigned PlayerInput can persist overrides.</summary>
    public static InputActionAsset CreateBuiltIn()
    {
        InputActionAsset asset = Create();
        Guid Identity(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("Overcore.Input.Defaults.v1/" + key)).AsSpan(0, 16));
        asset.Id = Identity("asset");
        foreach (InputActionMap map in asset.ActionMaps)
        {
            map.Id = Identity(map.Name);
            foreach (InputAction action in map.Actions)
            {
                string prefix = map.Name + "/" + action.Name;
                action.Id = Identity(prefix);
                for (int index = 0; index < action.Bindings.Count; index++)
                {
                    InputBinding binding = action.Bindings[index];
                    string bindingKey = prefix + "/binding/" + index.ToString(CultureInfo.InvariantCulture);
                    binding.Id = Identity(bindingKey);
                    for (int part = 0; part < binding.Parts.Count; part++)
                        binding.Parts[part].Id = Identity(bindingKey + "/part/" + part.ToString(CultureInfo.InvariantCulture));
                }
            }
        }
        return asset;
    }

    /// <summary>A new authored asset with fresh IDs. Save once and retain its IDs across subsequent edits.</summary>
    public static InputActionAsset Create(string name = "Controls")
    {
        InputActionAsset asset = new() { Name = name };
        asset.ControlSchemes.Add(new() { Name = "KeyboardMouse", BindingGroup = "KeyboardMouse", RequiredDevices = [InputDeviceLayout.Keyboard, InputDeviceLayout.Mouse] });
        asset.ControlSchemes.Add(new() { Name = "Gamepad", BindingGroup = "Gamepad", RequiredDevices = [InputDeviceLayout.Gamepad] });
        InputActionMap gameplay = asset.AddActionMap("Gameplay");
        InputAction move = gameplay.AddAction("Move", InputActionType.Value, InputValueType.Vector2);
        Add2D(move, "w", "s", "a", "d");
        move.AddBinding("<Gamepad>/leftStick", "Gamepad").WithProcessor(new() { Type = InputProcessorType.DeadZone });
        InputAction look = gameplay.AddAction("Look", InputActionType.Value, InputValueType.Vector2);
        look.AddBinding("<Mouse>/delta", "KeyboardMouse");
        look.AddBinding("<Gamepad>/rightStick", "Gamepad").WithProcessor(new() { Type = InputProcessorType.DeadZone });
        BindButton(gameplay.AddAction("Jump"), "<Keyboard>/space", "<Gamepad>/buttonSouth");
        BindButton(gameplay.AddAction("Interact"), "<Keyboard>/e", "<Gamepad>/buttonWest");
        BindButton(gameplay.AddAction("Pause"), "<Keyboard>/escape", "<Gamepad>/start");
        InputActionMap ui = asset.AddActionMap("UI");
        ui.Context = InputActionContext.UI;
        InputAction navigate = ui.AddAction("Navigate", InputActionType.Value, InputValueType.Vector2);
        Add2D(navigate, "upArrow", "downArrow", "leftArrow", "rightArrow");
        navigate.AddBinding("<Gamepad>/dpad", "Gamepad");
        navigate.AddBinding("<Gamepad>/leftStick", "Gamepad").WithProcessor(new() { Type = InputProcessorType.DeadZone, Min = 0.5f });
        InputAction submit = ui.AddAction("Submit");
        BindButton(submit, "<Keyboard>/enter", "<Gamepad>/buttonSouth");
        submit.AddBinding("<Keyboard>/space", "KeyboardMouse");
        BindButton(ui.AddAction("Cancel"), "<Keyboard>/escape", "<Gamepad>/buttonEast");
        ui.AddAction("Point", InputActionType.PassThrough, InputValueType.Vector2).AddBinding("<Mouse>/position", "KeyboardMouse");
        ui.AddAction("Click").AddBinding("<Mouse>/leftButton", "KeyboardMouse");
        ui.AddAction("ScrollWheel", InputActionType.PassThrough, InputValueType.Vector2).AddBinding("<Mouse>/scroll", "KeyboardMouse");
        return asset;
    }

    private static void BindButton(InputAction action, string keyboard, string gamepad)
    {
        action.AddBinding(keyboard, "KeyboardMouse"); action.AddBinding(gamepad, "Gamepad");
    }
    private static void Add2D(InputAction action, string up, string down, string left, string right) =>
        action.AddCompositeBinding(InputCompositeType.Vector2, "KeyboardMouse")
            .With("Up", "<Keyboard>/" + up).With("Down", "<Keyboard>/" + down)
            .With("Left", "<Keyboard>/" + left).With("Right", "<Keyboard>/" + right);
}
