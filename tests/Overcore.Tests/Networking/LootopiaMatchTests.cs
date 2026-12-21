using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using System.Numerics;
using System.Text.Json;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// Lootopia's client gameplay rules: cadence/ammo/reload, potions, the storm clock,
/// offline prediction, pickup collection, and online mirroring off the session — replayed
/// against the numbers and message texts of combat.ts/storm.ts/matchFlow.ts.
/// </summary>
public class LootopiaMatchTests
{
    private static (LootopiaMatch Match, GameObject Player, List<(LootopiaEventKind Kind, string Text)> Feed) NewMatch()
    {
        GameObject player = new("Player");
        LootopiaMatch match = player.AddComponent(new LootopiaMatch());
        List<(LootopiaEventKind, string)> feed = [];
        match.Messaged += (kind, text) => feed.Add((kind, text));
        return (match, player, feed);
    }

    private static LootopiaShotInfo Fire(LootopiaMatch match, bool aiming = false) =>
        match.TryFire(new Vector3(0f, 1.5f, 0f), Vector3.UnitZ, new Vector3(0f, 1.4f, 0.5f), aiming)
        ?? throw new InvalidOperationException("Expected a shot.");

    [Fact]
    public void StartMatch_ResetsToLootopiasOpeningState()
    {
        (LootopiaMatch match, _, _) = NewMatch();
        match.StartMatch();

        match.Active.Should().BeTrue();
        match.Health.Should().Be(100f);
        match.Shield.Should().Be(50f);
        match.Ammo.Should().Be(30);
        match.Reserve.Should().Be(90);
        match.ShotgunAmmo.Should().Be(8);
        match.ShotgunReserve.Should().Be(24);
        match.Potions.Should().Be(1);
        match.Weapon.Should().Be(0);
        match.Elapsed.Should().Be(0f);
        match.StormRadius.Should().Be(56f);
        match.OutsideStorm(Vector3.Zero).Should().BeFalse();
        match.OutsideStorm(new Vector3(60f, 0f, 0f)).Should().BeTrue();
    }

    [Fact]
    public void Cadence_Rifle140msShotgun650ms()
    {
        (LootopiaMatch match, _, _) = NewMatch();
        match.StartMatch();

        Fire(match);
        match.TryFire(Vector3.UnitY, Vector3.UnitZ, Vector3.Zero, false).Should().BeNull();

        match.Update(0.15f);
        Fire(match);

        // Cadence is one clock for both weapons (Lootopia's single lastShot).
        match.SelectWeapon(1);
        match.Update(0.65f);
        Fire(match);
        match.Update(0.2f);
        match.TryFire(Vector3.UnitY, Vector3.UnitZ, Vector3.Zero, false).Should().BeNull();

        match.Update(0.5f);
        Fire(match);
    }

    [Fact]
    public void Ammo_DrainsThenRefusesAndReloadTransfersFromReserve()
    {
        (LootopiaMatch match, _, List<(LootopiaEventKind, string)> feed) = NewMatch();
        match.StartMatch();

        for (int i = 0; i < 30; i++)
        {
            Fire(match);
            match.Update(0.141f);
        }

        match.Ammo.Should().Be(0);
        match.TryFire(Vector3.UnitY, Vector3.UnitZ, Vector3.Zero, false).Should().BeNull();
        feed.Should().Contain((LootopiaEventKind.Reload, "OUT OF AMMO · PRESS R"));

        match.Reload();
        match.Ammo.Should().Be(30);
        match.Reserve.Should().Be(60);
        feed.Should().Contain((LootopiaEventKind.Reload, "RELOADED"));

        // Full-magazine reload is a silent no-op.
        int feedCount = feed.Count;
        match.Reload();
        feed.Should().HaveCount(feedCount);
    }

    [Fact]
    public void Potion_DrinksToFullShieldAndRefusesWhenEmptyOrFull()
    {
        (LootopiaMatch match, _, List<(LootopiaEventKind, string)> feed) = NewMatch();
        match.StartMatch();

        // Wrong slot: nothing happens.
        match.UsePotion();
        match.Shield.Should().Be(50f);

        match.SelectWeapon(2);
        match.UsePotion();
        match.Shield.Should().Be(100f);
        match.Potions.Should().Be(0);
        match.Weapon.Should().Be(0);
        feed.Should().Contain((LootopiaEventKind.Reload, "SHIELD +50"));

        match.SelectWeapon(2);
        match.UsePotion();
        feed.Should().Contain((LootopiaEventKind.Damage, "NO SHIELD POTIONS LEFT"));
    }

    [Fact]
    public void StormRadius_MatchesTheSharedFormulaAndPhasesAnnounce()
    {
        LootopiaMatch.StormRadiusAt(0f).Should().Be(56f);
        LootopiaMatch.StormRadiusAt(65f).Should().Be(56f);
        LootopiaMatch.StormRadiusAt(100f).Should().BeApproximately(56f - 35f * 0.18f, 1e-4f);
        LootopiaMatch.StormRadiusAt(400f).Should().Be(12f);

        (LootopiaMatch match, _, List<(LootopiaEventKind, string)> feed) = NewMatch();
        match.StartMatch();
        for (int i = 0; i < 660; i++)
        {
            match.Update(0.1f);
        }

        feed.Count(e => e.Item1 == LootopiaEventKind.Storm).Should().Be(1);
        feed.Should().Contain((LootopiaEventKind.Storm, "STORM EYE SHRINKING"));

        for (int i = 0; i < 490; i++)
        {
            match.Update(0.1f);
        }

        feed.Count(e => e.Item1 == LootopiaEventKind.Storm).Should().Be(2);
    }

    [Fact]
    public void OfflineStormDamage_TicksShieldFirst()
    {
        (LootopiaMatch match, GameObject player, _) = NewMatch();
        player.Transform.Position = new Vector3(100f, 0f, 0f);
        match.StartMatch();

        for (int i = 0; i < 11; i++)
        {
            match.Update(1f);
        }

        // 11 ticks * 5 = 55: 50 into shield, 5 into health.
        match.Shield.Should().Be(0f);
        match.Health.Should().Be(95f);
    }

    [Fact]
    public void PickTarget_UsesLootopiasAimGeometry()
    {
        LootopiaTarget straight = new() { Id = "a", Name = "A", Position = new Vector3(0f, 0f, 10f) };
        LootopiaTarget wide = new() { Id = "b", Name = "B", Position = new Vector3(2f, 0f, 10f) };
        LootopiaTarget near = new() { Id = "c", Name = "C", Position = new Vector3(0f, 0f, 5f) };
        LootopiaTarget self = new() { Id = "local", Name = "ME", Position = new Vector3(0f, 0f, 3f) };
        LootopiaTarget dead = new() { Id = "d", Name = "D", Position = new Vector3(0f, 0f, 4f), Alive = false };
        LootopiaTarget[] targets = [wide, straight, near, self, dead];

        // Nearest along the line wins; self and dead are skipped.
        LootopiaMatch.PickTarget(Vector3.Zero, Vector3.UnitZ, aiming: false, weapon: 0, targets, "local", out float along)
            .Should().BeSameAs(near);
        along.Should().BeApproximately(5f, 1e-4f);

        // Hip rifle radius 1.4 misses the wide target (perpendicular ~2.25); shotgun hip 2.5 does not.
        LootopiaMatch.PickTarget(Vector3.Zero, Vector3.UnitZ, false, 0, [wide], "local", out _)
            .Should().BeNull();
        LootopiaMatch.PickTarget(Vector3.Zero, Vector3.UnitZ, false, 1, [wide], "local", out _)
            .Should().BeSameAs(wide);

        // Beyond weapon range (67 m rifle) is a miss.
        LootopiaTarget far = new() { Id = "f", Name = "F", Position = new Vector3(0f, 0f, 80f) };
        LootopiaMatch.PickTarget(Vector3.Zero, Vector3.UnitZ, false, 0, [far], "local", out _)
            .Should().BeNull();
    }

    [Fact]
    public void OfflineKill_CountsElimAndFinishesTheMatch()
    {
        (LootopiaMatch match, _, List<(LootopiaEventKind, string)> feed) = NewMatch();
        match.StartMatch();

        LootopiaTarget bot = new() { Id = "b1", Name = "MOSS", Position = new Vector3(0f, 0f, 10f), Health = 26f };
        bool? won = null;
        match.MatchFinished += w => won = w;
        LootopiaTarget? hitTarget = null;
        match.HitConfirmed += t => hitTarget = t;

        LootopiaShotInfo shot = match.TryFire(
            new Vector3(0f, 1.02f, 0f), Vector3.UnitZ, new Vector3(0f, 1.3f, 0.5f),
            aiming: false, targets: [bot])
            ?? throw new InvalidOperationException("Expected a shot.");

        shot.PredictedHit.Should().BeTrue();
        shot.HitTargetId.Should().Be("b1");
        shot.BeamLength.Should().BeApproximately(10f, 1e-4f);
        hitTarget.Should().BeSameAs(bot);
        bot.Alive.Should().BeFalse();
        match.Elims.Should().Be(1);
        feed.Should().Contain((LootopiaEventKind.Hit, string.Empty));
        feed.Should().Contain((LootopiaEventKind.Elim, "MOSS ELIMINATED"));
        won.Should().BeTrue();
        match.Active.Should().BeFalse();
    }

    [Fact]
    public void Pickups_CollectWithCapsAndRefusals()
    {
        (LootopiaMatch match, GameObject player, List<(LootopiaEventKind, string)> feed) = NewMatch();
        match.StartMatch();

        Pickup ammo1 = PlacePickup(PickupKind.Ammo, new Vector3(0f, 1f, 2f));
        Pickup ammo2 = PlacePickup(PickupKind.Ammo, new Vector3(0f, 1f, 2.5f));
        Pickup ammo3 = PlacePickup(PickupKind.Ammo, new Vector3(0f, 1f, 3f));
        Pickup shield1 = PlacePickup(PickupKind.Shield, new Vector3(1f, 1f, 1f));
        Pickup shield2 = PlacePickup(PickupKind.Shield, new Vector3(1.5f, 1f, 1f));
        match.Pickups.AddRange([ammo1, ammo2, ammo3, shield1, shield2]);

        // Nearest first; a refusal (full pouch) leaves that pickup — and blocks nothing else
        // once the player steps closer to the ammo cluster than to the refused potion.
        match.TryCollectPickup(Vector3.Zero).Should().BeSameAs(shield1);
        match.Potions.Should().Be(2);
        match.TryCollectPickup(Vector3.Zero).Should().BeNull();
        feed.Should().Contain((LootopiaEventKind.Damage, "SHIELD POUCH IS FULL"));
        shield2.Available.Should().BeTrue();

        Vector3 atAmmo = new(0f, 0f, 2.9f);
        match.TryCollectPickup(atAmmo).Should().BeSameAs(ammo3);
        match.ShotgunReserve.Should().Be(36);
        match.TryCollectPickup(atAmmo).Should().BeSameAs(ammo2);
        match.ShotgunReserve.Should().Be(48);
        match.TryCollectPickup(atAmmo).Should().BeNull();
        feed.Should().Contain((LootopiaEventKind.Damage, "SHOTGUN AMMO IS FULL"));
        ammo1.Available.Should().BeTrue();

        // Out of reach entirely.
        match.TryCollectPickup(new Vector3(50f, 0f, 50f)).Should().BeNull();

        // StartMatch puts everything back.
        match.StartMatch();
        ammo1.Available.Should().BeTrue();
        shield1.Available.Should().BeTrue();
        match.ShotgunReserve.Should().Be(24);
        _ = player;
    }

    [Fact]
    public void OnlineDamage_MirrorsServerVitalsAndEliminationEndsMatch()
    {
        GameObject player = new("Player");
        LootopiaSession session = player.AddComponent(new LootopiaSession());
        session.Start();
        LootopiaMatch match = player.AddComponent(new LootopiaMatch());
        match.Session = session;
        match.StartMatch();

        LootopiaDamage? seen = null;
        match.Damaged += d => seen = d;
        bool? won = null;
        match.MatchFinished += w => won = w;

        static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

        session.ReceiveMessage(Json(
            """{"type":"damage","self":"me","target":"me","amount":26,"health":74,"shield":24,"eliminated":false,"attacker":"p2"}"""));
        match.Health.Should().Be(74f);
        match.Shield.Should().Be(24f);
        seen.Should().NotBeNull();
        seen!.Amount.Should().Be(26f);
        match.Finished.Should().BeFalse();

        session.ReceiveMessage(Json(
            """{"type":"damage","self":"me","target":"me","amount":5,"health":0,"shield":0,"eliminated":true,"source":"storm"}"""));
        match.Health.Should().Be(0f);
        match.Finished.Should().BeTrue();
        won.Should().BeFalse();
    }

    private static Pickup PlacePickup(PickupKind kind, Vector3 position)
    {
        GameObject go = new("Pickup");
        go.Transform.Position = position;
        return go.AddComponent(new Pickup { Kind = kind });
    }
}
