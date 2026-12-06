using System.Numerics;
using Overcore.InputSystem;
using Xunit;

namespace Overcore.Tests.InputActions;

public class InputRebindingTests
{
    [Fact]
    public void Rebind_CapturesANewPress_RestoresEnableState_AndDoesNotTriggerTheCapturedPress()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump");
        InputBinding binding = action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        using InputRebindingOperation operation = action.PerformInteractiveRebinding(binding.Id).Start();
        Assert.False(action.Enabled);
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.1); runtime.Update(0.1);
        Assert.True(operation.IsCompleted); Assert.True(action.Enabled); Assert.False(action.WasPerformedThisFrame());
        Assert.Equal("<Keyboard>/j", binding.EffectivePath);
        runtime.QueueStateEvent(runtime.Keyboard, "j", 0, 0.2); runtime.Update(0.2);
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.3); runtime.Update(0.3);
        Assert.True(action.WasPerformedThisFrame());
    }

    [Fact]
    public void Rebind_IgnoresAlreadyHeldControlsAndPointerMotion()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump");
        InputBinding binding = action.AddBinding("<Keyboard>/space");
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0); runtime.Update(0);
        using InputRebindingOperation operation = action.PerformInteractiveRebinding(binding.Id, runtime).Start();
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.1);
        runtime.QueueStateEvent(runtime.Mouse, "position", new Vector2(100, 200), 0.1); runtime.Update(0.1);
        Assert.False(operation.IsCompleted);
        runtime.QueueStateEvent(runtime.Keyboard, "j", 0, 0.2); runtime.Update(0.2);
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.3); runtime.Update(0.3);
        Assert.True(operation.IsCompleted); Assert.False(action.Enabled);
    }

    [Fact]
    public void Rebind_CancelAndTimeoutLeaveBindingsUnchanged()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump");
        InputBinding binding = action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        using (InputRebindingOperation operation = action.PerformInteractiveRebinding(binding.Id).Start())
        {
            runtime.QueueStateEvent(runtime.Keyboard, "escape", 1, 0.1); runtime.Update(0.1);
            Assert.True(operation.IsCanceled); Assert.True(action.Enabled);
        }
        using (InputRebindingOperation operation = action.PerformInteractiveRebinding(binding.Id))
        {
            operation.Timeout = 0.5; operation.Start(); runtime.Update(1);
            Assert.True(operation.IsCanceled); Assert.True(action.Enabled);
        }
        Assert.Null(binding.OverridePath);
    }

    [Fact]
    public void ExternalDisable_CancelsRebindingWithoutResurrectingAction()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump");
        InputBinding binding = action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        using InputRebindingOperation operation = action.PerformInteractiveRebinding(binding.Id).Start();
        action.Disable();
        runtime.QueueStateEvent(runtime.Keyboard, "j", 1, 0.1); runtime.Update(0.1);
        Assert.True(operation.IsCanceled); Assert.False(action.Enabled); Assert.Null(binding.OverridePath);
    }

    [Fact]
    public void CompositePart_RebindsIndependentlyOfTheOtherParts()
    {
        using InputRuntime runtime = new(); using InputActionAsset asset = InputActionDefaults.Create();
        InputAction move = asset["Gameplay/Move"]; InputBinding binding = move.Bindings[0];
        move.Enable(runtime);
        using InputRebindingOperation operation = move.PerformInteractiveRebinding(binding.Parts[0].Id).Start();
        runtime.QueueStateEvent(runtime.Keyboard, "i", 1, 0.1); runtime.Update(0.1);
        Assert.Equal("<Keyboard>/i", binding.Parts[0].EffectivePath);
        Assert.Equal("<Keyboard>/s", binding.Parts[1].EffectivePath);
    }
}
