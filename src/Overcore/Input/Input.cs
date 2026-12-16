using System.Numerics;
using System.Text;

namespace Overcore;

public static class Input
{
    private static readonly HashSet<Key> _pressedKeys = new();
    private static readonly HashSet<Key> _justPressedKeys = new();
    private static readonly HashSet<Key> _justReleasedKeys = new();

    private static readonly HashSet<MouseButton> _pressedMouseButtons = new();
    private static readonly HashSet<MouseButton> _justPressedMouseButtons = new();
    private static readonly HashSet<MouseButton> _justReleasedMouseButtons = new();

    private static bool _isMouseLocked;
    private static string _textInput = String.Empty;
    public static Func<string?>? ReadClipboard { get; set; }
    public static Action<string>? WriteClipboard { get; set; }
    public static event Action<bool> OnLockStateChanged;

    /// <summary>Text characters received during the current input frame.</summary>
    public static string TextInput => _textInput;

    public static bool IsMouseLocked
    {
        get => _isMouseLocked;
        set
        {
            if (_isMouseLocked == value) return;
            _isMouseLocked = value;
            OnLockStateChanged?.Invoke(value);
        }
    }

    public static Vector2 MouseDelta { get; private set; }
    public static Vector2 MousePosition { get; private set; }
    public static Vector2 MouseWheelDelta { get; private set; }

    // Called by the active windowing system at the start of each frame.
    internal static void FrameStarted()
    {
        _justPressedKeys.Clear();
        _justReleasedKeys.Clear();
        _justPressedMouseButtons.Clear();
        _justReleasedMouseButtons.Clear();
        _textInput = String.Empty;
        MouseDelta = Vector2.Zero; // Always reset delta at the start of a frame.
        MouseWheelDelta = Vector2.Zero;
    }

    internal static void ClearState(double? timestamp = null)
    {
        InputSystem.InputSystem.Default.Reset(timestamp);
        _pressedKeys.Clear();
        _justPressedKeys.Clear();
        _justReleasedKeys.Clear();
        _pressedMouseButtons.Clear();
        _justPressedMouseButtons.Clear();
        _justReleasedMouseButtons.Clear();
        _textInput = String.Empty;
        MouseDelta = MouseWheelDelta = Vector2.Zero;
    }

    internal static void SetKeyState(Key key, bool isDown, double? timestamp = null)
    {
        if (key is Key.Unknown or Key.LastKey) return;

        if (isDown)
        {
            if (_pressedKeys.Add(key))
            {
                _justPressedKeys.Add(key);
                InputSystem.InputSystem.KeyChanged(key, true, timestamp);
            }
        }
        else
        {
            InputSystem.InputSystem.KeyChanged(key, false, timestamp);
            if (_pressedKeys.Remove(key)) _justReleasedKeys.Add(key);
        }
    }

    internal static void AddTextInput(int unicode)
    {
        if (Rune.TryCreate(unicode, out Rune rune) && !Rune.IsControl(rune))
        {
            _textInput += rune.ToString();
        }
    }

    internal static void AddTextInput(string? text)
    {
        if (String.IsNullOrEmpty(text))
        {
            return;
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!Rune.IsControl(rune))
            {
                _textInput += rune.ToString();
            }
        }
    }

    internal static void SetMouseButtonState(MouseButton button, bool isDown, double? timestamp = null)
    {
        if (button < MouseButton.Left || button >= MouseButton.LastButton) return;
        if (isDown)
        {
            if (_pressedMouseButtons.Add(button))
            {
                _justPressedMouseButtons.Add(button);
                InputSystem.InputSystem.MouseButtonChanged(button, true, timestamp);
            }
        }
        else
        {
            InputSystem.InputSystem.MouseButtonChanged(button, false, timestamp);
            if (_pressedMouseButtons.Remove(button)) _justReleasedMouseButtons.Add(button);
        }
    }

    internal static void SetMouseDelta(Vector2 delta, double? timestamp = null)
    {
        MouseDelta = delta;
        InputSystem.InputSystem.MouseValue("delta", delta, timestamp);
    }
    internal static void SetMousePosition(Vector2 position, double? timestamp = null)
    {
        MousePosition = position;
        InputSystem.InputSystem.MouseValue("position", position, timestamp);
    }
    internal static void SetMouseWheelDelta(Vector2 delta, double? timestamp = null)
    {
        MouseWheelDelta = delta;
        InputSystem.InputSystem.MouseValue("scroll", delta, timestamp);
    }

    public static string? TryReadClipboardText()
    {
        try { return ReadClipboard?.Invoke(); }
        catch { return null; }
    }

    public static void TryWriteClipboardText(string text)
    {
        try { WriteClipboard?.Invoke(text); }
        catch { /* Clipboard availability is platform- and permission-dependent. */ }
    }

    public static bool IsKeyDown(Key key) => _pressedKeys.Contains(key);
    public static bool WasKeyPressed(Key key) => _justPressedKeys.Contains(key);
    public static bool WasKeyReleased(Key key) => _justReleasedKeys.Contains(key);
    public static bool IsMouseButtonDown(MouseButton button) => _pressedMouseButtons.Contains(button);
    public static bool WasMouseButtonPressed(MouseButton button) => _justPressedMouseButtons.Contains(button);
    public static bool WasMouseButtonReleased(MouseButton button) => _justReleasedMouseButtons.Contains(button);
}