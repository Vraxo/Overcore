using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The Lootopia HUD bindings, Overcore-style: health/shield bars, the ammo readout, the feed
/// line, hitmarker, damage flash, pickup prompt and storm warning — all driven from a
/// <see cref="LootopiaMatch"/>. Graphics are authored child UI objects found by name
/// (every one optional; missing pieces just stay dark):
/// <c>HealthBarFill</c>/<c>ShieldBarFill</c> (Images whose width scales with the fraction;
/// their authored width is full), <c>AmmoText</c>, <c>ReserveText</c>, <c>FeedLabel</c>,
/// <c>FeedText</c>, <c>Hitmarker</c>, <c>DamageFlash</c>, <c>PromptText</c>,
/// <c>StormWarning</c> (an Image and/or Text). Set <see cref="Match"/> in code.
/// </summary>
public class LootopiaHud : Script
{
    private LootopiaMatch? _match;

    private Image? _healthFill;
    private Image? _shieldFill;
    private RectTransform? _healthRect;
    private RectTransform? _shieldRect;
    private Text? _ammoText;
    private Text? _reserveText;
    private Text? _feedLabel;
    private Text? _feedText;
    private Image? _hitmarker;
    private Image? _damageFlash;
    private Text? _promptText;
    private Image? _stormWarningImage;
    private Text? _stormWarningText;

    private float _healthBaseline = 100f;
    private float _shieldBaseline = 100f;
    private string _ammoShown = string.Empty;
    private string _reserveShown = string.Empty;
    private string _promptShown = string.Empty;
    private float _hitmarkerTimer;
    private float _flashTimer;

    /// <summary>The match feeding this HUD. Setting subscribes immediately.</summary>
    public LootopiaMatch? Match
    {
        get => _match;
        set
        {
            if (_match is not null)
            {
                _match.Messaged -= OnMessaged;
                _match.Notice -= OnNotice;
                _match.HitConfirmed -= OnHitConfirmed;
                _match.Damaged -= OnDamaged;
            }

            _match = value;
            if (_match is not null)
            {
                _match.Messaged += OnMessaged;
                _match.Notice += OnNotice;
                _match.HitConfirmed += OnHitConfirmed;
                _match.Damaged += OnDamaged;
            }
        }
    }

    public override void OnDestroy()
    {
        Match = null;
        base.OnDestroy();
    }

    public override void Start()
    {
        base.Start();
        BindChildren();
    }

    public override void Update(float deltaTime)
    {
        if (_match is null)
        {
            return;
        }

        if (_healthRect is not null)
        {
            _healthRect.SizeDelta = new Vector2(_healthBaseline * BarFraction(_match.Health, 100f), _healthRect.SizeDelta.Y);
        }

        if (_shieldRect is not null)
        {
            _shieldRect.SizeDelta = new Vector2(_shieldBaseline * BarFraction(_match.Shield, 100f), _shieldRect.SizeDelta.Y);
        }

        (string main, string sub) = AmmoReadout(
            _match.Weapon, _match.Ammo, _match.Reserve,
            _match.ShotgunAmmo, _match.ShotgunReserve, _match.Potions);
        if (main != _ammoShown)
        {
            _ammoShown = main;
            if (_ammoText is not null)
            {
                _ammoText.Content = main;
            }
        }

        if (sub != _reserveShown)
        {
            _reserveShown = sub;
            if (_reserveText is not null)
            {
                _reserveText.Content = sub;
            }
        }

        Vector3 playerPosition = _match.GameObject?.Transform.WorldPosition ?? Vector3.Zero;
        string prompt = _match.Active && !_match.Finished
            ? PickupPrompt(_match.NearestAvailablePickup(playerPosition))
            : string.Empty;
        if (prompt != _promptShown)
        {
            _promptShown = prompt;
            if (_promptText is not null)
            {
                _promptText.Content = prompt;
            }
        }

        bool outside = _match.Active && !_match.Finished && _match.OutsideStorm(playerPosition);
        if (_stormWarningImage is not null)
        {
            _stormWarningImage.Enabled = outside;
        }

        if (_stormWarningText is not null)
        {
            _stormWarningText.Alpha = outside ? 1f : 0f;
        }

        if (_hitmarker is not null)
        {
            _hitmarkerTimer = Math.Max(0f, _hitmarkerTimer - deltaTime);
            _hitmarker.Alpha = _hitmarkerTimer > 0f ? Math.Clamp(_hitmarkerTimer / 0.12f, 0f, 1f) : 0f;
        }

        if (_damageFlash is not null)
        {
            _flashTimer = Math.Max(0f, _flashTimer - deltaTime);
            _damageFlash.Alpha = _flashTimer > 0f ? Math.Clamp(_flashTimer * 1.4f, 0f, 0.35f) : 0f;
        }
    }

    /// <summary>Bar fill fraction: value over max, clamped to [0, 1] (max 0 reads empty).</summary>
    public static float BarFraction(float value, float max) =>
        max > 0f ? Math.Clamp(value / max, 0f, 1f) : 0f;

    /// <summary>
    /// The ammo readout for a slot: magazine over reserve, or the potion count with an em dash
    /// for reserve — Lootopia's <c>selectWeapon</c> readout, as pure text.
    /// </summary>
    public static (string Main, string Sub) AmmoReadout(
        int weapon, int ammo, int reserve, int shotgunAmmo, int shotgunReserve, int potions) => weapon switch
    {
        0 => (ammo.ToString(), reserve.ToString()),
        1 => (shotgunAmmo.ToString(), shotgunReserve.ToString()),
        _ => (potions.ToString(), "—"),
    };

    /// <summary>The pickup prompt line ("E · PICK UP TACTICAL AMMO"), or empty when nothing is in reach.</summary>
    public static string PickupPrompt(Pickup? pickup) => pickup is null
        ? string.Empty
        : pickup.Kind == PickupKind.Ammo ? "E · PICK UP TACTICAL AMMO" : "E · PICK UP SHIELD POTION";

    private void OnMessaged(LootopiaEventKind kind, string message)
    {
        SetFeed(kind == LootopiaEventKind.Elim ? "ELIMINATION" : "ISLAND STATUS", message);
    }

    private void OnNotice(string message) => SetFeed("ISLAND STATUS", message);

    private void OnHitConfirmed(LootopiaTarget target) => _hitmarkerTimer = 0.12f;

    private void OnDamaged(LootopiaDamage damage) => _flashTimer = 0.25f;

    private void SetFeed(string label, string message)
    {
        if (_feedLabel is not null)
        {
            _feedLabel.Content = label;
        }

        if (_feedText is not null)
        {
            _feedText.Content = message;
        }
    }

    private void BindChildren()
    {
        _healthFill = FindChild<Image>("HealthBarFill");
        _shieldFill = FindChild<Image>("ShieldBarFill");
        _healthRect = _healthFill?.GameObject?.GetComponent<RectTransform>();
        _shieldRect = _shieldFill?.GameObject?.GetComponent<RectTransform>();
        _healthBaseline = _healthRect?.SizeDelta.X is { } hw && hw > 0f ? hw : 100f;
        _shieldBaseline = _shieldRect?.SizeDelta.X is { } sw && sw > 0f ? sw : 100f;

        _ammoText = FindChild<Text>("AmmoText");
        _reserveText = FindChild<Text>("ReserveText");
        _feedLabel = FindChild<Text>("FeedLabel");
        _feedText = FindChild<Text>("FeedText");
        _hitmarker = FindChild<Image>("Hitmarker");
        _damageFlash = FindChild<Image>("DamageFlash");
        _promptText = FindChild<Text>("PromptText");
        _stormWarningImage = FindChild<Image>("StormWarning");
        _stormWarningText = FindChild<Text>("StormWarning");

        if (_hitmarker is not null)
        {
            _hitmarker.Alpha = 0f;
        }

        if (_damageFlash is not null)
        {
            _damageFlash.Alpha = 0f;
        }
    }

    private T? FindChild<T>(string name) where T : Component
    {
        if (GameObject is null)
        {
            return null;
        }

        foreach (Transform child in GameObject.Transform.Children)
        {
            T? found = FindIn<T>(child.GameObject, name);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindIn<T>(GameObject gameObject, string name) where T : Component
    {
        if (gameObject.Name == name && gameObject.GetComponent<T>() is { } component)
        {
            return component;
        }

        foreach (Transform child in gameObject.Transform.Children)
        {
            if (FindIn<T>(child.GameObject, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
