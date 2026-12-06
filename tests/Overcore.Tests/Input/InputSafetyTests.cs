using System.Numerics;
using System.Text.Json;
using Overcore.Components;
using Overcore.InputSystem;
using Xunit;

namespace Overcore.Tests.InputActions;

public class InputSafetyTests
{
    [Fact]
    public void FocusReset_IsAtomicAcrossDevices_AndCannotPerformFromAFallbackHeldController()
    {
        using InputRuntime runtime = new(); using InputAction move = new("Move", InputActionType.Value, InputValueType.Vector2);
        InputDevice first = runtime.AddDevice(InputDeviceLayout.Gamepad), second = runtime.AddDevice(InputDeviceLayout.Gamepad);
        move.AddBinding("<Gamepad>/leftStick"); move.Enable(runtime); int performed = 0;
        move.Performed += _ => performed++;
        runtime.QueueStateEvent(first, "leftStick", Vector2.UnitX, 0);
        runtime.QueueStateEvent(second, "leftStick", Vector2.UnitY, 0); runtime.Update(0);
        int before = performed;
        runtime.Reset(0.1); runtime.Update(0.1);
        Assert.Equal(before, performed); Assert.Equal(Vector2.Zero, move.ReadValue<Vector2>());
        Assert.True(move.WasCanceledThisFrame()); Assert.False(move.WasPerformedThisFrame());
    }

    [Fact]
    public void PointerPositionDeltaAndWheel_AreNotHeldButtons_AndRemainUsableAfterReset()
    {
        using InputRuntime runtime = new(); using InputActionAsset asset = InputActionDefaults.Create(); asset.Enable(runtime);
        runtime.QueueStateEvent(runtime.Mouse, "position", new Vector2(100, 100), 0);
        runtime.QueueDeltaEvent(runtime.Mouse, "delta", new Vector2(10, 20), 0);
        runtime.QueueDeltaEvent(runtime.Mouse, "scroll", Vector2.One, 0); runtime.Update(0);
        runtime.Reset(0.1); runtime.Update(0.1);
        runtime.QueueStateEvent(runtime.Mouse, "position", new Vector2(200, 200), 0.2);
        runtime.QueueDeltaEvent(runtime.Mouse, "delta", new Vector2(30, 40), 0.2);
        runtime.QueueDeltaEvent(runtime.Mouse, "scroll", Vector2.UnitY, 0.2); runtime.Update(0.2);
        Assert.Equal(new Vector2(200), asset["UI/Point"].ReadValue<Vector2>());
        Assert.Equal(new Vector2(30, 40), asset["Gameplay/Look"].ReadValue<Vector2>());
        Assert.Equal(Vector2.UnitY, asset["UI/ScrollWheel"].ReadValue<Vector2>());
    }

    [Fact]
    public void FocusReset_UsesAPhysicalNeutralRegionForNoisyAnalogControls()
    {
        using InputRuntime runtime = new(); using InputAction move = new("Move", InputActionType.Value, InputValueType.Vector2);
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad); move.AddBinding("<Gamepad>/leftStick"); move.Enable(runtime);
        runtime.QueueStateEvent(pad, "leftStick", Vector2.UnitX, 0); runtime.Update(0);
        runtime.Reset(0.1); runtime.Update(0.1);
        runtime.QueueStateEvent(pad, "leftStick", new Vector2(0.02f, -0.03f), 0.2); runtime.Update(0.2);
        Assert.Equal(Vector2.Zero, move.ReadValue<Vector2>());
        runtime.QueueStateEvent(pad, "leftStick", Vector2.UnitY, 0.3); runtime.Update(0.3);
        Assert.Equal(Vector2.UnitY, move.ReadValue<Vector2>());
    }

    [Fact]
    public void DeviceReset_CancelsAHoldTimerWithoutPerformingAReleaseInteraction()
    {
        using InputRuntime runtime = new(); using InputAction hold = new("Hold");
        hold.AddBinding("<Keyboard>/space"); hold.Interaction = new() { Type = InputInteractionType.Hold, Duration = 1 };
        hold.Enable(runtime); int performed = 0; hold.Performed += _ => performed++;
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        runtime.ResetDevice(runtime.Keyboard, 0.2); runtime.Update(2);
        Assert.Equal(0, performed); Assert.False(hold.InProgress); Assert.False(hold.WasReleasedThisFrame());
    }

    [Fact]
    public void CanceledEdges_AreBufferedForExactlyOneFixedStep()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.1); runtime.Update(0.2); runtime.Update(0.3);
        Assert.False(action.WasCanceledThisFrame());
        runtime.BeginFixedUpdate(); Assert.True(action.WasCanceledThisFrame()); runtime.EndFixedUpdate();
        runtime.BeginFixedUpdate(); Assert.False(action.WasCanceledThisFrame()); runtime.EndFixedUpdate();
    }

    [Fact]
    public void BooleanReadsAndCallbackSnapshots_RespectConfiguredThresholdsAndHysteresis()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Fire") { PressPoint = 0.2f };
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad); action.AddBinding("<Gamepad>/rightTrigger"); action.Enable(runtime);
        InputActionCallbackContext snapshot = default; action.Performed += context => snapshot = context;
        runtime.QueueStateEvent(pad, "rightTrigger", 0.3f, 0); runtime.Update(0);
        Assert.True(action.ReadValue<bool>()); Assert.True(snapshot.ReadValue<bool>());
        runtime.QueueStateEvent(pad, "rightTrigger", 0.18f, 0.1); runtime.Update(0.1); Assert.True(action.ReadValue<bool>());
        runtime.QueueStateEvent(pad, "rightTrigger", 0, 0.2); runtime.Update(0.2);
        Assert.False(action.ReadValue<bool>()); Assert.True(snapshot.ReadValue<bool>());
    }

    [Fact]
    public void DeviceFiltersCannotBeMovedToAnotherRuntimeEvenWhenConfiguredBeforeEnable()
    {
        using InputRuntime first = new(), second = new(); using InputActionMap map = new("Player");
        InputAction action = map.AddAction("Jump"); action.AddBinding("<Keyboard>/space");
        map.SetDevices([first.Keyboard]);
        Assert.Throws<InvalidOperationException>(() => action.Enable(second)); Assert.False(action.Enabled);
        map.SetDevices(null); map.Enable(second); Assert.True(action.Enabled);
    }

    [Fact]
    public void CompositeRootOverrides_AreRejectedBeforeAnyExistingOverrideIsRemoved()
    {
        using InputActionAsset asset = InputActionDefaults.Create(); InputAction jump = asset["Gameplay/Jump"];
        jump.ApplyBindingOverride(jump.Bindings[0].Id, "<Keyboard>/j");
        string invalid = JsonSerializer.Serialize(new InputActionAsset.OverrideDocument
        {
            AssetId = asset.Id,
            Bindings = [new() { Id = asset["Gameplay/Move"].Bindings[0].Id, Path = "<Keyboard>/i" }]
        });
        Assert.Throws<FormatException>(() => asset.LoadBindingOverridesFromJson(invalid));
        Assert.Equal("<Keyboard>/j", jump.Bindings[0].EffectivePath);
    }

    [Fact]
    public void Rebinding_RespectsPlayerDeviceFilters_AndFocusLossCancelsTheCapture()
    {
        using InputRuntime runtime = new(); using InputActionMap map = new("Player");
        InputDevice first = runtime.AddDevice(InputDeviceLayout.Gamepad), second = runtime.AddDevice(InputDeviceLayout.Gamepad);
        InputAction jump = map.AddAction("Jump"); InputBinding binding = jump.AddBinding("<Gamepad>/buttonSouth");
        map.SetDevices([first]); map.Enable(runtime);
        using InputRebindingOperation operation = jump.PerformInteractiveRebinding(binding.Id).Start();
        runtime.QueueStateEvent(second, "buttonNorth", 1, 0); runtime.Update(0);
        Assert.False(operation.IsCompleted);
        runtime.Reset(0.1); runtime.Update(0.1);
        Assert.True(operation.IsCanceled); Assert.True(jump.Enabled); Assert.Null(binding.OverridePath);
    }

    [Fact]
    public void ARebindOnADisposedRuntimeFailsBeforeTakingOwnershipOfTheAction()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump"); InputBinding binding = action.AddBinding("<Keyboard>/space");
        runtime.Dispose();
        using InputRebindingOperation operation = action.PerformInteractiveRebinding(binding.Id, runtime);
        Assert.Throws<ObjectDisposedException>(() => operation.Start()); Assert.False(operation.IsStarted);
    }

    [Fact]
    public void GamepadConnectionWithHeldButtons_IsNeutralGatedForAllHostBackends()
    {
        using InputRuntime runtime = new(); using GamepadDeviceAdapter adapter = new(runtime); using InputAction action = new("Jump");
        action.AddBinding("<Gamepad>/buttonSouth"); action.Enable(runtime);
        GamepadState held = new(Vector2.Zero, Vector2.Zero, Vector2.Zero, 0, 0, GamepadButtons.South);
        adapter.Submit(0, "Pad", held, 0); runtime.Update(0); Assert.False(action.IsPressed);
        adapter.Submit(0, "Pad", default, 0.1); runtime.Update(0.1);
        adapter.Submit(0, "Pad", held, 0.2); runtime.Update(0.2); Assert.True(action.IsPressed);
    }

    [Fact]
    public void SamePumpReplacement_RegainsPlayerPairingEvenIfAddedBeforeTheQueuedRemoval()
    {
        using InputRuntime runtime = new(); using GamepadDeviceAdapter adapter = new(runtime);
        using InputActionAsset source = InputActionDefaults.Create(); PlayerInput player = new();
        try
        {
            adapter.Submit(0, "Pad", default, 0); runtime.Update(0);
            InputDevice old = adapter.GetDevice(0)!;
            player.SetActions(source, runtime); player.PairDevices([old]); player.OnEnable();
            adapter.Remove(0, 0.1); adapter.Submit(0, "Pad", default, 0.1);
            InputDevice replacement = adapter.GetDevice(0)!;
            runtime.Update(0.1);
            Assert.Equal(new[] { replacement }, player.Devices.ToArray()); Assert.False(old.Connected);
            adapter.Submit(0, "Pad", new(Vector2.Zero, Vector2.Zero, Vector2.Zero, 0, 0, GamepadButtons.South), 0.2);
            runtime.Update(0.2); Assert.True(player.Actions!["Gameplay/Jump"].IsPressed);
        }
        finally { player.OnDestroy(); }
    }

    [Fact]
    public void TraceReplay_PreservesGlobalFocusResetsAndTheirNeutralGates()
    {
        using InputRuntime recording = new(); using InputEventTrace trace = InputEventTrace.Record(recording);
        recording.QueueStateEvent(recording.Keyboard, "space", 1, 0); recording.Reset(0.1);
        recording.QueueStateEvent(recording.Keyboard, "space", 1, 0.2); recording.Update(0.3); trace.Stop();
        using InputRuntime playback = new(); using InputAction action = new("Jump"); action.AddBinding("<Keyboard>/space"); action.Enable(playback);
        using InputEventTrace saved = InputEventTrace.FromJson(trace.ToJson()); saved.Replay(playback); playback.Update(0.3);
        Assert.False(action.IsPressed); Assert.True(action.WasCanceledThisFrame()); Assert.False(action.WasPerformedThisFrame());
        playback.QueueStateEvent(playback.Keyboard, "space", 0, 0.4); playback.Update(0.4);
        playback.QueueStateEvent(playback.Keyboard, "space", 1, 0.5); playback.Update(0.5); Assert.True(action.IsPressed);
    }
}
