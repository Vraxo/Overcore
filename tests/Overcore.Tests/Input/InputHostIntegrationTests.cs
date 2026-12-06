using System.Numerics;
using Overcore.InputSystem;
using Overcore.Rendering.Headless;
using Xunit;
using ActionSystem = Overcore.InputSystem.InputSystem;

namespace Overcore.Tests.InputActions;

public class InputHostIntegrationTests
{
    [Fact]
    public void HeadlessHost_ForwardsTheSameEventsToActionsAndLegacyInput()
    {
        using HeadlessGameWindow window = new(32, 32);
        ActionSystem.Default.SetGameInputEnabled(true);
        HeadlessInput.Reset(); window.ProcessEvents();
        using InputAction jump = new("Jump"); jump.AddBinding("<Keyboard>/space"); jump.Enable();
        HeadlessInput.PressKey(Key.Space); HeadlessInput.ReleaseKey(Key.Space); window.ProcessEvents();
        Assert.True(jump.WasPressedThisFrame()); Assert.True(jump.WasReleasedThisFrame());
        Assert.True(global::Overcore.Input.WasKeyPressed(Key.Space)); Assert.True(global::Overcore.Input.WasKeyReleased(Key.Space));
        Assert.False(global::Overcore.Input.IsKeyDown(Key.Space));
        HeadlessInput.Reset(); window.ProcessEvents();
    }

    [Fact]
    public void FocusResetThenNewPressInTheSamePump_DoesNotReorderTheNewPressBeforeReset()
    {
        using HeadlessGameWindow window = new(32, 32);
        ActionSystem.Default.SetGameInputEnabled(true);
        HeadlessInput.Reset(); window.ProcessEvents();
        using InputAction jump = new("Jump"); jump.AddBinding("<Keyboard>/space"); jump.Enable();
        HeadlessInput.Reset(); HeadlessInput.PressKey(Key.Space); window.ProcessEvents();
        Assert.True(jump.IsPressed); Assert.True(global::Overcore.Input.IsKeyDown(Key.Space));
        HeadlessInput.ReleaseKey(Key.Space); window.ProcessEvents();
    }

    [Fact]
    public void FreshPhysicalKeyPressAfterFocusLoss_IsNotConfusedWithAHeldStateSnapshot()
    {
        using HeadlessGameWindow window = new(32, 32);
        ActionSystem.Default.SetGameInputEnabled(true); HeadlessInput.Reset(); window.ProcessEvents();
        using InputAction jump = new("Jump"); jump.AddBinding("<Keyboard>/space"); jump.Enable();
        HeadlessInput.PressKey(Key.Space); window.ProcessEvents(); Assert.True(jump.IsPressed);
        HeadlessInput.Reset(); window.ProcessEvents(); Assert.False(jump.IsPressed);
        // The release happened outside the window. This is a new non-repeat down edge, not a polling snapshot.
        HeadlessInput.PressKey(Key.Space); window.ProcessEvents(); Assert.True(jump.WasPerformedThisFrame());
        HeadlessInput.ReleaseKey(Key.Space); window.ProcessEvents();
    }

    [Fact]
    public void HeadlessGamepads_ReachActionsAndAreReleasedWhenViewerDisconnects()
    {
        using HeadlessGameWindow window = new(32, 32);
        ActionSystem.Default.SetGameInputEnabled(true);
        HeadlessInput.Reset(); window.ProcessEvents();
        using InputAction jump = new("Jump"); jump.AddBinding("<Gamepad>/buttonSouth"); jump.Enable();
        HeadlessInput.SetGamepad(0, "Test Pad", default); window.ProcessEvents();
        HeadlessInput.SetGamepad(0, "Test Pad", new(Vector2.Zero, Vector2.Zero, Vector2.Zero, 0, 0, GamepadButtons.South));
        window.ProcessEvents(); Assert.True(jump.IsPressed);
        HeadlessInput.DisconnectGamepads(); window.ProcessEvents();
        Assert.False(jump.IsPressed); Assert.False(jump.WasReleasedThisFrame());
    }

    [Fact]
    public void TransportGate_CancelsGameplayCallbacks_WhileAlwaysContextToolsContinue()
    {
        using InputRuntime runtime = new();
        using InputActionMap gameplay = new("Gameplay"); using InputActionMap tools = new("Tools") { Context = InputActionContext.Always };
        InputAction jump = gameplay.AddAction("Jump"); jump.AddBinding("<Keyboard>/space"); gameplay.Enable(runtime);
        InputAction debug = tools.AddAction("Debug"); debug.AddBinding("<Keyboard>/space"); tools.Enable(runtime);
        runtime.SetGameInputEnabled(false);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        Assert.False(jump.IsPressed); Assert.True(debug.WasPerformedThisFrame());
        runtime.SetGameInputEnabled(true); runtime.Update(0.1); Assert.False(jump.IsPressed);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 0, 0.2); runtime.Update(0.2);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0.3); runtime.Update(0.3); Assert.True(jump.IsPressed);
    }

    [Fact]
    public void InputAssetEditor_RejectsTraversalInvalidYamlAndExternalOverwrite()
    {
        string root = Path.Combine(Path.GetTempPath(), "OvercoreInputEditor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            string original = InputActionAssetFile.Create(root, "Controls.inputactions");
            Assert.Throws<ArgumentException>(() => InputActionAssetFile.Resolve(root, "../Outside.inputactions"));
            Assert.Throws<ArgumentException>(() => InputActionAssetFile.Resolve(root, "Scene.yaml"));
            Assert.Throws<FormatException>(() => InputActionAssetFile.Save(root, "Controls.inputactions", "Version: 999", original));
            File.AppendAllText(Path.Combine(root, "Controls.inputactions"), "\n# external edit\n");
            Assert.Throws<IOException>(() => InputActionAssetFile.Save(root, "Controls.inputactions", original, original));
            Assert.True(File.ReadAllText(Path.Combine(root, "Controls.inputactions")).EndsWith("# external edit\n", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }
}
