using System.Numerics;
using Overcore.InputSystem;
using Xunit;

namespace Overcore.Tests.InputActions;

public class InputTraceAndGamepadTests
{
    [Fact]
    public void StandardBrowserMapping_NormalizesAxesTriggersButtonsAndDpad()
    {
        float[] buttons = new float[17]; buttons[0] = 1; buttons[6] = 0.7f; buttons[12] = 1; buttons[15] = 1;
        GamepadState state = GamepadState.FromBrowser([0.25f, -0.5f, -0.75f, 1], buttons);
        Assert.Equal(new Vector2(0.25f, 0.5f), state.LeftStick);
        Assert.Equal(new Vector2(-0.75f, -1), state.RightStick);
        Assert.Equal(Vector2.One, state.Dpad); Assert.Equal(0.7f, state.LeftTrigger);
        Assert.Equal(GamepadButtons.South, state.Buttons);
    }

    [Fact]
    public void GamepadAdapter_SubmitsOnlyChanges_AndDisconnectCancelsActions()
    {
        using InputRuntime runtime = new(); using GamepadDeviceAdapter adapter = new(runtime);
        using InputAction action = new("Jump"); action.AddBinding("<Gamepad>/buttonSouth"); action.Enable(runtime);
        adapter.Submit(0, "Pad", default, 0); runtime.Update(0);
        GamepadState state = new(Vector2.Zero, Vector2.Zero, Vector2.Zero, 0, 0, GamepadButtons.South);
        adapter.Submit(0, "Pad", state, 0); runtime.Update(0); Assert.True(action.IsPressed);
        int events = 0; runtime.EventProcessed += _ => events++;
        adapter.Submit(0, "Pad", state, 0.1); runtime.Update(0.1); Assert.Equal(0, events);
        adapter.Remove(0, 0.2); runtime.Update(0.2);
        Assert.False(action.IsPressed); Assert.True(action.WasCanceledThisFrame()); Assert.False(action.WasReleasedThisFrame());
    }

    [Fact]
    public void TraceReplay_PreservesInputOrderCallbackPhasesValuesAndTimes()
    {
        using InputRuntime recording = new(); using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space"); action.Enable(recording);
        List<InputActionPhase> original = [];
        action.Started += call => original.Add(call.Phase); action.Performed += call => original.Add(call.Phase); action.Canceled += call => original.Add(call.Phase);
        using InputEventTrace trace = InputEventTrace.Record(recording);
        recording.QueueStateEvent(recording.Keyboard, "space", 1, 0.01);
        recording.QueueStateEvent(recording.Keyboard, "space", 0, 0.02); recording.Update(0.1); trace.Stop();
        using InputEventTrace loaded = InputEventTrace.FromJson(trace.ToJson());
        using InputRuntime playback = new(); using InputAction replayAction = new("Jump");
        replayAction.AddBinding("<Keyboard>/space"); replayAction.Enable(playback);
        List<InputActionPhase> replayed = []; double performedAt = -1;
        replayAction.Started += call => replayed.Add(call.Phase);
        replayAction.Performed += call => { replayed.Add(call.Phase); performedAt = call.Time; };
        replayAction.Canceled += call => replayed.Add(call.Phase);
        loaded.Replay(playback); playback.Update(0.1);
        Assert.Equal(original.ToArray(), replayed.ToArray()); Assert.Equal(0.01, performedAt);
        Assert.True(replayAction.WasPressedThisFrame()); Assert.True(replayAction.WasReleasedThisFrame());
    }

    [Fact]
    public void TraceRecording_IsBoundedAndDisposalUnsubscribes()
    {
        using InputRuntime runtime = new(); using InputEventTrace trace = InputEventTrace.Record(runtime, 1);
        runtime.QueueStateEvent(runtime.Keyboard, "a", 1, 0); runtime.QueueStateEvent(runtime.Keyboard, "a", 0, 0.1);
        runtime.Update(0.2); Assert.Single(trace.Events); Assert.True(trace.Truncated);
        trace.Stop(); runtime.QueueStateEvent(runtime.Keyboard, "b", 1, 0.3); runtime.Update(0.3); Assert.Single(trace.Events);
    }

    [Fact]
    public void FocusReset_DropsUnconsumedFixedEdges()
    {
        using InputRuntime runtime = new(); using InputAction action = new("Jump");
        action.AddBinding("<Keyboard>/space"); action.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        runtime.Reset(0.1); runtime.Update(0.1); runtime.BeginFixedUpdate();
        Assert.False(action.WasPressedThisFrame()); Assert.False(action.WasPerformedThisFrame());
        runtime.EndFixedUpdate();
    }
}
