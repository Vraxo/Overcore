using System.Numerics;

namespace Overcore.InputSystem;

public enum InputDeviceLayout { Keyboard, Mouse, Gamepad }
public enum InputDeviceChange { Added, Removed, Reset }
public enum InputActionType { Button, Value, PassThrough }
public enum InputValueType { Axis, Vector2 }
public enum InputActionPhase { Disabled, Waiting, Started, Performed, Canceled }
public enum InputActionContext { Gameplay, UI, Always }
public enum InputCompositeType { None, Axis, Vector2, Modifier }
public enum InputInteractionType { Press, Hold, Tap, MultiTap }
public enum InputPressBehavior { PressOnly, ReleaseOnly, PressAndRelease }
public enum InputProcessorType { DeadZone, Normalize, Scale, Invert, Clamp }

/// <summary>A physical control. Paths describe layouts, while Device identifies a particular controller.</summary>
public readonly record struct InputControl(InputDevice Device, string Name)
{
    public string Path => $"<{Device.Layout}>/{Name}";
    public Vector2 Value => Device.ReadValue(Name);
    public override string ToString() => $"{Device.Name} #{Device.Id}: {Path}";
}

/// <summary>The value at the time of a callback, not a later poll of a potentially changed action.</summary>
public readonly record struct InputActionCallbackContext(
    InputAction Action, InputActionPhase Phase, double Time, InputControl? Control, Vector2 Value)
{
    public bool IsPressed { get; init; }
    public T ReadValue<T>() where T : struct => typeof(T) == typeof(bool) ? (T)(object)IsPressed : InputValues.Read<T>(Value);
    public bool Started => Phase == InputActionPhase.Started;
    public bool Performed => Phase == InputActionPhase.Performed;
    public bool Canceled => Phase == InputActionPhase.Canceled;
}

internal static class InputValues
{
    internal static T Read<T>(Vector2 value) where T : struct
    {
        if (typeof(T) == typeof(float)) return (T)(object)value.X;
        if (typeof(T) == typeof(Vector2)) return (T)(object)value;
        if (typeof(T) == typeof(bool)) return (T)(object)(value.LengthSquared() >= 0.25f);
        throw new NotSupportedException($"Input values support float, Vector2 and bool, not {typeof(T).Name}.");
    }

    internal static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

/// <summary>State-free processing, in authored order. Stick dead zones are radial; scalar dead zones preserve sign.</summary>
public sealed class InputProcessor
{
    public InputProcessorType Type { get; set; }
    public float X { get; set; } = 1f;
    public float Y { get; set; } = 1f;
    public float Min { get; set; } = 0.125f;
    public float Max { get; set; } = 1f;

    internal Vector2 Process(Vector2 value, InputValueType valueType)
    {
        switch (Type)
        {
            case InputProcessorType.DeadZone:
                float magnitude = valueType == InputValueType.Vector2 ? value.Length() : MathF.Abs(value.X);
                float scaled = Math.Clamp((magnitude - Min) / MathF.Max(0.000001f, Max - Min), 0f, 1f);
                return magnitude > 0 ? value * (scaled / magnitude) : Vector2.Zero;
            case InputProcessorType.Normalize:
                return value.LengthSquared() > 0 ? Vector2.Normalize(value) : value;
            case InputProcessorType.Scale:
                return value * new Vector2(X, Y);
            case InputProcessorType.Invert:
                return new Vector2(X != 0 ? -value.X : value.X, Y != 0 ? -value.Y : value.Y);
            case InputProcessorType.Clamp:
                return Vector2.Clamp(value, new Vector2(Min), new Vector2(Max));
            default:
                throw new ArgumentOutOfRangeException(nameof(Type));
        }
    }

    internal InputProcessor Clone() => (InputProcessor)MemberwiseClone();
}

/// <summary>Button interaction settings. Duration is the hold threshold or maximum duration of a tap.</summary>
public sealed class InputInteraction
{
    public InputInteractionType Type { get; set; }
    public InputPressBehavior PressBehavior { get; set; }
    public double Duration { get; set; } = 0.4;
    public double TapDelay { get; set; } = 0.3;
    public int TapCount { get; set; } = 2;
    internal InputInteraction Clone() => (InputInteraction)MemberwiseClone();
}

/// <summary>A binding group and the layouts needed to use it. Devices are paired by PlayerInput, never by a binding path.</summary>
public sealed class InputControlScheme
{
    public string Name { get; set; } = "";
    public string BindingGroup { get; set; } = "";
    public List<InputDeviceLayout> RequiredDevices { get; set; } = [];
    internal InputControlScheme Clone() => new()
    {
        Name = Name, BindingGroup = BindingGroup, RequiredDevices = [.. RequiredDevices]
    };
}
