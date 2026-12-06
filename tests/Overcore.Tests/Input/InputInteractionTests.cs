using Overcore.InputSystem;
using Xunit;

namespace Overcore.Tests.InputActions;

public class InputInteractionTests
{
    private static InputAction Create(InputRuntime runtime, InputInteractionType interaction)
    {
        InputAction action = new("Action") { Interaction = new() { Type = interaction, Duration = 0.25, TapDelay = 0.2 } };
        action.AddBinding("<Keyboard>/space"); action.Enable(runtime); return action;
    }

    [Fact]
    public void Hold_PerformsAtThresholdEvenWhenNoNewHardwareEventArrives()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Hold);
        double performedAt = -1; action.Performed += call => performedAt = call.Time;
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.1); runtime.Update(0.2);
        Assert.Equal(-1, performedAt);
        runtime.Update(0.6); Assert.Equal(0.35, performedAt);
        runtime.Update(1); Assert.False(action.WasPerformedThisFrame());
    }

    [Fact]
    public void TimerCallbackDisablingItsAction_CannotSendCancellationBackwardsInTime()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Hold);
        List<double> times = [];
        action.Performed += context => { times.Add(context.Time); action.Disable(); };
        action.Canceled += context => times.Add(context.Time);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        runtime.QueueStateEvent(runtime.Keyboard, "a", 1, 1); runtime.Update(1);
        Assert.Equal(new[] { 0.25, 1 }, times.ToArray());
    }

    [Fact]
    public void Hold_ReleasedBeforeThreshold_CancelsWithoutPerforming()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Hold);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.1);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.2); runtime.Update(0.6);
        Assert.False(action.WasPerformedThisFrame()); Assert.True(action.WasCanceledThisFrame());
    }

    [Fact]
    public void Hold_ReleaseExactlyAtThreshold_PerformsBeforeCanceling()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Hold);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.25); runtime.Update(1);
        Assert.True(action.WasPerformedThisFrame()); Assert.True(action.WasCanceledThisFrame());
    }

    [Fact]
    public void Tap_PerformsOnRelease_AndDoesNotReportASuccessAsCancellation()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Tap);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.1); runtime.Update(0.1);
        Assert.False(action.WasPerformedThisFrame());
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.2); runtime.Update(0.2);
        Assert.True(action.WasPerformedThisFrame()); Assert.False(action.WasCanceledThisFrame());
        Assert.Equal(InputActionPhase.Waiting, action.Phase);
    }

    [Fact]
    public void Tap_HeldTooLong_TimesOutWithoutWaitingForRelease()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Tap);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0.3);
        Assert.True(action.WasCanceledThisFrame()); Assert.False(action.WasPerformedThisFrame());
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.4); runtime.Update(0.4);
        Assert.False(action.WasPerformedThisFrame());
    }

    [Fact]
    public void MultiTap_RequiresTapCountAndMaximumGap()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.MultiTap);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.01);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.02);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.1);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.12);
        runtime.Update(0.2); Assert.True(action.WasPerformedThisFrame());
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.3);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.31);
        runtime.Update(0.6); Assert.False(action.WasPerformedThisFrame()); Assert.True(action.WasCanceledThisFrame());
    }

    [Fact]
    public void ReleaseOnly_AndPressAndRelease_HaveExplicitSemantics()
    {
        using InputRuntime runtime = new(); using InputAction action = Create(runtime, InputInteractionType.Press);
        action.Interaction.PressBehavior = InputPressBehavior.ReleaseOnly;
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        Assert.True(action.WasPressedThisFrame()); Assert.False(action.WasPerformedThisFrame());
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.1); runtime.Update(0.1); Assert.True(action.WasPerformedThisFrame());
        action.Interaction.PressBehavior = InputPressBehavior.PressAndRelease;
        int count = 0; action.Performed += _ => count++;
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.2);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.3); runtime.Update(0.3);
        Assert.Equal(2, count);
    }
}
