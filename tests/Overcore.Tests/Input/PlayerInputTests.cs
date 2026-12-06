using Overcore.Components;
using Overcore.InputSystem;
using Xunit;

namespace Overcore.Tests.InputActions;

public class PlayerInputTests
{
    [Fact]
    public void TwoPlayers_OwnSeparateActions_AndOnlyTheirPairedController()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        InputDevice firstPad = runtime.AddDevice(InputDeviceLayout.Gamepad, "First");
        InputDevice secondPad = runtime.AddDevice(InputDeviceLayout.Gamepad, "Second");
        PlayerInput first = new(), second = new();
        try
        {
            first.SetActions(source, runtime); second.SetActions(source, runtime);
            first.PairDevices([firstPad]); second.PairDevices([secondPad]);
            first.OnEnable(); second.OnEnable();
            runtime.QueueStateEvent(firstPad, "buttonSouth", 1, 0); runtime.Update(0);
            Assert.True(first.Actions!["Gameplay/Jump"].IsPressed);
            Assert.False(second.Actions!["Gameplay/Jump"].IsPressed);
            Assert.False(source["Gameplay/Jump"].Enabled);
            Assert.NotSame(first.Actions, second.Actions);
            Assert.Throws<InvalidOperationException>(() => second.PairDevices([firstPad]));
        }
        finally { first.OnDestroy(); second.OnDestroy(); }
        Assert.Empty(runtime.EnabledActions);
    }

    [Fact]
    public void SwitchingMaps_CancelsGameplay_AndEnablesTheMenu()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        PlayerInput player = new();
        try
        {
            player.SetActions(source, runtime); player.OnEnable();
            runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
            Assert.True(player.Actions!["Gameplay/Jump"].IsPressed);
            player.SwitchCurrentActionMap("UI");
            Assert.False(player.Actions["Gameplay/Jump"].Enabled);
            runtime.Update(0.1); Assert.False(player.Actions["UI/Submit"].IsPressed);
            runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.15); runtime.Update(0.15);
            runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.18); runtime.Update(0.18);
            Assert.True(player.Actions["UI/Submit"].IsPressed);
            player.DeactivateInput(); runtime.Update(0.2); Assert.Empty(runtime.EnabledActions);
            player.ActivateInput(); Assert.True(player.Actions["UI/Submit"].Enabled);
        }
        finally { player.OnDestroy(); }
    }

    [Fact]
    public void SinglePlayer_AutoSwitchesSchemesBeforeResolvingTheFirstButton()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad, "Pad"); PlayerInput player = new();
        try
        {
            player.SetActions(source, runtime); player.OnEnable();
            Assert.Equal("KeyboardMouse", player.CurrentControlScheme);
            runtime.QueueStateEvent(pad, "buttonSouth", 1, 0.01);
            runtime.QueueStateEvent(pad, "buttonSouth", 0, 0.02); runtime.Update(0.03);
            Assert.Equal("Gamepad", player.CurrentControlScheme);
            Assert.True(player.Actions!["Gameplay/Jump"].WasPerformedThisFrame());
        }
        finally { player.OnDestroy(); }
    }

    [Fact]
    public void Disconnect_CancelsPlayerInput_AndReconnectRestoresAMatchingUnclaimedDevice()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad, "Pad"); PlayerInput player = new();
        int lost = 0, regained = 0;
        try
        {
            player.SetActions(source, runtime); player.PairDevices([pad]); player.OnEnable();
            player.DeviceLost += _ => lost++; player.DeviceRegained += _ => regained++;
            runtime.QueueStateEvent(pad, "buttonSouth", 1, 0); runtime.Update(0);
            runtime.RemoveDevice(pad, 0.1); runtime.Update(0.1);
            Assert.False(player.Actions!["Gameplay/Jump"].IsPressed); Assert.Equal(1, lost);
            InputDevice replacement = runtime.AddDevice(InputDeviceLayout.Gamepad, "Pad");
            runtime.QueueStateEvent(replacement, "buttonSouth", 1, 0.2); runtime.Update(0.2);
            Assert.Equal(1, regained); Assert.True(player.Actions["Gameplay/Jump"].IsPressed);
        }
        finally { player.OnDestroy(); }
    }

    [Fact]
    public void ExplicitDeviceSharing_SurvivesAControllerReconnect()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        InputDevice pad = runtime.AddDevice(InputDeviceLayout.Gamepad, "Shared"); PlayerInput first = new(), second = new();
        try
        {
            first.SetActions(source, runtime); second.SetActions(source, runtime);
            first.PairDevices([pad]); first.OnEnable(); second.PairDevices([pad], allowSharedDevices: true); second.OnEnable();
            runtime.RemoveDevice(pad, 0); runtime.Update(0);
            InputDevice replacement = runtime.AddDevice(InputDeviceLayout.Gamepad, "Shared");
            Assert.Equal(new[] { replacement }, first.Devices.ToArray()); Assert.Equal(new[] { replacement }, second.Devices.ToArray());
        }
        finally { first.OnDestroy(); second.OnDestroy(); }
    }

    [Fact]
    public void DisablingPlayer_CancelsOutstandingRebindsAndRemovesSubscriptions()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create(); PlayerInput player = new();
        try
        {
            player.SetActions(source, runtime); player.OnEnable();
            InputAction action = player.Actions!["Gameplay/Jump"];
            using InputRebindingOperation operation = action.PerformInteractiveRebinding(action.Bindings[0].Id).Start();
            player.OnDisable(); runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.1); runtime.Update(0.1);
            Assert.True(operation.IsCanceled); Assert.Empty(runtime.EnabledActions);
        }
        finally { player.OnDestroy(); }
    }
}
