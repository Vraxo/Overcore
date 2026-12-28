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
/// A shootable actor for offline play: the match's local copy of a bot's vitals. Other players on a server are
/// not targets here; the server judges those hits.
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
/// The rules of a Lootopia match as the player sees them: weapon cadence/ammo/reload, shield potions,
/// eliminations, the storm clock and its shrinking eye, and pickup collection — the numbers and message texts of
/// Lootopia's <c>combat.ts</c>/<c>storm.ts</c>/<c>matchFlow.ts</c>. Attach it to the local player object; it reads
/// its world position from its own transform for storm/pickup tests. By itself it runs an offline match (shots
/// against <see cref="LootopiaTarget"/>s, local storm damage). While <see cref="ServerOwned"/>, a game server
/// judges the match and this only shows what it says.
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

    private float _now;
    private float _lastShotAt = float.NegativeInfinity;
    private float _nextStormAt = StormShrinkDelay;
    private float _stormDamageTimer;

    /// <summary>Id skipped by predicted targeting (the local player). Lootopia's offline id is "local".</summary>
    public string SelfId { get; set; } = "local";

    /// <summary>
    /// The match's playlist, which decides the sides when the round says who won. Offline nobody else is on your
    /// side; online the server plays <see cref="LootopiaTeams"/>, and a team-mate's win is yours.
    /// </summary>
    public LootopiaPlaylist Playlist { get; set; } = LootopiaPlaylist.Solo;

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

    /// <summary>A shot landed: offline at once, on a server when it says so.</summary>
    public event Action<LootopiaTarget>? HitConfirmed;

    /// <summary>Another player's hit took this much health and shield off.</summary>
    public event Action<float>? Damaged;

    /// <summary>The match ended: victory (true) or elimination/defeat (false).</summary>
    public event Action<bool>? MatchFinished;

    /// <summary>A reload completed (for the weapon-dip animation).</summary>
    public event Action? Reloaded;

    /// <summary>
    /// Set while a game server decides the match: weapons and vitals are shown as told, and nothing here hurts
    /// the player or runs a storm.
    /// </summary>
    public bool ServerOwned
    {
        get => _serverOwned;
        set
        {
            _serverOwned = value;
            Round = default;
            _heardRound = false;
        }
    }

    private bool _serverOwned;
    private bool _heardRound;

    /// <summary>The server's match, while <see cref="ServerOwned"/>.</summary>
    public LootopiaRound Round { get; private set; }

    /// <summary>
    /// How many sides are still standing, or zero when there are none to count — an offline island, or a client that has
    /// not joined yet.
    /// </summary>
    /// <remarks>
    /// Counted by the client from the snapshot it already receives (<see cref="LootopiaOnline"/>), because a side is
    /// arithmetic on the player id: no byte on the wire, and no way for the server and the HUD to count differently.
    /// </remarks>
    public int SidesAlive { get; set; }

    /// <summary>Takes the server's word on the match and announces what changed.</summary>
    /// <param name="selfId">The id the server knows this player by.</param>
    public void ShowRound(in LootopiaRound round, int selfId)
    {
        LootopiaRound before = Round;
        bool first = !_heardRound;
        Round = round;
        _heardRound = true;
        StormRadius = round.Phase == LootopiaPhase.Running ? StormRadiusAt(round.Seconds) : StormRadiusStart;

        if (first)
        {
            if (round.Phase == LootopiaPhase.Running && !Alive)
            {
                Messaged?.Invoke(LootopiaEventKind.Storm, "MATCH UNDER WAY · YOU PLAY THE NEXT ONE");
            }

            return;
        }

        if (round.Eliminations != before.Eliminations) AnnounceElimination(round, selfId);

        if (round.Watching != 0 && round.Watching != before.Watching)
        {
            Messaged?.Invoke(LootopiaEventKind.Storm, $"SPECTATING PLAYER {round.Watching}");
        }

        if (round.Phase == LootopiaPhase.Running && before.Phase == LootopiaPhase.Running
            && before.Seconds <= StormShrinkDelay && round.Seconds > StormShrinkDelay)
        {
            Messaged?.Invoke(LootopiaEventKind.Storm, "STORM EYE SHRINKING");
        }

        if (round.Phase == before.Phase) return;

        string news = round.Phase switch
        {
            LootopiaPhase.Countdown => $"MATCH STARTS IN {MathF.Ceiling(round.Seconds)}",
            LootopiaPhase.Running => $"MATCH STARTED · {LootopiaScore.Alive(Playlist, round.Alive, SidesAlive)}",
            // A side wins together: in duos, a team-mate surviving is your victory too.
            LootopiaPhase.Over when round.Winner == 0 => "NOBODY SURVIVED",
            LootopiaPhase.Over when round.Winner == selfId
                || LootopiaTeams.Together(Playlist, round.Winner, selfId) => "VICTORY ROYALE",
            LootopiaPhase.Over => $"PLAYER {round.Winner} WINS",
            _ => "WAITING FOR ANOTHER PLAYER",
        };
        Messaged?.Invoke(LootopiaEventKind.Storm, news);
    }

    private void AnnounceElimination(in LootopiaRound round, int selfId)
    {
        string killer = round.Killer == 0 ? "THE STORM" : $"PLAYER {round.Killer}";
        bool running = round.Phase is LootopiaPhase.Running or LootopiaPhase.Over;
        string news;
        if (round.Victim == selfId)
        {
            news = $"ELIMINATED BY {killer} · {(running ? "OUT UNTIL THE NEXT MATCH" : "BACK IN 3 SECONDS")}";
        }
        else if (round.Killer == selfId)
        {
            news = $"YOU ELIMINATED PLAYER {round.Victim}";
        }
        else if (LootopiaTeams.Together(Playlist, round.Victim, selfId))
        {
            news = $"{killer} ELIMINATED TEAM-MATE {round.Victim}";
        }
        else if (round.Killer != 0 && LootopiaTeams.Together(Playlist, round.Killer, selfId))
        {
            news = $"TEAM-MATE {round.Killer} ELIMINATED PLAYER {round.Victim}";
        }
        else
        {
            news = $"{killer} ELIMINATED PLAYER {round.Victim}";
        }

        if (running) news += $" · {LootopiaScore.Left(Playlist, round.Alive, SidesAlive)}";
        Messaged?.Invoke(LootopiaEventKind.Elim, news);
    }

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
            Damaged?.Invoke(hurt);
            // The storm's bite is small and only outside it; anything else is somebody's shot.
            string cause = hurt <= StormDamagePerSecond && OutsideStorm(WorldPositionOf(GameObject))
                ? "STORM DAMAGE"
                : "HIT BY A PLAYER";
            Messaged?.Invoke(LootopiaEventKind.Damage, $"{cause} · {FormatAmount(hurt)}");
        }

        if (hit)
        {
            HitConfirmed?.Invoke(new LootopiaTarget { Id = string.Empty, Name = string.Empty });
        }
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

        if (Alive && OutsideStorm(WorldPositionOf(GameObject)))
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
    }

    /// <summary>Selects hotbar slot 0 (rifle), 1 (shotgun) or 2 (shield potion).</summary>
    public void SelectWeapon(int slot)
    {
        Weapon = Math.Clamp(slot, 0, 2);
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
        Messaged?.Invoke(LootopiaEventKind.Reload, "SHIELD +50");
        SelectWeapon(0);
    }

    /// <summary>
    /// Fires the current weapon from <paramref name="eyePosition"/> along
    /// <paramref name="direction"/>. Returns null when cadence, ammo, the potion slot or
    /// match state blocks the shot (Lootopia's silent returns, plus its out-of-ammo message).
    /// Offline only: <paramref name="targets"/> are tested with Lootopia's aim test.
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

        LootopiaTarget? hit = null;
        float beamLength = 12f;

        if (targets is not null)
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

        if (hit is not null)
        {
            float damage = Weapon == 0 ? RifleDamage : ShotgunDamage;
            // Lootopia's offline shot applies straight to health (no shield absorb);
            // damage from another player on a server takes shield first.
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
        // A server only runs its storm during a match.
        if (ServerOwned && Round.Phase != LootopiaPhase.Running) return false;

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
    /// Applies local (offline) damage to the player — the bots' hits in Lootopia's offline mode
    /// (<c>updateBots</c> subtracts shield-first and speaks "UNDER FIRE"). Shield absorbs first,
    /// death finishes the match lost, exactly as the storm tick above; <paramref name="feedText"/>
    /// is the feed line spoken after the damage lands.
    /// </summary>
    public void DamageLocalPlayer(float amount, string? feedText = null)
    {
        if (!Active || Finished || !Alive || ServerOwned || amount <= 0f)
        {
            return;
        }

        ApplyLocalDamage(amount);
        if (!string.IsNullOrEmpty(feedText))
        {
            Messaged?.Invoke(LootopiaEventKind.Damage, feedText);
        }
    }

    private void ApplyLocalDamage(float amount)
    {
        float absorbed = Math.Min(Shield, amount);
        Shield -= absorbed;
        Health = Math.Max(0f, Health - (amount - absorbed));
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
