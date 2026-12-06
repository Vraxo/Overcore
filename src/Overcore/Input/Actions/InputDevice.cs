using System.Numerics;

namespace Overcore.InputSystem;

/// <summary>A backend-neutral device. Only its owning runtime mutates its state, on the engine thread.</summary>
public sealed class InputDevice
{
    private readonly Dictionary<string, Vector2> _state = new(StringComparer.OrdinalIgnoreCase);
    internal InputRuntime Runtime { get; }
    public int Id { get; }
    public InputDeviceLayout Layout { get; }
    public string Name { get; }
    public bool Connected { get; internal set; } = true;
    public IReadOnlyDictionary<string, Vector2> State => _state;

    internal InputDevice(InputRuntime runtime, int id, InputDeviceLayout layout, string name)
    {
        Runtime = runtime;
        Id = id;
        Layout = layout;
        Name = name;
    }

    public Vector2 ReadValue(string control)
    {
        string name = InputControlPath.NormalizeControl(Layout, control);
        int slash = name.LastIndexOf('/');
        if (slash > 0 && _state.TryGetValue(name[..slash], out Vector2 vector))
        {
            return name[(slash + 1)..] switch
            {
                "x" => new Vector2(vector.X, 0),
                "y" => new Vector2(vector.Y, 0),
                "up" => new Vector2(MathF.Max(0, vector.Y), 0),
                "down" => new Vector2(MathF.Max(0, -vector.Y), 0),
                "left" => new Vector2(MathF.Max(0, -vector.X), 0),
                "right" => new Vector2(MathF.Max(0, vector.X), 0),
                _ => Vector2.Zero
            };
        }
        return _state.GetValueOrDefault(name);
    }

    // Real analog sticks rarely return exactly to zero. A small physical neutral region is used only by
    // focus/rebinding safety gates; authored processors still control the value a game reads.
    internal bool IsNeutral(string control, Vector2 value) => value.LengthSquared() <=
        (Layout == InputDeviceLayout.Gamepad && control is "leftstick" or "rightstick" or "lefttrigger" or "righttrigger" ? 0.0225f : 0.000001f);

    internal bool NeedsNeutralAfterReset(string control) =>
        Layout != InputDeviceLayout.Mouse || control is not ("position" or "delta" or "scroll");

    internal void SetValue(string control, Vector2 value) => _state[control] = value;
    internal void Clear() => _state.Clear();
    public override string ToString() => $"{Name} ({Layout} #{Id})";
}

/// <summary>Layout paths such as &lt;Keyboard&gt;/space and &lt;Gamepad&gt;/leftStick. Case-insensitive, no wildcard magic.</summary>
public static class InputControlPath
{
    public static bool TryParse(string? path, out InputDeviceLayout layout, out string control)
    {
        layout = default;
        control = "";
        if (string.IsNullOrWhiteSpace(path) || path[0] != '<') return false;
        int end = path.IndexOf(">/", StringComparison.Ordinal);
        if (end < 2 || !Enum.TryParse(path[1..end], true, out layout) || !Enum.IsDefined(layout)) return false;
        control = NormalizeControl(layout, path[(end + 2)..]);
        return control.Length > 0 && !control.Contains(' ') && !control.Contains('<') && !control.Contains('>');
    }

    public static string Normalize(string path)
    {
        if (!TryParse(path, out InputDeviceLayout layout, out string control))
            throw new ArgumentException($"Invalid input control path '{path}'. Expected <Keyboard>, <Mouse> or <Gamepad>/control.", nameof(path));
        return $"<{layout}>/{control}";
    }

    public static string ForKey(Key key) => $"<Keyboard>/{NormalizeControl(InputDeviceLayout.Keyboard, key.ToString())}";

    public static string NormalizeControl(InputDeviceLayout layout, string control)
    {
        string value = control.Trim().ToLowerInvariant();
        if (layout != InputDeviceLayout.Keyboard) return value;
        if (value.StartsWith("number", StringComparison.Ordinal) && value.Length == 7 && char.IsAsciiDigit(value[6]))
            return value[6..];
        return value switch
        {
            "shiftleft" => "leftshift", "shiftright" => "rightshift",
            "controlleft" or "leftctrl" => "leftcontrol", "controlright" or "rightctrl" => "rightcontrol",
            "altleft" => "leftalt", "altright" => "rightalt",
            "winleft" => "leftmeta", "winright" => "rightmeta",
            "up" => "uparrow", "down" => "downarrow", "left" => "leftarrow", "right" => "rightarrow",
            "return" => "enter", "esc" => "escape",
            _ => value
        };
    }
}
