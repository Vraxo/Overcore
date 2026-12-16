using Overcore.Core.Logging;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Overcore.Components;

/// <summary>A single-line text entry control. Attach a <see cref="Text"/> for its value and an optional <see cref="Image"/> background.</summary>
public sealed class InputField : Component
{
    private string _value = String.Empty;
    private int _maxLength = 256;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();

    public string Value
    {
        get => _value;
        set
        {
            _undo.Clear();
            _redo.Clear();
            SetValue(Sanitize(value));
        }
    }

    public string Placeholder { get; set; } = String.Empty;
    public System.Numerics.Vector3 PlaceholderColor { get; set; } = new(0.55f, 0.55f, 0.58f);
    public bool Interactable { get; set; } = true;
    public bool ReadOnly { get; set; }

    /// <summary>Maximum UTF-16 code units; zero means unlimited.</summary>
    public int MaxLength
    {
        get => _maxLength;
        set
        {
            _maxLength = Math.Max(0, value);
            Value = _value;
        }
    }

    /// <summary>Current insertion point in UTF-16 code units; runtime-only.</summary>
    internal int CaretPosition { get; private set; }
    private int _selectionAnchor;
    private long _caretActivityTimestamp = Stopwatch.GetTimestamp();
    internal bool IsCaretVisible => Stopwatch.GetElapsedTime(_caretActivityTimestamp).TotalMilliseconds % 1000d < 560d;
    internal float ScrollOffset { get; private set; }
    internal int SelectionStart => Math.Min(CaretPosition, _selectionAnchor);
    internal int SelectionEnd => Math.Max(CaretPosition, _selectionAnchor);
    internal bool HasSelection => SelectionStart != SelectionEnd;
    internal string SelectedText => HasSelection ? _value[SelectionStart..SelectionEnd] : String.Empty;

    /// <summary>Raised when the text value changes.</summary>
    public event Action<string>? ValueChanged;

    /// <summary>Raised when editing ends, for example after the user presses Enter or focuses another control.</summary>
    public event Action<string>? EndEdit;

    internal void InsertText(string text)
    {
        if (ReadOnly || String.IsNullOrEmpty(text))
        {
            return;
        }

        StringBuilder inserted = new();
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                continue;
            }

            string value = rune.ToString();
            int retainedLength = _value.Length - (SelectionEnd - SelectionStart);
            if (_maxLength == 0 || retainedLength + inserted.Length + value.Length <= _maxLength)
            {
                inserted.Append(value);
            }
        }

        if (inserted.Length == 0)
        {
            return;
        }

        int insertionPoint = SelectionStart;
        string updated = _value.Remove(SelectionStart, SelectionEnd - SelectionStart)
            .Insert(insertionPoint, inserted.ToString());
        CaretPosition = insertionPoint + inserted.Length;
        _selectionAnchor = CaretPosition;
        MarkCaretActivity();
        SetValue(updated, updateCaret: false, recordUndo: true);
    }

    internal void SelectAll()
    {
        _selectionAnchor = 0;
        CaretPosition = _value.Length;
        MarkCaretActivity();
    }

    internal void SelectWordAt(int position)
    {
        if (_value.Length == 0) return;
        int index = Math.Clamp(position, 0, _value.Length);
        if (index == _value.Length) index = PreviousCharacterIndex(_value, index);
        if (!IsWordCharacterAt(_value, index))
        {
            int start = index;
            int end = NextCharacterIndex(_value, index);
            _selectionAnchor = start;
            CaretPosition = end;
            MarkCaretActivity();
            return;
        }

        int wordStart = index;
        while (wordStart > 0)
        {
            int previous = PreviousCharacterIndex(_value, wordStart);
            if (!IsWordCharacterAt(_value, previous)) break;
            wordStart = previous;
        }
        int wordEnd = NextCharacterIndex(_value, index);
        while (wordEnd < _value.Length && IsWordCharacterAt(_value, wordEnd))
            wordEnd = NextCharacterIndex(_value, wordEnd);
        _selectionAnchor = wordStart;
        CaretPosition = wordEnd;
        MarkCaretActivity();
    }

    private static bool IsWordCharacterAt(string value, int index)
    {
        if (index < 0 || index >= value.Length) return false;
        Rune rune = Rune.GetRuneAt(value, index);
        return Rune.IsLetterOrDigit(rune) || rune.Value == '_';
    }

    internal void SetCaretFromPointer(int position, bool extendSelection)
    {
        CaretPosition = Math.Clamp(position, 0, _value.Length);
        if (!extendSelection) _selectionAnchor = CaretPosition;
        MarkCaretActivity();
    }

    internal void EnsureCaretVisible(float caretX, float viewportWidth, float contentWidth)
    {
        float visibleWidth = MathF.Max(1f, viewportWidth);
        if (contentWidth <= visibleWidth)
        {
            ScrollOffset = 0f;
            return;
        }
        if (caretX - ScrollOffset < 0f) ScrollOffset = caretX;
        else if (caretX - ScrollOffset > visibleWidth - 1f) ScrollOffset = caretX - visibleWidth + 1f;
        ScrollOffset = MathF.Max(0f, ScrollOffset);
    }

    internal void HandleKey(Key key, IReadOnlyList<int>? visualCaretStops = null,
        bool extendSelection = false, bool control = false)
    {
        if (key is Key.BackSpace or Key.Delete && !ReadOnly && HasSelection)
        {
            DeleteSelection();
            return;
        }

        if (HasSelection && !extendSelection && (key is Key.Left or Key.Right))
        {
            CaretPosition = key == Key.Left ? SelectionStart : SelectionEnd;
            _selectionAnchor = CaretPosition;
            MarkCaretActivity();
            return;
        }

        int previousCaret = CaretPosition;
        switch (key)
        {
            case Key.Left:
                MoveCaret(visualCaretStops, -1, () => control
                    ? PreviousWordIndex(_value, CaretPosition)
                    : PreviousCharacterIndex(_value, CaretPosition));
                break;
            case Key.Right:
                MoveCaret(visualCaretStops, 1, () => control
                    ? NextWordIndex(_value, CaretPosition)
                    : NextCharacterIndex(_value, CaretPosition));
                break;
            case Key.Home:
                CaretPosition = 0;
                break;
            case Key.End:
                CaretPosition = _value.Length;
                break;
            case Key.BackSpace when !ReadOnly && CaretPosition > 0:
            {
                int previous = control ? PreviousWordIndex(_value, CaretPosition) : PreviousCharacterIndex(_value, CaretPosition);
                SetValue(_value.Remove(previous, CaretPosition - previous), updateCaret: false, recordUndo: true);
                CaretPosition = previous;
                break;
            }
            case Key.Delete when !ReadOnly && CaretPosition < _value.Length:
            {
                int next = control ? NextWordIndex(_value, CaretPosition) : NextCharacterIndex(_value, CaretPosition);
                SetValue(_value.Remove(CaretPosition, next - CaretPosition), updateCaret: false, recordUndo: true);
                break;
            }
            default:
                return;
        }

        if (extendSelection)
        {
            if (_selectionAnchor == previousCaret) _selectionAnchor = previousCaret;
        }
        else
        {
            _selectionAnchor = CaretPosition;
        }
        MarkCaretActivity();
    }

    internal void MoveCaretToEnd()
    {
        CaretPosition = _value.Length;
        _selectionAnchor = CaretPosition;
        MarkCaretActivity();
    }

    private void MarkCaretActivity() => _caretActivityTimestamp = Stopwatch.GetTimestamp();

    internal void DeleteSelectedText()
    {
        if (!ReadOnly && HasSelection) DeleteSelection();
    }

    private void DeleteSelection()
    {
        int start = SelectionStart;
        SetValue(_value.Remove(start, SelectionEnd - start), updateCaret: false, recordUndo: true);
        CaretPosition = start;
        _selectionAnchor = start;
    }

    private static int PreviousWordIndex(string value, int position)
    {
        int index = PreviousCharacterIndex(value, position);
        while (index > 0 && Char.IsWhiteSpace(value, index)) index = PreviousCharacterIndex(value, index);
        while (index > 0 && !Char.IsWhiteSpace(value, PreviousCharacterIndex(value, index)))
            index = PreviousCharacterIndex(value, index);
        return index;
    }

    private static int NextWordIndex(string value, int position)
    {
        int index = position;
        while (index < value.Length && !Char.IsWhiteSpace(value, index)) index = NextCharacterIndex(value, index);
        while (index < value.Length && Char.IsWhiteSpace(value, index)) index = NextCharacterIndex(value, index);
        return index;
    }

    private void MoveCaret(IReadOnlyList<int>? visualStops, int direction, Func<int> logicalFallback)
    {
        if (visualStops is null || visualStops.Count == 0)
        {
            CaretPosition = logicalFallback();
            return;
        }

        int current = 0;
        for (int index = 0; index < visualStops.Count; index++)
        {
            if (visualStops[index] == CaretPosition) { current = index; break; }
            if (Math.Abs(visualStops[index] - CaretPosition) < Math.Abs(visualStops[current] - CaretPosition)) current = index;
        }
        CaretPosition = visualStops[Math.Clamp(current + direction, 0, visualStops.Count - 1)];
    }

    internal void FinishEditing() => Notify(EndEdit, _value, "EndEdit");

    internal void Undo()
    {
        if (ReadOnly || _undo.Count == 0) return;
        _redo.Push(_value);
        ApplyHistoryValue(_undo.Pop());
    }

    internal void Redo()
    {
        if (ReadOnly || _redo.Count == 0) return;
        _undo.Push(_value);
        ApplyHistoryValue(_redo.Pop());
    }

    private void ApplyHistoryValue(string value)
    {
        _value = value;
        CaretPosition = _value.Length;
        _selectionAnchor = CaretPosition;
        MarkCaretActivity();
        Notify(ValueChanged, _value, "ValueChanged");
    }

    private void SetValue(string value, bool updateCaret = true, bool recordUndo = false)
    {
        if (_maxLength > 0 && value.Length > _maxLength)
        {
            int end = 0;
            foreach (int elementStart in StringInfo.ParseCombiningCharacters(value))
            {
                int next = StringInfo.GetNextTextElement(value, elementStart).Length + elementStart;
                if (next > _maxLength) break;
                end = next;
            }
            value = value[..end];
        }

        if (_value == value)
        {
            if (updateCaret)
            {
                CaretPosition = Math.Clamp(CaretPosition, 0, _value.Length);
                _selectionAnchor = Math.Clamp(_selectionAnchor, 0, _value.Length);
            }
            return;
        }

        if (recordUndo)
        {
            _undo.Push(_value);
            if (_undo.Count > 100)
            {
                string[] retained = _undo.Take(100).Reverse().ToArray();
                _undo.Clear();
                foreach (string previousValue in retained) _undo.Push(previousValue);
            }
            _redo.Clear();
        }

        _value = value;
        if (updateCaret)
        {
            CaretPosition = _value.Length;
            _selectionAnchor = CaretPosition;
        }
        else
        {
            CaretPosition = Math.Clamp(CaretPosition, 0, _value.Length);
            _selectionAnchor = Math.Clamp(_selectionAnchor, 0, _value.Length);
        }
        MarkCaretActivity();
        Notify(ValueChanged, _value, "ValueChanged");
    }

    private static string Sanitize(string? value)
    {
        if (String.IsNullOrEmpty(value))
        {
            return String.Empty;
        }

        StringBuilder sanitized = new();
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (!Rune.IsControl(rune))
            {
                sanitized.Append(rune.ToString());
            }
        }
        return sanitized.ToString();
    }

    private static int PreviousCharacterIndex(string value, int position)
    {
        int previous = 0;
        foreach (int elementStart in StringInfo.ParseCombiningCharacters(value))
        {
            if (elementStart >= position) break;
            previous = elementStart;
        }
        return previous;
    }

    private static int NextCharacterIndex(string value, int position)
    {
        foreach (int elementStart in StringInfo.ParseCombiningCharacters(value))
        {
            if (elementStart > position) return elementStart;
            if (elementStart == position)
            {
                return StringInfo.GetNextTextElement(value, elementStart).Length + elementStart;
            }
        }
        return value.Length;
    }

    private void Notify(Action<string>? handlers, string value, string eventName)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (Action<string> handler in handlers.GetInvocationList().Cast<Action<string>>())
        {
            try
            {
                handler(value);
            }
            catch (Exception exception)
            {
                Logger.Error($"[{GameObject?.Name ?? "Unassigned"}:InputField] {eventName} handler threw: {exception.Message}");
            }
        }
    }
}
