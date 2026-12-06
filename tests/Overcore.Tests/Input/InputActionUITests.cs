using System.Numerics;
using Overcore.Components;
using Overcore.Core;
using Overcore.InputSystem;
using Overcore.Rendering.Headless;
using Overcore.Rendering.UI;
using Xunit;
using ActionSystem = Overcore.InputSystem.InputSystem;

namespace Overcore.Tests.InputActions;

public class InputActionUITests
{
    private static UIElement Element(Component control, Canvas canvas, int order)
    {
        GameObject gameObject = new("Control"); gameObject.AddComponent(control);
        RectTransform rect = gameObject.AddComponent(new RectTransform());
        return new(gameObject, canvas, rect, new RectF(order * 100, 0, 90, 40), null, null, null,
            control as Button, order, control as Toggle, control as Slider, control as InputField);
    }

    [Fact]
    public void DefaultGamepadActions_NavigateAndSubmitWithoutKeyboardKeys()
    {
        using HeadlessGameWindow window = new(400, 100); using UIEventSystem events = new();
        ActionSystem.Default.SetGameInputEnabled(true); HeadlessInput.Reset(); window.ProcessEvents();
        Canvas canvas = new(); Button button = new(); Toggle toggle = new();
        UIElement[] elements = [Element(button, canvas, 0), Element(toggle, canvas, 1)];
        void Update(GamepadState state)
        {
            HeadlessInput.SetGamepad(0, "UI Pad", state); window.ProcessEvents();
            events.Update(elements, new Vector2(-10), false, false);
        }
        try
        {
            Update(default);
            Update(new(Vector2.Zero, Vector2.Zero, new(0, -1), 0, 0, 0));
            Assert.Equal(button, events.FocusedControl);
            Update(default); Update(new(Vector2.Zero, Vector2.Zero, new(0, -1), 0, 0, 0));
            Assert.Equal(toggle, events.FocusedControl);
            Update(new(Vector2.Zero, Vector2.Zero, Vector2.Zero, 0, 0, GamepadButtons.South));
            Assert.True(toggle.IsOn);
        }
        finally { HeadlessInput.DisconnectGamepads(); HeadlessInput.Reset(); window.ProcessEvents(); }
    }

    [Fact]
    public void CustomUiMap_RebindsSubmit_AndDoesNotRepeatAnEdgeOnTwoUiPasses()
    {
        using InputRuntime runtime = new(); using InputActionMap map = new("UI") { Context = InputActionContext.UI };
        map.AddAction("Submit").AddBinding("<Keyboard>/j"); map.Enable(runtime);
        using UIEventSystem events = new() { Actions = map };
        Button button = new(); int clicks = 0; button.Clicked += () => clicks++;
        UIElement[] elements = [Element(button, new Canvas(), 0)];
        events.Update(elements, new Vector2(10), true, true);
        runtime.QueueStateEvent(runtime.Keyboard, "enter", 1, 0); runtime.Update(0);
        events.Update(elements, new Vector2(-10), false, false); Assert.Equal(0, clicks);
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.1); runtime.Update(0.1);
        events.Update(elements, new Vector2(-10), false, false);
        events.Update(elements, new Vector2(-10), false, false);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void ActionPointerInput_UsesReboundClick_AndPreservesPressReleaseInOneUpdate()
    {
        using InputRuntime runtime = new(); using InputActionMap map = new("UI") { Context = InputActionContext.UI };
        map.AddAction("Click").AddBinding("<Mouse>/rightButton"); map.Enable(runtime);
        using UIEventSystem events = new() { Actions = map, UseActionPointerInput = true };
        Button button = new(); int clicks = 0; button.Clicked += () => clicks++;
        UIElement[] elements = [Element(button, new Canvas(), 0)];
        runtime.QueueStateEvent(runtime.Mouse, "leftButton", 1, 0); runtime.Update(0);
        events.Update(elements, new Vector2(10), false, false); Assert.Equal(0, clicks);
        runtime.QueueStateEvent(runtime.Mouse, "rightButton", 1, 0.1);
        runtime.QueueStateEvent(runtime.Mouse, "rightButton", 0, 0.11); runtime.Update(0.2);
        events.Update(elements, new Vector2(10), false, false);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void CanvasModule_UsesOnlyItsPlayerMap_AndNeverFallsBackWhenThatMapIsDisabled()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        InputDevice first = runtime.AddDevice(InputDeviceLayout.Gamepad, "First");
        InputDevice second = runtime.AddDevice(InputDeviceLayout.Gamepad, "Second");
        PlayerInput player = new(); using UIEventSystem events = new();
        try
        {
            player.SetActions(source, runtime); player.PairDevices([first]); player.OnEnable(); player.SwitchCurrentActionMap("UI"); runtime.Update(0);
            GameObject root = new("Canvas"); Canvas canvas = root.AddComponent(new Canvas());
            root.AddComponent(new InputSystemUIInputModule { PlayerInput = player });
            Button button = new(); UIElement[] elements = [Element(button, canvas, 0)]; events.SelectInputModule(elements);
            runtime.QueueStateEvent(second, "dpad", new Vector2(0, -1), 0.1); runtime.Update(0.1);
            events.Update(elements, new Vector2(-10), false, false); Assert.Null(events.FocusedControl);
            runtime.QueueStateEvent(first, "dpad", new Vector2(0, -1), 0.2); runtime.Update(0.2);
            events.Update(elements, new Vector2(-10), false, false); Assert.Equal(button, events.FocusedControl);
            player.SwitchCurrentActionMap("Gameplay"); events.SelectInputModule(elements);
            events.Update(elements, new Vector2(-10), false, false); Assert.Null(events.FocusedControl);
        }
        finally { player.OnDestroy(); }
    }

    [Fact]
    public void AnalogNavigationMagnitudeChanges_DoNotBypassTheInitialRepeatDelay()
    {
        using InputRuntime runtime = new(); using InputActionMap map = new("UI") { Context = InputActionContext.UI };
        map.AddAction("Navigate", InputActionType.Value, InputValueType.Vector2).AddBinding("<Gamepad>/leftStick"); map.Enable(runtime);
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad);
        using UIEventSystem events = new() { Actions = map };
        Button first = new(), second = new(); Canvas canvas = new();
        UIElement[] elements = [Element(first, canvas, 0), Element(second, canvas, 1)];
        runtime.QueueStateEvent(pad, "leftStick", new Vector2(0, -0.6f), 0); runtime.Update(0);
        events.Update(elements, new Vector2(-10), false, false); Assert.Equal(first, events.FocusedControl);
        runtime.QueueStateEvent(pad, "leftStick", new Vector2(0, -0.8f), 0.1); runtime.Update(0.1);
        events.Update(elements, new Vector2(-10), false, false); Assert.Equal(first, events.FocusedControl);
        runtime.Update(0.46); events.Update(elements, new Vector2(-10), false, false); Assert.Equal(second, events.FocusedControl);
    }

    [Fact]
    public void ASecondRenderPass_DoesNotInsertTextOrApplyCaretKeysTwice()
    {
        using HeadlessGameWindow window = new(400, 100); using UIEventSystem events = new();
        HeadlessInput.Reset(); window.ProcessEvents();
        InputField input = new(); UIElement[] elements = [Element(input, new Canvas(), 0)];
        events.Update(elements, new Vector2(10), true, true);
        HeadlessInput.TypeText("abc"); window.ProcessEvents();
        events.Update(elements, new Vector2(-10), false, false);
        events.Update(elements, new Vector2(-10), false, false); Assert.Equal("abc", input.Value);
        HeadlessInput.PressKey(Key.BackSpace); window.ProcessEvents();
        events.Update(elements, new Vector2(-10), false, false);
        events.Update(elements, new Vector2(-10), false, false); Assert.Equal("ab", input.Value);
        HeadlessInput.ReleaseKey(Key.BackSpace); HeadlessInput.Reset(); window.ProcessEvents();
    }

    [Fact]
    public void TextInputFocus_SuppressesGameplayUntilTheControlReturnsToNeutral()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create(); source.Enable(runtime);
        using UIEventSystem events = new() { Actions = source.FindActionMap("UI") };
        InputField input = new(); UIElement[] elements = [Element(input, new Canvas(), 0)];
        events.Update(elements, new Vector2(10), true, true); Assert.True(runtime.TextInputFocused);
        runtime.QueueStateEvent(runtime.Keyboard, "w", 1, 0); runtime.Update(0);
        Assert.Equal(Vector2.Zero, source["Gameplay/Move"].ReadValue<Vector2>());
        events.Dispose(); Assert.False(runtime.TextInputFocused); runtime.Update(0.1);
        Assert.Equal(Vector2.Zero, source["Gameplay/Move"].ReadValue<Vector2>());
    }
}
