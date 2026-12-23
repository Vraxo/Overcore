using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>The event kinds Lootopia's HUD feed distinguishes (its <c>onEvent(kind, message)</c>).</summary>
public enum LootopiaEventKind
{
    Hit,
    Elim,
    Damage,
    Reload,
    Storm,
}

/// <summary>
/// One resolved shot: what the effects layer needs to draw it. <see cref="BeamLength"/> already
/// folds in the hit/wall/default rules (Lootopia caps tracers at 12 m).
/// </summary>
public readonly record struct LootopiaShotInfo(
    int Weapon,
    Vector3 MuzzlePosition,
    Vector3 Direction,
    float BeamLength,
    bool PredictedHit,
    string? HitTargetId);

/// <summary>
/// A shootable actor for offline prediction: the match's local copy of a bot's vitals.
/// (Online, the server adjudicates and remote players are never predicted — exactly as in
/// Lootopia, where the client shot test skips remote actors.)
/// </summary>
public sealed class LootopiaTarget
{
    public required string Id { get; set; }
    public required string Name { get; set; }

    /// <summary>Feet position in world space. The aim point is 1.02 m above it, as in Lootopia.</summary>
    public Vector3 Position { get; set; }

    public float Health { get; set; } = 100f;
    public bool Alive { get; set; } = true;
}

/// <summary>
/// The client gameplay rules of a Lootopia match, built on <see cref="LootopiaSession"/>:
/// weapon cadence/ammo/reload, shield potions, eliminations, the storm clock and its shrinking
/// eye, and pickup collection — the numbers and message texts of Lootopia's
/// <c>combat.ts</c>/<c>storm.ts</c>/<c>matchFlow.ts</c>, verbatim where they are rules.
/// Attach it to the local player object next to a session; it reads its world position from
/// its own transform for storm/pickup tests. Online it mirrors the server's health/shield from
/// damage messages and lets the server adjudicate shots; with no session it runs fully
/// standalone (predicted shots against <see cref="LootopiaTarget"/>s, local storm damage),
/// mirroring Lootopia's offline mode.
/// </summary>
public class LootopiaMatch : Script
{
    // --- Lootopia's numbers -------------------------------------------------
    public const int RifleMagazineSize = 30;
    public const int RifleReserveStart = 90;
    public const int ShotgunMagazineSize = 8;
    public const int ShotgunReserveStart = 24;
    public const int ShotgunReserveCap = 48;
    public const int PotionStart = 1;
    public const int PotionCap = 2;
    public const float RifleDamage = 26f;
    public const float ShotgunDamage = 70f;
    public const float StormRadiusStart = 56f;
    public const float StormRadiusMin = 12f;
    public const float StormShrinkDelay = 65f;
    public const float StormShrinkRate = 0.18f;
    public const float StormPhaseSeconds = 48f;
    public const float StormDamagePerSecond = 5f;
    public const float PickupRadius = 3.1f;

    /// <summary>The storm eye never moves in Lootopia; it only shrinks around the island centre.</summary>
    public static readonly Vector3 StormCenter = Vector3.Zero;

    private LootopiaSession? _session;
    private LootopiaSession? _subscribed;
    private float _now;
    private float _lastShotAt = float.NegativeInfinity;
    private float _nextStormAt = StormShrinkDelay;
    private float _stormDamageTimer;

    /// <summary>The transport this match mirrors. Assign before play; reassigning re-wires events.</summary>
    public LootopiaSession? Session
    {
        get => _session;
        set
        {
            _session = value;
            Subscribe(_session);
        }
    }

    /// <summary>Id skipped by predicted targeting (the local player). Lootopia's offline id is "local".</summary>
    public string SelfId { get; set; } = "local";

    /// <summary>Ground pickups this match can collect and reset, in registration order.</summary>
    public List<Pickup> Pickups { get; } = [];

    // --- Match state (Lootopia's host fields) -------------------------------
    public bool Active { get; private set; }
    public bool Finished { get; private set; }
    public bool Won { get; private set; }
    public bool Alive { get; private set; } = true;
    public float Health { get; private set; } = 100f;
    public float Shield { get; private set; } = 50f;
    public int Weapon { get; private set; }
    public int Ammo { get; private set; } = RifleMagazineSize;
    public int Reserve { get; private set; } = RifleReserveStart;
    public int ShotgunAmmo { get; private set; } = ShotgunMagazineSize;
    public int ShotgunReserve { get; private set; } = ShotgunReserveStart;
    public int Potions { get; private set; } = PotionStart;
    public int Elims { get; private set; }
    public float Elapsed { get; private set; }
    public float StormRadius { get; private set; } = StormRadiusStart;

    /// <summary>Lootopia's feed events (kinds + texts), for HUDs.</summary>
    public event Action<LootopiaEventKind, string>? Messaged;

    /// <summary>A shot was fired (after cadence/ammo), with its resolved beam.</summary>
    public event Action<LootopiaShotInfo>? Fired;

    /// <summary>An offline-predicted hit landed (online hits are server-side only).</summary>
    public event Action<LootopiaTarget>? HitConfirmed;

    /// <summary>Server-adjudicated damage against the local player was mirrored.</summary>
    public event Action<LootopiaDamage>? Damaged;

    /// <summary>The match ended: victory (true) or elimination/defeat (false).</summary>
    public event Action<bool>? MatchFinished;

    /// <summary>A reload completed (for the weapon-dip animation).</summary>
    public event Action? Reloaded;

    /// <summary>Island notices ("X DROPPED IN", "X IS READY", …) from the server.</summary>
    public event Action<string>? Notice;

    public override void OnEnable()
    {
        base.OnEnable();
        Subscribe(_session);
    }

    public override void OnDisable()
    {
        Unsubscribe(_session);
        base.OnDisable();
    }

    public override void OnDestroy()
    {
        Unsubscribe(_session);
        base.OnDestroy();
    }

    // Idempotent: the setter and OnEnable may both ask; the handlers attach once.
    private void Subscribe(LootopiaSession? session)
    {
        if (_subscribed == session)
        {
            return;
        }

        Unsubscribe(_subscribed);
        _subscribed = session;
        if (session is null)
        {
            return;
        }

        session.DamageReceived += ApplyServerDamage;
        session.EliminationConfirmed += OnEliminationConfirmed;
        session.VictoryReceived += OnVictoryReceived;
        session.NoticeReceived += OnNoticeReceived;
    }

    private void Unsubscribe(LootopiaSession? session)
    {
        if (session is null || _subscribed != session)
        {
            return;
        }

        session.DamageReceived -= ApplyServerDamage;
        session.EliminationConfirmed -= OnEliminationConfirmed;
        session.VictoryReceived -= OnVictoryReceived;
        session.NoticeReceived -= OnNoticeReceived;
        _subscribed = null;
    }

    /// <summary>
    /// Set while a game server decides the match: weapons and vitals are shown as told, and nothing here hurts
    /// the player or runs a storm.
    /// </summary>
    public bool ServerOwned { get; set; }

    /// <summary>Shows the weapons as the predicted player holds them.</summary>
    public void ShowArsenal(in LootopiaArsenal arsenal)
    {
        Weapon = arsenal.Weapon;
        Ammo = arsenal.Ammo;
        Reserve = arsenal.Reserve;
        ShotgunAmmo = arsenal.ShotgunAmmo;
        ShotgunReserve = arsenal.ShotgunReserve;
    }

    /// <summary>Draws a shot the player has just fired.</summary>
    public void ShowShot(in LootopiaShotInfo shot) => Fired?.Invoke(shot);

    /// <summary>Takes the server's word on the player's condition and reports what changed.</summary>
    public void ShowVitals(in LootopiaVitals vitals, bool dead)
    {
        float hurt = (Health + Shield) - (vitals.Health + vitals.Shield);
        bool hit = vitals.Hits != _hits;
        bool eliminated = vitals.Elims > Elims;
        bool died = dead && Alive;
        bool respawned = !dead && !Alive;

        _hits = vitals.Hits;
        Health = vitals.Health;
        Shield = vitals.Shield;
        Potions = vitals.Potions;
        Elims = vitals.Elims;
        Alive = !dead;
        for (int i = 0; i < Pickups.Count; i++)
        {
            Pickups[i].SetAvailable((vitals.Pickups & (1 << i)) != 0);
        }

        if (hurt > 0f && !respawned)
        {
            Damaged?.Invoke(new LootopiaDamage(SelfId, SelfId, hurt, Health, Shield, dead, string.Empty, "player"));
            Messaged?.Invoke(LootopiaEventKind.Damage, $"HIT BY A PLAYER · {FormatAmount(hurt)}");
        }

        if (hit)
        {
            HitConfirmed?.Invoke(new LootopiaTarget { Id = string.Empty, Name = string.Empty });
        }

        if (eliminated) Messaged?.Invoke(LootopiaEventKind.Elim, "PLAYER ELIMINATED");
        if (died) Messaged?.Invoke(LootopiaEventKind.Damage, "ELIMINATED · BACK IN 3 SECONDS");
    }

    private byte _hits;

    public override void Update(float deltaTime)
    {
        _now += deltaTime;
        if (!Active || Finished || ServerOwned)
        {
            return;
        }

        Elapsed += deltaTime;
        StormRadius = StormRadiusAt(Elapsed);
        if (Elapsed >= _nextStormAt)
        {
            _nextStormAt += StormPhaseSeconds;
            Messaged?.Invoke(LootopiaEventKind.Storm, "STORM EYE SHRINKING");
        }

        // Offline only: online the server ticks storm damage itself and sends it as damage.
        if (_session is null && Alive && OutsideStorm(WorldPositionOf(GameObject)))
        {
            _stormDamageTimer += deltaTime;
            if (_stormDamageTimer >= 1f)
            {
                _stormDamageTimer = 0f;
                ApplyLocalDamage(StormDamagePerSecond);
            }
        }
        else
        {
            _stormDamageTimer = 0f;
        }
    }

    /// <summary>
    /// Resets to a fresh match (Lootopia's <c>startMatch</c> numbers): full vitals and ammo,
    /// storm clock rewound, every registered pickup back on the island.
    /// </summary>
    public void StartMatch()
    {
        foreach (Pickup pickup in Pickups)
        {
            pickup.SetAvailable(true);
        }

        Elapsed = 0f;
        _nextStormAt = StormShrinkDelay;
        StormRadius = StormRadiusStart;
        _stormDamageTimer = 0f;
        Health = 100f;
        Shield = 50f;
        Ammo = RifleMagazineSize;
        Reserve = RifleReserveStart;
        ShotgunAmmo = ShotgunMagazineSize;
        ShotgunReserve = ShotgunReserveStart;
        Potions = PotionStart;
        Elims = 0;
        Alive = true;
        Finished = false;
        Won = false;
        Active = true;
        SelectWeapon(0);

        if (_session is not null)
        {
            _session.LocalHealth = Health;
            _session.LocalShield = Shield;
            _session.LocalAlive = true;
        }
    }

    /// <summary>Selects hotbar slot 0 (rifle), 1 (shotgun) or 2 (shield potion).</summary>
    public void SelectWeapon(int slot)
    {
        Weapon = Math.Clamp(slot, 0, 2);
        if (_session is not null)
        {
            _session.LocalWeapon = Weapon;
        }
    }

    /// <summary>Instant reload: top the magazine up from reserve, if there is anything to move.</summary>
    public void Reload()
    {
        if (Weapon == 0 && Ammo < RifleMagazineSize && Reserve > 0)
        {
            int amount = Math.Min(RifleMagazineSize - Ammo, Reserve);
            Ammo += amount;
            Reserve -= amount;
        }
        else if (Weapon == 1 && ShotgunAmmo < ShotgunMagazineSize && ShotgunReserve > 0)
        {
            int amount = Math.Min(ShotgunMagazineSize - ShotgunAmmo, ShotgunReserve);
            ShotgunAmmo += amount;
            ShotgunReserve -= amount;
        }
        else
        {
            return;
        }

        Reloaded?.Invoke();
        Messaged?.Invoke(LootopiaEventKind.Reload, "RELOADED");
    }

    /// <summary>Drinks a shield potion (+50 shield, cap 100) — only from the potion slot, as in Lootopia.</summary>
    public void UsePotion()
    {
        if (Weapon != 2)
        {
            return;
        }

        if (Potions <= 0)
        {
            Messaged?.Invoke(LootopiaEventKind.Damage, "NO SHIELD POTIONS LEFT");
            return;
        }

        if (Shield >= 100f)
        {
            Messaged?.Invoke(LootopiaEventKind.Damage, "SHIELD IS FULL");
            return;
        }

        Shield = Math.Min(100f, Shield + 50f);
        Potions--;
        if (_session is not null)
        {
            _session.LocalShield = Shield;
        }

        Messaged?.Invoke(LootopiaEventKind.Reload, "SHIELD +50");
        SelectWeapon(0);
    }

    /// <summary>
    /// Fires the current weapon from <paramref name="eyePosition"/> along
    /// <paramref name="direction"/>. Returns null when cadence, ammo, the potion slot or
    /// match state blocks the shot (Lootopia's silent returns, plus its out-of-ammo message).
    /// Online the shot goes to the server and always beams the full 12 m; offline
    /// <paramref name="targets"/> are predicted against with Lootopia's aim test.
    /// </summary>
    public LootopiaShotInfo? TryFire(
        Vector3 eyePosition,
        Vector3 direction,
        Vector3 muzzlePosition,
        bool aiming,
        IReadOnlyList<LootopiaTarget>? targets = null,
        float? wallDistance = null)
    {
        if (!Active || Finished || !Alive || Weapon == 2)
        {
            return null;
        }

        float cadence = Weapon == 0 ? 0.140f : 0.650f;
        if (_now - _lastShotAt < cadence)
        {
            return null;
        }

        _lastShotAt = _now;

        if (Weapon == 0)
        {
            if (Ammo <= 0)
            {
                Messaged?.Invoke(LootopiaEventKind.Reload, "OUT OF AMMO · PRESS R");
                return null;
            }

            Ammo--;
        }
        else
        {
            if (ShotgunAmmo <= 0)
            {
                Messaged?.Invoke(LootopiaEventKind.Reload, "OUT OF AMMO · PRESS R");
                return null;
            }

            ShotgunAmmo--;
        }

        if (direction.LengthSquared() < 1e-12f)
        {
            return null;
        }

        direction = Vector3.Normalize(direction);

        bool online = _session is not null;
        LootopiaTarget? hit = null;
        float beamLength = 12f;

        if (!online && targets is not null)
        {
            hit = PickTarget(eyePosition, direction, aiming, Weapon, targets, SelfId, out float along);
            beamLength = hit is not null
                ? Math.Min(along, 12f)
                : wallDistance is { } wall
                    ? Math.Clamp(wall - 0.4f, 1.5f, 12f)
                    : 12f;
        }

        var info = new LootopiaShotInfo(Weapon, muzzlePosition, direction, beamLength, hit is not null, hit?.Id);
        Fired?.Invoke(info);

        if (online)
        {
            float yaw = MathF.Atan2(direction.X, direction.Z);
            float pitch = MathF.Asin(Math.Clamp(direction.Y, -1f, 1f));
            _session!.SendShot(Weapon, yaw, pitch);
        }
        else if (hit is not null)
        {
            float damage = Weapon == 0 ? RifleDamage : ShotgunDamage;
            // Lootopia's offline shot applies straight to health (no shield absorb);
            // the server's online adjudication absorbs shield first. Mirrored as-is.
            hit.Health -= damage;
            HitConfirmed?.Invoke(hit);
            Messaged?.Invoke(LootopiaEventKind.Hit, string.Empty);

            if (hit.Health <= 0f && hit.Alive)
            {
                hit.Alive = false;
                Elims++;
                Messaged?.Invoke(LootopiaEventKind.Elim, $"{hit.Name} ELIMINATED");
                if (targets!.All(t => !t.Alive || t.Id == SelfId))
                {
                    Finish(true);
                }
            }
        }

        return info;
    }

    /// <summary>
    /// Lootopia's client aim test: the candidate whose aim point (feet + 1.02 m) lies within
    /// the weapon's hit radius of the shot line, earliest along it, inside weapon range.
    /// </summary>
    public static LootopiaTarget? PickTarget(
        Vector3 eyePosition,
        Vector3 direction,
        bool aiming,
        int weapon,
        IReadOnlyList<LootopiaTarget> targets,
        string selfId,
        out float along)
    {
        along = 0f;
        ArgumentNullException.ThrowIfNull(targets);
        if (weapon is < 0 or > 1 || direction.LengthSquared() < 1e-12f)
        {
            return null;
        }

        Vector3 dir = Vector3.Normalize(direction);
        float maxRange = weapon == 0 ? 67f : 27f;
        float hitRadius = weapon == 0
            ? (aiming ? 1.05f : 1.4f)
            : (aiming ? 2.1f : 2.5f);

        LootopiaTarget? best = null;
        float bestAlong = maxRange;
        foreach (LootopiaTarget target in targets)
        {
            if (!target.Alive || target.Id == selfId)
            {
                continue;
            }

            Vector3 toTarget = (target.Position + new Vector3(0f, 1.02f, 0f)) - eyePosition;
            float a = Vector3.Dot(toTarget, dir);
            if (a < 1f || a > maxRange)
            {
                continue;
            }

            float perpendicular = (toTarget - (dir * a)).Length();
            if (perpendicular < hitRadius && a < bestAlong)
            {
                bestAlong = a;
                best = target;
            }
        }

        along = bestAlong;
        return best;
    }

    /// <summary>The storm radius at a match elapsed time — the one formula both sides evolve.</summary>
    public static float StormRadiusAt(float elapsed) =>
        Math.Max(StormRadiusMin, StormRadiusStart - (Math.Max(0f, elapsed - StormShrinkDelay) * StormShrinkRate));

    /// <summary>True when a world position is outside the current storm eye (horizontally).</summary>
    public bool OutsideStorm(Vector3 worldPosition)
    {
        float dx = worldPosition.X - StormCenter.X;
        float dz = worldPosition.Z - StormCenter.Z;
        return MathF.Sqrt(dx * dx + dz * dz) > StormRadius;
    }

    /// <summary>
    /// Collects the nearest available pickup within 3.1 m, Lootopia-style refusals included
    /// (a full pouch leaves the pickup on the ground). Returns the collected pickup or null.
    /// </summary>
    public Pickup? TryCollectPickup(Vector3 playerWorldPosition)
    {
        Pickup? chosen = NearestAvailablePickup(playerWorldPosition);
        if (chosen is null)
        {
            return null;
        }

        if (chosen.Kind == PickupKind.Ammo)
        {
            if (ShotgunReserve >= ShotgunReserveCap)
            {
                Messaged?.Invoke(LootopiaEventKind.Damage, "SHOTGUN AMMO IS FULL");
                return null;
            }

            ShotgunReserve = Math.Min(ShotgunReserveCap, ShotgunReserve + 12);
            Messaged?.Invoke(LootopiaEventKind.Reload, "TACTICAL AMMO +12");
        }
        else
        {
            if (Potions >= PotionCap)
            {
                Messaged?.Invoke(LootopiaEventKind.Damage, "SHIELD POUCH IS FULL");
                return null;
            }

            Potions++;
            Messaged?.Invoke(LootopiaEventKind.Reload, "SHIELD POTION +1");
        }

        chosen.SetAvailable(false);
        return chosen;
    }

    /// <summary>The nearest available pickup within collection range, or null (the prompt test).</summary>
    public Pickup? NearestAvailablePickup(Vector3 playerWorldPosition)
    {
        Pickup? best = null;
        float bestDistance = PickupRadius;
        foreach (Pickup pickup in Pickups)
        {
            if (!pickup.Available)
            {
                continue;
            }

            float distance = Vector3.Distance(playerWorldPosition, pickup.WorldPosition);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = pickup;
            }
        }

        return best;
    }

    /// <summary>
    /// Mirrors a server damage verdict: vitals become the server's, the feed speaks, and an
    /// elimination ends the match. (Also the session's damage sink — public for tests/tools.)
    /// </summary>
    public void ApplyServerDamage(LootopiaDamage damage)
    {
        ArgumentNullException.ThrowIfNull(damage);
        Health = damage.Health;
        Shield = damage.Shield;
        Damaged?.Invoke(damage);

        Messaged?.Invoke(
            LootopiaEventKind.Damage,
            damage.Source == "storm"
                ? $"STORM DAMAGE · {FormatAmount(damage.Amount)}"
                : $"HIT BY A PLAYER · {FormatAmount(damage.Amount)}");

        if (damage.Eliminated)
        {
            Alive = false;
            Finish(false);
        }
    }

    /// <summary>
    /// Applies local (offline) damage to the player — the bots' hits in Lootopia's offline mode
    /// (<c>updateBots</c> subtracts shield-first and speaks "UNDER FIRE"). Shield absorbs first,
    /// death finishes the match lost, exactly as the storm tick above; <paramref name="feedText"/>
    /// is the feed line spoken after the damage lands.
    /// </summary>
    public void DamageLocalPlayer(float amount, string? feedText = null)
    {
        if (!Active || Finished || !Alive || amount <= 0f)
        {
            return;
        }

        ApplyLocalDamage(amount);
        if (!string.IsNullOrEmpty(feedText))
        {
            Messaged?.Invoke(LootopiaEventKind.Damage, feedText);
        }
    }

    private void OnEliminationConfirmed(string victimName)
    {
        Elims++;
        Messaged?.Invoke(LootopiaEventKind.Elim, $"{victimName} ELIMINATED");
    }

    private void OnVictoryReceived() => Finish(true);

    private void OnNoticeReceived(string message) => Notice?.Invoke(message);

    private void ApplyLocalDamage(float amount)
    {
        float absorbed = Math.Min(Shield, amount);
        Shield -= absorbed;
        Health = Math.Max(0f, Health - (amount - absorbed));
        if (_session is not null)
        {
            _session.LocalShield = Shield;
            _session.LocalHealth = Health;
        }

        if (Health <= 0f)
        {
            Alive = false;
            Finish(false);
        }
    }

    private void Finish(bool won)
    {
        if (Finished)
        {
            return;
        }

        Finished = true;
        Won = won;
        Active = false;
        MatchFinished?.Invoke(won);
    }

    private static string FormatAmount(float amount) =>
        amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static Vector3 WorldPositionOf(GameObject? gameObject) =>
        gameObject?.Transform.WorldPosition ?? Vector3.Zero;
}
