using Overcore.Audio;
using Overcore.Components;
using Overcore.Core;
using System.Globalization;

namespace Overcore.Networking;

/// <summary>Which page of the in-match menu is showing.</summary>
public enum LootopiaMenuPage
{
    /// <summary>The match is being played.</summary>
    Closed,

    /// <summary>Resume, settings, report.</summary>
    Home,

    /// <summary>Look sensitivity and sound volume.</summary>
    Settings,
}

/// <summary>The in-match menu's rows, as far as what activating one does.</summary>
public enum LootopiaMenuAction
{
    /// <summary>Close the menu and give the match back.</summary>
    Resume,

    /// <summary>Open the settings page.</summary>
    Settings,

    /// <summary>The settings page's way back.</summary>
    Back,

    /// <summary>Report a player, which this build cannot do.</summary>
    Report,
}

/// <summary>
/// Lootopia's Esc menu: the match stops, the mouse is released, and a panel offers resume, settings and a report —
/// with a settings page holding the two controls the browser build has, look sensitivity and sound volume.
/// </summary>
/// <remarks>
/// <para>
/// The pause is real. <c>Time.TimeScale</c> goes to zero, which is the engine's own freeze — frames still run, every
/// delta is zero, physics stops stepping — and the player controller is disabled on top of that, because the look
/// reads the mouse every frame without scaling by time and would otherwise turn the camera behind the panel. Both are
/// undone exactly as they were when the menu closes, including a scale that was already slowed for some other reason.
/// </para>
/// <para>
/// The menu is driven by the keyboard, unlike the browser build's panels. This engine's cursor lock is a window
/// property and its UI has no runtime hit-testing yet, so a pointer that is both free and aimed at a button is not
/// something the template can promise; keys are honest about that and behave the same in the editor and in a build.
/// Esc resumes from either page, as theirs does, and the settings page's third row is the way back.
/// </para>
/// <para>
/// "Report player" is a stub with their wording, because it is a stub in theirs too: reporting needs a lobby service,
/// and neither game has one.
/// </para>
/// </remarks>
public sealed class LootopiaMenu : Script, Netcode.IClientOnly
{
    /// <summary>Look sensitivity's floor (theirs: 0.5–2.0 in steps of 0.1).</summary>
    public const float MinimumSensitivity = 0.5f;

    /// <summary>Look sensitivity's ceiling.</summary>
    public const float MaximumSensitivity = 2f;

    /// <summary>The step one arrow press takes.</summary>
    public const float SensitivityStep = 0.1f;

    /// <summary>Sound volume's floor (theirs: 0–1 in steps of 0.05).</summary>
    public const float MinimumVolume = 0f;

    /// <summary>Sound volume's ceiling.</summary>
    public const float MaximumVolume = 1f;

    /// <summary>The step one arrow press takes.</summary>
    public const float VolumeStep = 0.05f;

    /// <summary>What the report row says, word for word.</summary>
    public const string ReportMessage = "REPORTS ARE NOT CONNECTED IN THIS BUILD";

    /// <summary>The line under the rows when nothing else is being said.</summary>
    public const string HintMessage = "ESC · RESUME    ↑↓ · SELECT    ←→ · ADJUST";

    private const float DefaultSensitivity = 1f;
    private const float DefaultVolume = 0.7f;

    private static readonly string[] HomeRows = ["RESUME MATCH", "SETTINGS", "REPORT PLAYER"];
    private static readonly string[] SettingRows = ["LOOK SENSITIVITY", "SOUND EFFECTS", "← BACK"];

    private readonly Text?[] _rows = new Text?[3];
    private GameObject? _panel;
    private Text? _title;
    private Text? _eyebrow;
    private Text? _footer;
    private float _scaleBefore = 1f;
    private bool _frozen;
    private bool _bound;

    /// <summary>The player whose sensitivity this menu changes and whom it disables while open.</summary>
    public LootopiaPlayerController? Player { get; set; }

    /// <summary>Which page is showing.</summary>
    public LootopiaMenuPage Page { get; private set; }

    /// <summary>Which row of the current page is highlighted.</summary>
    public int Selected { get; private set; }

    /// <summary>
    /// The look multiplier the menu is at: 1 is the controller's own sensitivity, 0.5 half of it, 2 double.
    /// </summary>
    /// <remarks>
    /// A multiplier rather than radians per pixel because that is what the browser build's slider shows — "1.0×" —
    /// and because a stored absolute would have to be re-based every time the default moved.
    /// </remarks>
    public float Sensitivity { get; private set; } = DefaultSensitivity;

    /// <summary>The sound volume the match is running at.</summary>
    public float Volume { get; private set; } = DefaultVolume;

    /// <summary>The last thing the menu said — the report stub's line, or nothing.</summary>
    public string Message { get; private set; } = string.Empty;

    /// <summary>Whether the match is paused behind the menu.</summary>
    public bool IsOpen => Page != LootopiaMenuPage.Closed;

    /// <summary>What activating the highlighted row would do, or null for a row that only turns a setting.</summary>
    public LootopiaMenuAction? CurrentAction
    {
        get
        {
            if (Page == LootopiaMenuPage.Closed)
            {
                return null;
            }

            if (Page == LootopiaMenuPage.Settings)
            {
                return Selected == 2 ? LootopiaMenuAction.Back : null;
            }

            return Selected switch
            {
                0 => LootopiaMenuAction.Resume,
                1 => LootopiaMenuAction.Settings,
                _ => LootopiaMenuAction.Report,
            };
        }
    }

    /// <summary>The rows the current page shows.</summary>
    public IReadOnlyList<string> Rows => Page == LootopiaMenuPage.Settings ? SettingRows : HomeRows;

    /// <summary>Whether the match may be paused — false once it is over, which is also when Esc stops working.</summary>
    /// <remarks>
    /// Kept settable for a caller that knows better, but the menu works it out for itself every frame from
    /// <see cref="Match"/>: a result on screen is not something to pause over. Online that is the server's
    /// <see cref="LootopiaPhase.Over"/>; offline it is the island's own <see cref="LootopiaMatch.Finished"/>.
    /// </remarks>
    public bool CanOpen { get; set; } = true;

    /// <summary>The match whose result closes the menu, if there is one to watch.</summary>
    public LootopiaMatch? Match { get; set; }

    /// <summary>Whether Esc may pause, given what the match is showing.</summary>
    /// <param name="finished">The offline match has been won or lost.</param>
    /// <param name="phase">The server's phase, while a server owns the match.</param>
    /// <param name="serverOwned">Whether a server owns the match.</param>
    public static bool CanPause(bool finished, LootopiaPhase phase, bool serverOwned) =>
        !finished && !(serverOwned && phase == LootopiaPhase.Over);

    public override void Start()
    {
        base.Start();
        Player ??= GameObject?.GetComponentInParent<LootopiaPlayerController>();
        Match ??= GameObject?.GetComponentInParent<LootopiaMatch>();
        EnsureBound();

        // The browser build opens at 70%, and this is the page that owns that number — so the match starts there too
        // rather than jumping the first time the menu is opened.
        ApplyAudio();
        ApplyVisibility();
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);

        // A result on screen is not something to pause over: the menu closes if it was open, and Esc stops opening it
        // until the next match starts. A scene that never binds a match keeps the menu it always had.
        Match ??= GameObject?.GetComponentInParent<LootopiaMatch>();
        if (Match is { } match)
        {
            CanOpen = CanPause(match.Finished, match.Round.Phase, match.ServerOwned);
        }

        if (!CanOpen && IsOpen)
        {
            Close();
        }

        if (Input.WasKeyPressed(Key.Escape) && (IsOpen || CanOpen))
        {
            Toggle();

            return;
        }

        if (!IsOpen)
        {
            return;
        }

        if (Input.WasKeyPressed(Key.Up) || Input.WasKeyPressed(Key.W))
        {
            Move(-1);
        }
        else if (Input.WasKeyPressed(Key.Down) || Input.WasKeyPressed(Key.S))
        {
            Move(1);
        }
        else if (Input.WasKeyPressed(Key.Left) || Input.WasKeyPressed(Key.A))
        {
            Adjust(-1);
        }
        else if (Input.WasKeyPressed(Key.Right) || Input.WasKeyPressed(Key.D))
        {
            Adjust(1);
        }
        else if (Input.WasKeyPressed(Key.Enter) || Input.WasKeyPressed(Key.Space))
        {
            Activate();
        }
    }

    /// <summary>Opens the menu on its home page and pauses the match.</summary>
    public void Open()
    {
        if (IsOpen)
        {
            return;
        }

        Page = LootopiaMenuPage.Home;
        Selected = 0;
        Message = string.Empty;
        Freeze();
        ApplyVisibility();
    }

    /// <summary>Closes the menu and gives the match back.</summary>
    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        Page = LootopiaMenuPage.Closed;
        Selected = 0;
        Thaw();
        ApplyVisibility();
    }

    /// <summary>Opens the menu, or closes it if it is open — what Esc does.</summary>
    public void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else if (CanOpen)
        {
            Open();
        }
    }

    /// <summary>Moves the highlight, wrapping at the ends.</summary>
    /// <param name="delta">Rows to move by; positive is down.</param>
    public void Move(int delta)
    {
        if (!IsOpen)
        {
            return;
        }

        int count = Rows.Count;
        Selected = (((Selected + delta) % count) + count) % count;
        ApplyText();
    }

    /// <summary>
    /// Turns a setting: look sensitivity on the first row of the settings page, sound volume on the second.
    /// </summary>
    /// <param name="direction">Positive turns up, negative turns down. Zero, or a row that is not a setting, does
    /// nothing.</param>
    public void Adjust(int direction)
    {
        if (Page != LootopiaMenuPage.Settings || direction == 0)
        {
            return;
        }

        int step = Math.Sign(direction);

        if (Selected == 0)
        {
            Sensitivity = Math.Clamp(
                MathF.Round(Sensitivity + (step * SensitivityStep), 2), MinimumSensitivity, MaximumSensitivity);

            if (Player is not null)
            {
                Player.MouseSensitivity = LootopiaPlayerController.DefaultMouseSensitivity * Sensitivity;
            }
        }
        else if (Selected == 1)
        {
            Volume = Math.Clamp(MathF.Round(Volume + (step * VolumeStep), 2), MinimumVolume, MaximumVolume);
            ApplyAudio();
        }

        ApplyText();
    }

    /// <summary>Activates the highlighted row.</summary>
    public void Activate()
    {
        if (!IsOpen)
        {
            return;
        }

        if (Page == LootopiaMenuPage.Settings)
        {
            if (Selected == 2)
            {
                Page = LootopiaMenuPage.Home;
                Selected = 1;
                ApplyVisibility();
            }
        }
        else
        {
            switch (Selected)
            {
                case 0:
                    Close();
                    break;

                case 1:
                    Page = LootopiaMenuPage.Settings;
                    Selected = 0;
                    ApplyVisibility();
                    break;

                default:
                    Message = ReportMessage;
                    ApplyText();
                    break;
            }
        }
    }

    private void Freeze()
    {
        if (_frozen)
        {
            return;
        }

        _frozen = true;
        _scaleBefore = Time.TimeScale;
        Time.TimeScale = 0f;

        if (Player is not null)
        {
            Player.Enabled = false;
        }
    }

    private void Thaw()
    {
        if (!_frozen)
        {
            return;
        }

        _frozen = false;
        Time.TimeScale = _scaleBefore;

        if (Player is not null)
        {
            Player.Enabled = true;
        }
    }

    private void ApplyAudio() => AudioListener.Volume = Volume;

    private void EnsureBound()
    {
        if (_bound || GameObject is null)
        {
            return;
        }

        _bound = true;
        BindChildren();
    }

    private void BindChildren()
    {
        _panel = FindObject("PausePanel");
        _title = FindChild<Text>("PauseTitle");
        _eyebrow = FindChild<Text>("PauseEyebrow");
        _footer = FindChild<Text>("PauseFooter");

        for (int row = 0; row < _rows.Length; row++)
        {
            _rows[row] = FindChild<Text>($"PauseRow{row + 1}");
        }
    }

    private void ApplyVisibility()
    {
        // Opening before Start has run still finds the panel: the menu is opened by a key, and a key can arrive on the
        // frame the scene was built.
        EnsureBound();

        if (_panel is not null)
        {
            _panel.SetActive(IsOpen);
        }

        ApplyText();
    }

    private void ApplyText()
    {
        if (_eyebrow is not null)
        {
            _eyebrow.Content = Page == LootopiaMenuPage.Settings ? "GAME SETTINGS" : "ISLAND MENU";
        }

        if (_title is not null)
        {
            _title.Content = Page == LootopiaMenuPage.Settings ? "SETTINGS" : "GAME MENU";
        }

        for (int index = 0; index < _rows.Length; index++)
        {
            if (_rows[index] is not { } text)
            {
                continue;
            }

            bool shown = index < Rows.Count;
            text.Alpha = index == Selected ? 1f : 0.62f;
            text.Content = shown ? RowContent(index) : string.Empty;
        }

        if (_footer is not null)
        {
            _footer.Content = Message.Length > 0 ? Message : HintMessage;
        }
    }

    private string RowContent(int index)
    {
        string marker = index == Selected ? "▸ " : "   ";

        if (Page == LootopiaMenuPage.Settings)
        {
            return index switch
            {
                0 => $"{marker}LOOK SENSITIVITY   {Sensitivity.ToString("0.0", CultureInfo.InvariantCulture)}×",
                1 => $"{marker}SOUND EFFECTS   {(int)MathF.Round(Volume * 100f)}%",
                _ => $"{marker}← BACK",
            };
        }

        return index switch
        {
            0 => $"{marker}RESUME MATCH   ESC",
            1 => $"{marker}SETTINGS   ›",
            _ => $"{marker}REPORT PLAYER   ›",
        };
    }

    private GameObject? FindObject(string name) =>
        GameObject is null ? null : FindObjectIn(GameObject, name);

    // Transform is not a Component in this engine, so the object search is its own walk.
    private static GameObject? FindObjectIn(GameObject gameObject, string name)
    {
        if (gameObject.Name == name)
        {
            return gameObject;
        }

        foreach (Transform child in gameObject.Transform.Children)
        {
            if (child.GameObject is { } childObject && FindObjectIn(childObject, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private T? FindChild<T>(string name) where T : Component =>
        GameObject is null ? null : FindIn<T>(GameObject, name);

    private static T? FindIn<T>(GameObject gameObject, string name) where T : Component
    {
        if (gameObject.Name == name && gameObject.GetComponent<T>() is { } component)
        {
            return component;
        }

        foreach (Transform child in gameObject.Transform.Children)
        {
            if (child.GameObject is { } childObject && FindIn<T>(childObject, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
