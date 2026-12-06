using System.Text.Json;
using OvercoreEditorSession.Host;
using Xunit;

namespace OvercoreEditorSession.Tests;

public class GamepadProtocolTests
{
    [Fact]
    public void StandardSnapshot_IsDecodedWithoutChangingAxisConventionsInTheWireLayer()
    {
        Sink sink = new();
        string json = JsonSerializer.Serialize(new { type = "gamepad", index = 2, connected = true, name = "Pad", axes = new[] { 0.5f, -1f, 0, 0 }, buttons = new float[17] });
        Assert.True(ViewportProtocol.TryReadCommand(json, sink));
        Assert.Equal(2, sink.Index); Assert.Equal("Pad", sink.Name); Assert.True(sink.Connected);
        Assert.Equal(new[] { 0.5f, -1f, 0, 0 }, sink.Axes);
    }

    [Fact]
    public void Disconnect_DoesNotRequireStateArrays()
    {
        Sink sink = new();
        Assert.True(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":0,"connected":false}""", sink));
        Assert.False(sink.Connected); Assert.Empty(sink.Axes);
    }

    [Fact]
    public void InvalidIndicesArraySizesAndRanges_AreRejectedBeforeDispatch()
    {
        Sink sink = new();
        Assert.False(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":-1,"connected":false}""", sink));
        Assert.False(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":16,"connected":false}""", sink));
        Assert.False(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":"bad","connected":false}""", sink));
        Assert.False(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":0,"connected":true,"axes":[],"buttons":[]}""", sink));
        Assert.False(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":0,"connected":"true"}""", sink));
        Assert.False(ViewportProtocol.TryReadCommand("""{"type":"gamepad","index":0}""", sink));
        string invalidRange = JsonSerializer.Serialize(new { type = "gamepad", index = 0, connected = true, axes = new[] { 2f, 0, 0, 0 }, buttons = new float[17] });
        Assert.False(ViewportProtocol.TryReadCommand(invalidRange, sink)); Assert.Equal(0, sink.Calls);
    }

    private sealed class Sink : IViewportInputSink
    {
        public int Index, Calls; public string Name = ""; public float[] Axes = []; public bool Connected;
        public void GamepadChanged(int index, string name, float[] axes, float[] buttons, bool connected)
        { Index = index; Name = name; Axes = axes; Connected = connected; Calls++; }
        public void Resize(int width, int height) { }
        public void KeyChanged(string code, bool isDown) { }
        public void MouseButtonChanged(int button, bool isDown) { }
        public void MouseMoved(float deltaX, float deltaY) { }
        public void MouseMovedTo(float x, float y) { }
        public void Wheel(float x, float y) { }
        public void MouseLockChanged(bool locked) { }
        public void LookChanged(bool isDown) { }
        public void FocusLost() { }
        public void PageLog(string text) { }
    }
}
