using Overcore.InputSystem;
using Overcore.Utils;

namespace Overcore.Components;

/// <summary>
/// Put on a Canvas to route the UI pass through a player's UI map. Switch/enable that map explicitly using
/// PlayerInput; an inactive/missing player map never falls back to another player's devices.
/// The current UI renderer has one focus owner/input module per pass, not split-screen UI focus contexts.
/// </summary>
public sealed class InputSystemUIInputModule : Component
{
    private static readonly InputActionMap Unavailable = new("Unavailable UI");
    public PlayerInput? PlayerInput { get; set; }
    public string ActionMapName { get; set; } = "UI";
    [HideInInspector] public InputActionMap Actions => PlayerInput is null
        ? global::Overcore.InputSystem.InputSystem.UIActions
        : PlayerInput.Actions?.FindActionMap(ActionMapName) ?? Unavailable;
}
