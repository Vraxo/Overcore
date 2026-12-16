using Overcore.Components;
using Overcore.Core;
using Overcore.InputSystem;
using System.Diagnostics;
using System.Numerics;

namespace Overcore.Rendering.UI;

/// <summary>Pointer hit-testing, keyboard focus, text editing, and action dispatch for screen-space controls.</summary>
public sealed class UIEventSystem : IDisposable
{
    private readonly InputActionMap _defaultActions = global::Overcore.InputSystem.InputSystem.UIActions;
    private InputRuntime? _focusRuntime;
    private long _lastActionUpdate = -1;
    private bool _acceptActionEdges;
    private bool _acceptLegacyEdges;
    private long _lastLegacyUpdate = -1;
    private InputActionMap? _lastActionMap;
    private Vector2 _navigation;
    private Vector2 _navigationDirection;
    private double _nextNavigationAt;
    /// <summary>Optional per-player UI map. The owner enables it; null uses the engine UI map.</summary>
    public InputActionMap? Actions { get; set; }
    /// <summary>Render hosts opt in; direct callers can retain the original explicit pointer-state contract.</summary>
    public bool UseActionPointerInput { get; set; }
    private InputActionMap ActionMap => Actions ?? _defaultActions;
    private InputRuntime ActionRuntime => ActionMap.Actions.FirstOrDefault(action => action.Enabled)?.Runtime
        ?? global::Overcore.InputSystem.InputSystem.Default;
    private bool Performed(string name) => _acceptActionEdges && ActionMap.FindAction(name)?.WasPerformedThisFrame() == true;

    private Component? _pressedControl;
    private Component? _focusedControl;
    private bool _wasPointerDown;
    private InputField? _pointerSelectingInput;
    private InputField? _lastClickedInput;
    private Vector2 _lastInputClickPosition;
    private long _lastInputClickTimestamp;

    /// <summary>Renderer-supplied hit test that maps a text field's local X coordinate to a caret stop.</summary>
    public Func<InputField, UIElement, float, int>? InputCaretResolver { get; set; }

    public Button? HoveredButton => HoveredControl as Button;
    public Toggle? HoveredToggle => HoveredControl as Toggle;
    public Slider? HoveredSlider => HoveredControl as Slider;
    public Button? PressedButton => _pressedControl as Button;
    public Toggle? PressedToggle => _pressedControl as Toggle;
    public Slider? PressedSlider => _pressedControl as Slider;
    public Component? FocusedControl => _focusedControl;
    public InputField? FocusedInputField => _focusedControl as InputField;
    private Component? HoveredControl { get; set; }

    /// <summary>Render hosts resolve one enabled module from the pass's canvases, in draw order.</summary>
    public void SelectInputModule(IReadOnlyList<UIElement> elements)
    {
        InputSystemUIInputModule? module = elements.Select(element => element.Canvas.GameObject?.GetComponent<InputSystemUIInputModule>())
            .FirstOrDefault(module => module is { Enabled: true } && module.GameObject?.ActiveInHierarchy == true);
        Actions = module?.Actions;
    }

    /// <summary>Updates pointer state and emits a control action when release remains over its original target.</summary>
    public void Update(IReadOnlyList<UIElement> elements, Vector2 pointerPosition, bool pointerPressed, bool pointerDown,
        bool pointerReleased = false)
    {
        ArgumentNullException.ThrowIfNull(elements);
        if (_lastActionMap != ActionMap)
        {
            _pressedControl = null;
            SetFocusedControl(null);
            _navigationDirection = Vector2.Zero;
            _nextNavigationAt = 0;
            _lastActionMap = ActionMap;
        }
        InputRuntime runtime = ActionRuntime;
        long legacyUpdate = global::Overcore.InputSystem.InputSystem.Default.UpdateCount;
        _acceptLegacyEdges = legacyUpdate != _lastLegacyUpdate;
        _lastLegacyUpdate = legacyUpdate;
        _acceptActionEdges = runtime != _focusRuntime || runtime.UpdateCount != _lastActionUpdate;
        _lastActionUpdate = runtime.UpdateCount;
        if (UseActionPointerInput)
        {
            InputAction? click = ActionMap.FindAction("Click");
            pointerPressed = _acceptActionEdges && click?.WasPressedThisFrame() == true;
            pointerDown = click?.IsPressed == true;
            pointerReleased = _acceptActionEdges && click?.WasReleasedThisFrame() == true;
        }
        if (_focusRuntime != runtime) _focusRuntime?.SetTextInputFocus(this, false);
        _focusRuntime = runtime;

        HoveredControl = HitControl(elements, pointerPosition);

        if (pointerPressed)
        {
            SetFocusedControl(IsInteractable(HoveredControl) ? HoveredControl : null);
            if (IsInteractable(HoveredControl))
            {
                _pressedControl = HoveredControl;
            }

            if (HoveredControl is InputField inputField)
            {
                UpdateInputCaretFromPointer(elements, inputField, pointerPosition, extendSelection: false);
                long now = Stopwatch.GetTimestamp();
                bool doubleClick = ReferenceEquals(_lastClickedInput, inputField)
                    && Stopwatch.GetElapsedTime(_lastInputClickTimestamp, now).TotalMilliseconds <= 500d
                    && Vector2.DistanceSquared(pointerPosition, _lastInputClickPosition) <= 25f;
                if (doubleClick)
                {
                    inputField.SelectWordAt(inputField.CaretPosition);
                    _pointerSelectingInput = null;
                    _lastClickedInput = null;
                }
                else
                {
                    _pointerSelectingInput = inputField;
                    _lastClickedInput = inputField;
                    _lastInputClickPosition = pointerPosition;
                    _lastInputClickTimestamp = now;
                }
            }
            else
            {
                _pointerSelectingInput = null;
                _lastClickedInput = null;
            }
        }

        if (_pointerSelectingInput is { } selectingInput && pointerDown)
        {
            UpdateInputCaretFromPointer(elements, selectingInput, pointerPosition, extendSelection: true);
        }

        if (ActionMap.Enabled)
        {
            ProcessKeyboardFocus(elements);
            ProcessFocusedControl(elements);
            ProcessFocusedInput(elements);
        }
        else SetFocusedControl(null);

        if (_pressedControl is Slider slider && (pointerDown || pointerReleased) && IsInteractable(slider))
        {
            UIElement? sliderElement = elements.LastOrDefault(element => ReferenceEquals(element.Slider, slider));
            if (sliderElement is not null)
            {
                slider.SetValueFromPointer(pointerPosition, sliderElement.Rect);
            }
        }

        if (pointerReleased)
        {
            _pointerSelectingInput = null;
            if (IsInteractable(_pressedControl) && ReferenceEquals(_pressedControl, HoveredControl))
            {
                switch (_pressedControl)
                {
                    case Button button:
                        button.Click();
                        break;
                    case Toggle toggle:
                        toggle.ToggleValue();
                        break;
                }
            }

            _pressedControl = null;
        }
        else if (!pointerDown && !pointerPressed)
        {
            // A focus loss/reset is not a user release; cancel the press without synthesizing an action.
            _pressedControl = null;
        }

        _wasPointerDown = pointerDown;
        _focusRuntime.SetTextInputFocus(this, _focusedControl is InputField);
    }

    /// <summary>Returns the tint multiplier for a button's image in the current pointer state.</summary>
    public Vector3 GetTint(Button button)
    {
        if (!button.Interactable)
        {
            return button.DisabledColor;
        }

        if (ReferenceEquals(_pressedControl, button) && _wasPointerDown)
        {
            return button.PressedColor;
        }

        return ReferenceEquals(HoveredControl, button) ? button.HoverColor : button.NormalColor;
    }

    /// <summary>Returns the state tint multiplier for a toggle's image.</summary>
    public Vector3 GetTint(Toggle toggle)
    {
        if (!toggle.Interactable)
        {
            return toggle.DisabledColor;
        }

        return toggle.IsOn ? toggle.OnColor : toggle.OffColor;
    }

    public Vector3 GetTint(InputField inputField)
    {
        if (!inputField.Interactable) return new Vector3(0.48f);
        if (inputField.ReadOnly) return new Vector3(0.86f);
        if (ReferenceEquals(_focusedControl, inputField)) return new Vector3(0.94f, 0.97f, 1f);
        if (ReferenceEquals(HoveredControl, inputField)) return new Vector3(1.08f);
        return Vector3.One;
    }

    private static Component? HitControl(IReadOnlyList<UIElement> elements, Vector2 position)
    {
        for (int index = elements.Count - 1; index >= 0; index--)
        {
            UIElement element = elements[index];
            if (element.Button is { Enabled: true, Interactable: true } button && ContainsPointer(element, position))
            {
                return button;
            }

            if (element.Toggle is { Enabled: true, Interactable: true } toggle && ContainsPointer(element, position))
            {
                return toggle;
            }

            if (element.Slider is { Enabled: true, Interactable: true } slider && ContainsPointer(element, position))
            {
                return slider;
            }

            if (element.InputField is { Enabled: true, Interactable: true } inputField && ContainsPointer(element, position))
            {
                return inputField;
            }

            if ((element.Image is { Enabled: true, RaycastTarget: true }
                    || element.Text is { Enabled: true, RaycastTarget: true })
                && ContainsPointer(element, position))
            {
                // A child label/graphic can route to its nearest ancestor control. Otherwise it blocks controls below.
                return FindControlInParents(element.GameObject);
            }
        }

        return null;
    }

    private void UpdateInputCaretFromPointer(IReadOnlyList<UIElement> elements, InputField inputField,
        Vector2 pointerPosition, bool extendSelection)
    {
        if (InputCaretResolver is null) return;
        UIElement? element = elements.LastOrDefault(item => ReferenceEquals(item.InputField, inputField));
        if (element is null) return;
        float localX = Math.Clamp(pointerPosition.X, element.Rect.X, element.Rect.Right) - element.Rect.X;
        int caret = InputCaretResolver(inputField, element, localX);
        inputField.SetCaretFromPointer(caret, extendSelection);
    }

    private static bool ContainsPointer(UIElement element, Vector2 position) =>
        element.Rect.Contains(position)
        && (element.ClipRect is not { } clip || clip.Contains(position))
        && (element.RoundedClips is null || element.RoundedClips.All(mask => mask.Contains(position)));

    private static Component? FindControlInParents(GameObject gameObject)
    {
        for (Transform? transform = gameObject.Transform; transform is not null; transform = transform.Parent)
        {
            Button? button = transform.GameObject.GetComponent<Button>();
            if (button is { Enabled: true })
            {
                return button.Interactable ? button : null;
            }

            Toggle? toggle = transform.GameObject.GetComponent<Toggle>();
            if (toggle is { Enabled: true })
            {
                return toggle.Interactable ? toggle : null;
            }

            Slider? slider = transform.GameObject.GetComponent<Slider>();
            if (slider is { Enabled: true })
            {
                return slider.Interactable ? slider : null;
            }

            InputField? inputField = transform.GameObject.GetComponent<InputField>();
            if (inputField is { Enabled: true })
            {
                return inputField.Interactable ? inputField : null;
            }
        }

        return null;
    }

    private void ProcessKeyboardFocus(IReadOnlyList<UIElement> elements)
    {
        _navigation = Vector2.Zero;
        InputAction? navigate = ActionMap.FindAction("Navigate");
        Vector2 direction = navigate?.ReadValue<Vector2>() ?? Vector2.Zero;
        double now = ActionRuntime.Time;
        Vector2 cardinal = direction.LengthSquared() < 0.01f ? Vector2.Zero
            : MathF.Abs(direction.X) > MathF.Abs(direction.Y) ? new Vector2(MathF.Sign(direction.X), 0) : new Vector2(0, MathF.Sign(direction.Y));
        if (cardinal == Vector2.Zero) _nextNavigationAt = 0;
        else if (cardinal != _navigationDirection || now >= _nextNavigationAt)
        {
            _navigation = cardinal;
            // Analog magnitude changes are not a new navigation press.
            _nextNavigationAt = now + (cardinal != _navigationDirection ? 0.45 : 0.1);
        }
        _navigationDirection = cardinal;
        bool tab = _acceptLegacyEdges && Input.WasKeyPressed(Key.Tab);
        // Arrows still edit text and horizontal/vertical input adjusts the focused slider.
        if (!tab && (_navigation == Vector2.Zero || _focusedControl is InputField or Slider)) return;
        List<Component> controls = GetFocusableControls(elements);
        if (controls.Count == 0) { SetFocusedControl(null); return; }
        bool reverse = tab ? Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight)
            : MathF.Abs(_navigation.Y) >= MathF.Abs(_navigation.X) ? _navigation.Y > 0 : _navigation.X < 0;
        int current = controls.FindIndex(control => ReferenceEquals(control, _focusedControl));
        int next = current < 0 ? (reverse ? controls.Count - 1 : 0)
            : (current + (reverse ? controls.Count - 1 : 1)) % controls.Count;
        SetFocusedControl(controls[next]);
    }

    private void ProcessFocusedControl(IReadOnlyList<UIElement> elements)
    {
        if (_focusedControl is not null && (!IsInteractable(_focusedControl) ||
            !elements.Any(element => ReferenceEquals(element.Button, _focusedControl)
                || ReferenceEquals(element.Toggle, _focusedControl)
                || ReferenceEquals(element.Slider, _focusedControl)
                || ReferenceEquals(element.InputField, _focusedControl))))
        {
            SetFocusedControl(null);
        }

        if (Performed("Cancel")) { SetFocusedControl(null); return; }
        if (_focusedControl is Button button && Performed("Submit"))
        {
            button.Click();
        }
        else if (_focusedControl is Toggle toggle && Performed("Submit"))
        {
            toggle.ToggleValue();
        }
        else if (_focusedControl is Slider slider)
        {
            if (_acceptLegacyEdges && Input.WasKeyPressed(Key.Home))
            {
                slider.NormalizedValue = 0f;
            }
            else if (_acceptLegacyEdges && Input.WasKeyPressed(Key.End))
            {
                slider.NormalizedValue = 1f;
            }
            else
            {
                float direction = MathF.Abs(_navigation.X) >= MathF.Abs(_navigation.Y) ? _navigation.X : _navigation.Y;
                direction = MathF.Sign(direction);
                if (direction != 0f)
                {
                    float range = MathF.Abs(slider.MaxValue - slider.MinValue);
                    float normalizedStep = slider.WholeNumbers && range > 0f ? 1f / range : 0.01f;
                    slider.NormalizedValue += direction * normalizedStep;
                }
            }
        }
    }

    private void ProcessFocusedInput(IReadOnlyList<UIElement> elements)
    {
        if (FocusedInputField is not { } inputField)
        {
            return;
        }

        if (!inputField.Enabled || !inputField.Interactable ||
            !elements.Any(element => ReferenceEquals(element.InputField, inputField)))
        {
            SetFocusedControl(null);
            return;
        }

        if (_acceptLegacyEdges) inputField.InsertText(Input.TextInput);
        TextDirection direction = inputField.GameObject?.GetComponent<Text>()?.Direction ?? TextDirection.Auto;
        bool control = Input.IsKeyDown(Key.ControlLeft) || Input.IsKeyDown(Key.ControlRight);
        bool shift = Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight);
        if (_acceptLegacyEdges && control && Input.WasKeyPressed(Key.C))
        {
            if (inputField.HasSelection) Input.TryWriteClipboardText(inputField.SelectedText);
        }
        else if (_acceptLegacyEdges && control && Input.WasKeyPressed(Key.X))
        {
            if (inputField.HasSelection)
            {
                Input.TryWriteClipboardText(inputField.SelectedText);
                inputField.DeleteSelectedText();
            }
        }
        else if (_acceptLegacyEdges && control && Input.WasKeyPressed(Key.V))
        {
            if (Input.TryReadClipboardText() is { Length: > 0 } pastedText) inputField.InsertText(pastedText);
        }
        else if (_acceptLegacyEdges && control && Input.WasKeyPressed(Key.Z))
        {
            if (shift) inputField.Redo(); else inputField.Undo();
        }
        else if (_acceptLegacyEdges && control && Input.WasKeyPressed(Key.Y))
        {
            inputField.Redo();
        }
        else if (_acceptLegacyEdges && control && Input.WasKeyPressed(Key.A))
        {
            inputField.SelectAll();
        }

        foreach (Key key in new[] { Key.Left, Key.Right, Key.Home, Key.End, Key.BackSpace, Key.Delete })
        {
            if (!_acceptLegacyEdges || !Input.WasKeyPressed(key)) continue;
            IReadOnlyList<int>? visualCaretStops = !control && (key is Key.Left or Key.Right)
                ? ArabicTextLayout.ShapeLine(inputField.Value, direction).GetVisualCaretStops()
                : null;
            inputField.HandleKey(key, visualCaretStops, extendSelection: shift, control: control);
        }

        if ((Performed("Submit") && !(_acceptLegacyEdges && Input.WasKeyPressed(Key.Space)))
            || (_acceptLegacyEdges && Input.WasKeyPressed(Key.KeypadEnter)) || Performed("Cancel"))
        {
            SetFocusedControl(null);
        }
    }

    private void SetFocusedControl(Component? control)
    {
        if (ReferenceEquals(_focusedControl, control))
        {
            if (control is InputField sameField)
            {
                sameField.MoveCaretToEnd();
            }
            return;
        }

        if (_focusedControl is InputField previousField)
        {
            previousField.FinishEditing();
        }

        _focusedControl = control;
        _focusRuntime?.SetTextInputFocus(this, control is InputField);
        if (_focusedControl is InputField nextField)
        {
            nextField.MoveCaretToEnd();
        }
    }

    private static List<Component> GetFocusableControls(IReadOnlyList<UIElement> elements)
    {
        List<Component> controls = [];
        HashSet<Component> seen = [];
        foreach (UIElement element in elements)
        {
            AddFocusable(element.Button);
            AddFocusable(element.Toggle);
            AddFocusable(element.Slider);
            AddFocusable(element.InputField);
        }

        return controls;

        void AddFocusable(Component? control)
        {
            if (control is not null && IsInteractable(control) && seen.Add(control))
            {
                controls.Add(control);
            }
        }
    }

    private static bool IsInteractable(Component? control) => control switch
    {
        Button { Enabled: true, Interactable: true } => true,
        Toggle { Enabled: true, Interactable: true } => true,
        Slider { Enabled: true, Interactable: true } => true,
        InputField { Enabled: true, Interactable: true } => true,
        _ => false
    };
    public void Dispose()
    {
        SetFocusedControl(null);
        _focusRuntime?.SetTextInputFocus(this, false);
        _focusRuntime = null;
    }
}
