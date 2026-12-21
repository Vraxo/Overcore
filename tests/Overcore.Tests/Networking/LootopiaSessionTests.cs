using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using System.Numerics;
using System.Text.Json;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The session logic with the transport left out: roster welcome/seeding/diffing, authoritative
/// damage bookkeeping, local state sampling (sector, speed, yaw conversion), and the peer
/// smoothing Lootopia's <c>tickPeers</c> performs — replayed here from literal server messages.
/// </summary>
public class LootopiaSessionTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static (LootopiaSession Session, GameObject Player) NewSession()
    {
        GameObject player = new("Player");
        LootopiaSession session = player.AddComponent(new LootopiaSession());
        session.Start();
        return (session, player);
    }

    private const string Welcome = """
        {"type":"welcome","id":"me","room":"solo:zero","playerCount":2,
         "peers":[{"id":"p2","name":"BEA","x":5,"y":0,"z":5,"yaw":0,"health":100,"alive":true}]}
        """;

    [Fact]
    public void Welcome_SeatsSelfAndSeedsPeers()
    {
        (LootopiaSession session, _) = NewSession();
        LootopiaPeerReplica? appeared = null;
        session.PeerAppeared += replica => appeared = replica;

        session.ReceiveMessage(Json(Welcome));

        session.SelfId.Should().Be("me");
        session.Peers.Keys.Should().Contain("p2");
        appeared.Should().NotBeNull();
        appeared!.Latest.Name.Should().Be("BEA");
        appeared.Proxy.Transform.WorldPosition.Should().Be(new Vector3(5f, 0f, 5f));
    }

    [Fact]
    public void Roster_AddsUpdatesAndRemovesPeers()
    {
        (LootopiaSession session, _) = NewSession();
        session.ReceiveMessage(Json(Welcome));

        session.ReceiveMessage(Json("""
            {"type":"players","peers":[
              {"id":"me","name":"ME","x":0,"y":0,"z":0,"yaw":0,"pitch":0,"face":0,"speed":0,"weapon":0,"health":100,"alive":true},
              {"id":"p2","name":"BEA","x":9,"y":1,"z":5,"yaw":0,"pitch":0,"face":1,"speed":4,"weapon":0,"health":90,"alive":true},
              {"id":"p3","name":"CY","x":-2,"y":0,"z":2,"yaw":0,"pitch":0,"face":0,"speed":0,"weapon":0,"health":100,"alive":true}]}
            """));

        session.Peers.Keys.Should().BeEquivalentTo(["p2", "p3"]);
        session.Peers["p2"].Latest.X.Should().BeApproximately(9f, 1e-6f);
        session.Peers["p2"].Latest.Face.Should().BeApproximately(1f, 1e-6f);

        string? removed = null;
        session.PeerRemoved += id => removed = id;
        session.ReceiveMessage(Json("""
            {"type":"players","peers":[
              {"id":"p3","name":"CY","x":-2,"y":0,"z":2,"yaw":0,"pitch":0,"face":0,"speed":0,"weapon":0,"health":100,"alive":true}]}
            """));

        removed.Should().Be("p2");
        session.Peers.Keys.Should().Contain("p3").And.NotContain("p2");
    }

    [Fact]
    public void Damage_UpdatesLocalsAndRaisesOnlyForSelf()
    {
        (LootopiaSession session, _) = NewSession();
        session.ReceiveMessage(Json(Welcome));
        LootopiaDamage? seen = null;
        session.DamageReceived += damage => seen = damage;

        session.ReceiveMessage(Json("""
            {"type":"damage","self":"me","target":"me","amount":26,"health":74,"shield":24,
             "eliminated":false,"attacker":"p2"}
            """));

        session.LocalHealth.Should().BeApproximately(74f, 1e-6f);
        session.LocalShield.Should().BeApproximately(24f, 1e-6f);
        session.LocalAlive.Should().BeTrue();
        seen.Should().NotBeNull();
        seen!.AttackerId.Should().Be("p2");

        session.ReceiveMessage(Json("""
            {"type":"damage","self":"me","target":"me","amount":5,"health":0,"shield":0,
             "eliminated":true,"source":"storm"}
            """));
        session.LocalAlive.Should().BeFalse();
    }

    [Fact]
    public void EliminationAndVictory_RaiseOnlyWhenTheyAreOurs()
    {
        (LootopiaSession session, _) = NewSession();
        session.ReceiveMessage(Json(Welcome));

        string? eliminated = null;
        session.EliminationConfirmed += name => eliminated = name;
        bool victory = false;
        session.VictoryReceived += () => victory = true;

        session.ReceiveMessage(Json("""{"type":"elimination","self":"p2","killer":"p2","name":"ME"}"""));
        eliminated.Should().BeNull();

        session.ReceiveMessage(Json("""{"type":"elimination","self":"me","killer":"me","name":"BEA"}"""));
        eliminated.Should().Be("BEA");

        session.ReceiveMessage(Json("""{"type":"victory","self":"p2"}"""));
        victory.Should().BeFalse();

        session.ReceiveMessage(Json("""{"type":"victory","self":"me"}"""));
        victory.Should().BeTrue();
    }

    [Fact]
    public void CaptureLocalState_SamplesSpeedSectorAndConvertedAngles()
    {
        (LootopiaSession session, GameObject player) = NewSession();
        player.Transform.WorldPosition = Vector3.Zero;
        session.Update(0.05f);
        session.CaptureLocalState(); // establishes the velocity baseline

        // Strafe right (Overcore +X): with the identity rotation the body faces −Z, so the aim
        // yaw reads π in Lootopia convention and the world +X velocity is the right sector (2).
        player.Transform.WorldPosition = new Vector3(0.1f, 0f, 0f);
        session.Update(0.05f);

        LootopiaLocalState state = session.CaptureLocalState();
        state.X.Should().BeApproximately(0.1f, 1e-6f);
        state.Speed.Should().BeGreaterThan(0.35f);
        state.Dir.Should().Be(2);
        state.Yaw.Should().BeApproximately(MathF.PI, 1e-3f);
        // Face wraps to [-π, π], so π and −π are the same facing: compare through the wrap.
        LootopiaAngles.WrapAngle(state.Face - MathF.PI).Should().BeApproximately(0f, 1e-3f);
        state.Alive.Should().BeTrue();
        state.Health.Should().Be(100f);
    }

    [Fact]
    public void PeerProxy_ChasesItsTargetWithExponentialSmoothing()
    {
        (LootopiaSession session, _) = NewSession();
        session.ReceiveMessage(Json(Welcome));
        LootopiaPeerReplica replica = session.Peers["p2"];

        session.ReceiveMessage(Json("""
            {"type":"players","peers":[
              {"id":"p2","name":"BEA","x":20,"y":0,"z":5,"yaw":0,"pitch":0,"face":0,"speed":8,"weapon":0,"health":100,"alive":true}]}
            """));

        for (int step = 0; step < 30; step++)
        {
            session.Update(0.05f);
        }

        float x = replica.Proxy.Transform.WorldPosition.X;
        x.Should().BeGreaterThan(19.5f);
        x.Should().BeLessThanOrEqualTo(20f + 1e-4f);
        replica.InferredSpeed.Should().BeGreaterThanOrEqualTo(0f);
    }

    [Fact]
    public void Catalog_OffersTheLootopiaComponents()
    {
        ComponentCatalog.Find("Lootopia Session")!.ComponentType.Should().Be(typeof(LootopiaSession));
        ComponentCatalog.Find("Lootopia Remote Avatar")!.ComponentType.Should().Be(typeof(LootopiaRemoteAvatar));
    }
}
