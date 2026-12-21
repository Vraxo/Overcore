using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The presentation half of the gameplay layer: shot-direction maths, effect spawning from
/// local and remote shots, pickup visuals, and the HUD's pure readout helpers.
/// </summary>
public class LootopiaGameplayTests
{
    [Fact]
    public void ShotDirection_UsesLootopiaYawPitchComponents()
    {
        LootopiaEffects.ShotDirection(0f, 0f).Should().Be(Vector3.UnitZ);
        LootopiaEffects.ShotDirection(MathF.PI / 2f, 0f).X.Should().BeApproximately(1f, 1e-6f);
        LootopiaEffects.ShotDirection(0f, MathF.PI / 2f).Y.Should().BeApproximately(1f, 1e-6f);

    }

    [Fact]
    public void RemoteMuzzleOrigin_RaisesAndPushesOutLikeLootopia()
    {
        LootopiaPlayerShot shot = new("p2", 3f, 4f, 0f, 0f, 0);
        Vector3 origin = LootopiaEffects.RemoteMuzzleOrigin(shot, Vector3.UnitZ);

        origin.Should().Be(new Vector3(3f, 1.3f, 4.7f));
    }

    [Fact]
    public void LocalShot_SpawnsTracerAndFlashIntoTheScene()
    {
        GameObject player = new("Player");
        LootopiaMatch match = player.AddComponent(new LootopiaMatch());
        LootopiaEffects effects = player.AddComponent(new LootopiaEffects());
        Scene scene = new("Test.scene", [player]);
        effects.Match = match;
        match.StartMatch();

        match.TryFire(new Vector3(0f, 1.5f, 0f), Vector3.UnitZ, new Vector3(0f, 1.4f, 0.5f), aiming: false)
            .Should().NotBeNull();

        scene.GameObjects.Select(go => go.Name).Should().Contain("Tracer");
        scene.GameObjects.Select(go => go.Name).Should().Contain("MuzzleFlash");
    }

    [Fact]
    public void Pickup_BuildsCoreRingAndLight_AndHidesAsAUnit()
    {
        GameObject go = new("Pickup");
        Pickup pickup = go.AddComponent(new Pickup { Kind = PickupKind.Shield });
        pickup.Start();

        go.Transform.Children.Should().HaveCount(3);
        go.Transform.Children[0].GameObject.GetComponent<MeshRenderer>().Should().NotBeNull();
        go.Transform.Children[1].GameObject.GetComponent<MeshRenderer>().Should().NotBeNull();
        go.Transform.Children[2].GameObject.GetComponent<Light>().Should().NotBeNull();

        pickup.SetAvailable(false);
        pickup.Available.Should().BeFalse();
        go.Transform.Children.Should().OnlyContain(child => !child.GameObject.ActiveSelf);

        pickup.SetAvailable(true);
        pickup.Available.Should().BeTrue();
        go.Transform.Children.Should().OnlyContain(child => child.GameObject.ActiveSelf);
    }

    [Fact]
    public void HudHelpers_BarFractionsAmmoAndPrompt()
    {
        LootopiaHud.BarFraction(50f, 100f).Should().BeApproximately(0.5f, 1e-6f);
        LootopiaHud.BarFraction(150f, 100f).Should().Be(1f);
        LootopiaHud.BarFraction(-5f, 100f).Should().Be(0f);
        LootopiaHud.BarFraction(10f, 0f).Should().Be(0f);

        LootopiaHud.AmmoReadout(0, 30, 90, 8, 24, 1).Should().Be(("30", "90"));
        LootopiaHud.AmmoReadout(1, 30, 90, 8, 24, 1).Should().Be(("8", "24"));
        LootopiaHud.AmmoReadout(2, 30, 90, 8, 24, 1).Should().Be(("1", "—"));

        LootopiaHud.PickupPrompt(null).Should().BeEmpty();
    }

    [Fact]
    public void PickupPrompt_NamesTheKind()
    {
        GameObject ammoGo = new("A");
        Pickup ammo = ammoGo.AddComponent(new Pickup { Kind = PickupKind.Ammo });
        GameObject shieldGo = new("S");
        Pickup shield = shieldGo.AddComponent(new Pickup { Kind = PickupKind.Shield });

        LootopiaHud.PickupPrompt(ammo).Should().Be("E · PICK UP TACTICAL AMMO");
        LootopiaHud.PickupPrompt(shield).Should().Be("E · PICK UP SHIELD POTION");
    }

    [Fact]
    public void Catalog_OffersTheGameplayComponents()
    {
        ComponentCatalog.Find("Lootopia Match")!.ComponentType.Should().Be(typeof(LootopiaMatch));
        ComponentCatalog.Find("Lootopia Effects")!.ComponentType.Should().Be(typeof(LootopiaEffects));
        ComponentCatalog.Find("Lootopia HUD")!.ComponentType.Should().Be(typeof(LootopiaHud));
        ComponentCatalog.Find("Pickup")!.ComponentType.Should().Be(typeof(Pickup));
        ComponentCatalog.Find("Lootopia Storm Wall")!.ComponentType.Should().Be(typeof(LootopiaStormWall));
    }
}
