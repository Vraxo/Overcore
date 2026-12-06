using System.Globalization;
using System.Text;

namespace Overcore.InputSystem;

/// <summary>Call on the input thread; returns detached display text safe for a webview/UI thread.</summary>
public static class InputDiagnostics
{
    public static string Capture(InputRuntime runtime)
    {
        StringBuilder text = new();
        text.AppendLine(FormattableString.Invariant($"Input update {runtime.UpdateCount} · {runtime.Time:0.000}s · text focus: {runtime.TextInputFocused}"));
        text.AppendLine("DEVICES");
        foreach (InputDevice device in runtime.Devices.Where(device => device.Connected))
        {
            text.AppendLine($"  #{device.Id} {device.Name} ({device.Layout})");
            foreach (var (name, value) in device.State.Where(pair => pair.Value.LengthSquared() > 0.000001f))
                text.AppendLine(FormattableString.Invariant($"    {name}: ({value.X:0.###}, {value.Y:0.###})"));
        }
        text.AppendLine("ENABLED ACTIONS");
        foreach (InputAction action in runtime.EnabledActions)
        {
            string devices = action.Map?.Devices is { } filter ? string.Join(",", filter.Order()) : "all";
            text.AppendLine(FormattableString.Invariant($"  {action} [{action.Phase}] ({action.Value.X:0.###}, {action.Value.Y:0.###})"));
            text.AppendLine($"    devices={devices}; group={action.Map?.BindingMask ?? "all"}; control={action.ActiveControl?.ToString() ?? "none"}");
            text.AppendLine($"    binding={action.ActiveBinding?.Id.ToString() ?? "none"}; waiting for neutral={action.WaitingForNeutral}");
        }
        return text.ToString();
    }
}
