using System.Numerics;
using Overcore.InputSystem;
using Xunit;

namespace Overcore.Tests.InputActions;

public class InputActionTests
{
    [Fact]
    public void QuickTapBetweenFrames_PreservesBothEdgesAndCallbackValues()
    {
        using InputRuntime runtime = new();
        using InputAction jump = new("Jump");
        jump.AddBinding("<Keyboard>/space");
        List<InputActionCallbackContext> calls = [];
        jump.Started += calls.Add; jump.Performed += calls.Add; jump.Canceled += calls.Add;
        jump.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.01);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.02);
        runtime.Update(0.1);
        Assert.Equal(new[] { InputActionPhase.Started, InputActionPhase.Performed, InputActionPhase.Canceled }, calls.Select(call => call.Phase).ToArray());
        Assert.Equal(1f, calls[1].ReadValue<float>());
        Assert.Equal(0.01, calls[1].Time);
        Assert.Equal(0f, jump.ReadValue<float>());
        Assert.True(jump.WasPressedThisFrame()); Assert.True(jump.WasReleasedThisFrame()); Assert.True(jump.WasPerformedThisFrame());
        Assert.Equal(InputActionPhase.Waiting, jump.Phase);
        runtime.Update(0.2);
        Assert.False(jump.WasPressedThisFrame()); Assert.False(jump.WasReleasedThisFrame()); Assert.False(jump.WasPerformedThisFrame());
    }

    [Fact]
    public void HeldButton_DoesNotPerformEveryFrame()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Fire");
        action.AddBinding("<Mouse>/leftButton");
        int performed = 0; action.Performed += _ => performed++;
        action.Enable(runtime);
        runtime.QueueStateEvent(runtime.Mouse, "leftButton", 1, 0.1);
        runtime.Update(0.1); runtime.Update(0.2); runtime.Update(0.3);
        Assert.Equal(1, performed); Assert.True(action.IsPressed);
    }

    [Fact]
    public void Composite_NormalizesDiagonalsAndCancelsOpposingKeys()
    {
        using InputRuntime runtime = new();
        using InputActionAsset asset = InputActionDefaults.Create();
        InputAction move = asset["Gameplay/Move"];
        move.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "w", 1, 0);
        runtime.QueueStateEvent(runtime.Keyboard, "d", 1, 0);
        runtime.Update(0);
        Assert.True(Vector2.Distance(Vector2.Normalize(Vector2.One), move.ReadValue<Vector2>()) < 0.00001f);
        runtime.QueueStateEvent(runtime.Keyboard, "s", 1, 0.1);
        runtime.QueueStateEvent(runtime.Keyboard, "a", 1, 0.1);
        runtime.Update(0.1);
        Assert.Equal(Vector2.Zero, move.ReadValue<Vector2>());
        Assert.True(move.WasCanceledThisFrame());
    }

    [Fact]
    public void AxisComposite_AndModifierChord_AreBackendNeutral()
    {
        using InputRuntime runtime = new();
        using InputAction axis = new("Axis", InputActionType.Value);
        axis.AddCompositeBinding(InputCompositeType.Axis).With("Negative", "<Keyboard>/a").With("Positive", "<Keyboard>/d");
        using InputAction save = new("Save");
        save.AddCompositeBinding(InputCompositeType.Modifier).With("Modifier", "<Keyboard>/leftCtrl").With("Binding", "<Keyboard>/s");
        axis.Enable(runtime); save.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "s", 1, 0);
        runtime.QueueStateEvent(runtime.Keyboard, "d", 1, 0);
        runtime.Update(0);
        Assert.False(save.IsPressed); Assert.Equal(1f, axis.ReadValue<float>());
        runtime.QueueStateEvent(runtime.Keyboard, "ControlLeft", 1, 0.1);
        runtime.Update(0.1);
        Assert.True(save.WasPerformedThisFrame());
    }

    [Fact]
    public void StrongestBindingWins_AndFallsBackWhenReleased()
    {
        using InputRuntime runtime = new();
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad);
        using InputAction action = new("Throttle", InputActionType.Value);
        action.AddBinding("<Keyboard>/w"); action.AddBinding("<Gamepad>/rightTrigger"); action.Enable(runtime);
        runtime.QueueStateEvent(pad, "rightTrigger", 0.7f, 0);
        runtime.QueueStateEvent(runtime.Keyboard, "w", 1, 0);
        runtime.Update(0);
        Assert.Equal(1f, action.ReadValue<float>());
        runtime.QueueStateEvent(runtime.Keyboard, "w", 0, 0.1);
        runtime.Update(0.1);
        Assert.Equal(0.7f, action.ReadValue<float>()); Assert.Equal(pad, action.ActiveControl!.Value.Device);
    }

    [Fact]
    public void Processors_RunInAuthoredOrder_WithRadialDeadZone()
    {
        using InputRuntime runtime = new();
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad);
        using InputAction action = new("Look", InputActionType.Value, InputValueType.Vector2);
        action.AddBinding("<Gamepad>/rightStick")
            .WithProcessor(new() { Type = InputProcessorType.DeadZone, Min = 0.2f, Max = 1 })
            .WithProcessor(new() { Type = InputProcessorType.Scale, X = 2, Y = 3 })
            .WithProcessor(new() { Type = InputProcessorType.Invert, X = 0, Y = 1 });
        action.Enable(runtime);
        runtime.QueueStateEvent(pad, "rightStick", new Vector2(0.1f, 0.1f), 0); runtime.Update(0);
        Assert.Equal(Vector2.Zero, action.ReadValue<Vector2>());
        runtime.QueueStateEvent(pad, "rightStick", new Vector2(0, 0.6f), 0.1); runtime.Update(0.1);
        Assert.True(Vector2.Distance(new Vector2(0, -1.5f), action.ReadValue<Vector2>()) < 0.00001f);
    }

    [Fact]
    public void AnalogButton_HysteresisAvoidsThresholdChatter()
    {
        using InputRuntime runtime = new();
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad);
        using InputAction action = new("Fire");
        action.AddBinding("<Gamepad>/rightTrigger"); action.Enable(runtime);
        runtime.QueueStateEvent(pad, "rightTrigger", 0.6f, 0); runtime.Update(0);
        runtime.QueueStateEvent(pad, "rightTrigger", 0.45f, 0.1); runtime.Update(0.1);
        Assert.True(action.IsPressed); Assert.False(action.WasReleasedThisFrame());
        runtime.QueueStateEvent(pad, "rightTrigger", 0.3f, 0.2); runtime.Update(0.2);
        Assert.False(action.IsPressed); Assert.True(action.WasReleasedThisFrame());
    }

    [Fact]
    public void FutureEventsRemainBuffered_AndLateEventsNeverMoveTimeBackwards()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        double callbackTime = -1; action.Performed += call => callbackTime = call.Time;
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 2);
        runtime.Update(1); Assert.False(action.IsPressed);
        runtime.Update(2); Assert.True(action.IsPressed);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.5); runtime.Update(3);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.5); runtime.Update(4);
        Assert.Equal(3, callbackTime);
        Assert.Throws<ArgumentOutOfRangeException>(() => runtime.Update(3));
    }

    [Fact]
    public void FixedEdges_AreBufferedAcrossDynamicFrames_AndPublishedExactlyOnce()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.01);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.02);
        runtime.Update(0.03); runtime.Update(0.04);
        Assert.False(action.WasPressedThisFrame());
        runtime.BeginFixedUpdate();
        Assert.True(action.WasPressedThisFrame()); Assert.True(action.WasReleasedThisFrame()); Assert.True(action.WasPerformedThisFrame());
        runtime.EndFixedUpdate();
        runtime.BeginFixedUpdate();
        Assert.False(action.WasPressedThisFrame()); Assert.False(action.WasReleasedThisFrame()); Assert.False(action.WasPerformedThisFrame());
        runtime.EndFixedUpdate();
    }

    [Fact]
    public void RelativeMouseControls_ResetPerUpdate_AndAccumulateEvents()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Look", InputActionType.Value, InputValueType.Vector2);
        action.AddBinding("<Mouse>/delta"); action.Enable(runtime);
        runtime.QueueDeltaEvent(runtime.Mouse, "delta", new Vector2(2, 3), 0.01);
        runtime.QueueDeltaEvent(runtime.Mouse, "delta", new Vector2(4, 5), 0.02);
        runtime.Update(0.1); Assert.Equal(new Vector2(6, 8), action.ReadValue<Vector2>());
        runtime.Update(0.2); Assert.Equal(Vector2.Zero, action.ReadValue<Vector2>());
    }

    [Fact]
    public void FocusReset_CancelsWithoutARelease_AndRequiresNeutralBeforeReuse()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        runtime.Reset(0.1); runtime.Update(0.1);
        Assert.False(action.IsPressed); Assert.False(action.WasReleasedThisFrame()); Assert.True(action.WasCanceledThisFrame());
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.2); runtime.Update(0.2); Assert.False(action.IsPressed);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.3); runtime.Update(0.3);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.4); runtime.Update(0.4); Assert.True(action.IsPressed);
    }

    [Fact]
    public void DeviceFilters_DistinguishEmptyFromAllDevices()
    {
        using InputRuntime runtime = new();
        using InputActionMap map = new("Player");
        InputAction action = map.AddAction("Jump"); action.AddBinding("<Keyboard>/space");
        map.SetDevices([]); map.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0); Assert.False(action.IsPressed);
        map.SetDevices(null); runtime.Update(0.1); Assert.True(action.IsPressed);
    }

    [Fact]
    public void CallbackCanDisableAction_WithoutPerformingAfterStarted()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space");
        int performed = 0;
        action.Started += _ => action.Disable(); action.Performed += _ => performed++;
        action.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        Assert.False(action.Enabled); Assert.Equal(0, performed); Assert.Empty(runtime.EnabledActions);
    }

    [Fact]
    public void BadCallback_DoesNotPreventOtherSubscribersOrActions()
    {
        using InputRuntime runtime = new();
        using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space");
        bool called = false;
        action.Performed += _ => throw new InvalidOperationException("test callback");
        action.Performed += _ => called = true;
        action.Enable(runtime); runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        Assert.True(called);
    }

    [Fact]
    public void TextFocus_UsesLeasesAndSuppressesOnlyGameplayMaps()
    {
        using InputRuntime runtime = new();
        using InputActionAsset asset = InputActionDefaults.Create(); asset.Enable(runtime);
        object first = new(), second = new();
        runtime.SetTextInputFocus(first, true); runtime.SetTextInputFocus(second, true);
        runtime.SetTextInputFocus(first, false);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        Assert.False(asset["Gameplay/Jump"].IsPressed); Assert.True(asset["UI/Submit"].IsPressed);
        runtime.SetTextInputFocus(second, false); runtime.Update(0.1);
        Assert.False(asset["Gameplay/Jump"].IsPressed);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.2); runtime.Update(0.2);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.3); runtime.Update(0.3);
        Assert.True(asset["Gameplay/Jump"].IsPressed);
    }

    [Fact]
    public void InvalidEventsAndCrossRuntimeDevices_AreRejected()
    {
        using InputRuntime runtime = new(); using InputRuntime other = new();
        Assert.Throws<ArgumentException>(() => runtime.QueueStateEvent(other.Keyboard, "a", 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => runtime.QueueStateEvent(runtime.Keyboard, "a", float.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => runtime.QueueStateEvent(runtime.Keyboard, "a", 1, double.NaN));
        Assert.Throws<ArgumentException>(() => InputControlPath.Normalize("Keyboard/space"));
    }
}
