using AwesomeAssertions;
using Overcore.Networking;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The Lootopia wire schema in both directions: the server's messages parsed with the reference
/// client's tolerance, and the client's packets built byte-for-byte as Lootopia builds them.
/// The JSON literals are the shapes <c>server/gameServer.ts</c>, <c>server/protocol.ts</c> and
/// <c>peers.ts</c> actually emit and send.
/// </summary>
public class LootopiaProtocolTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    // ------------------------------------------------------------------ parsing

    [Fact]
    public void Welcome_ParsesIdentityRoomAndSeedPeers()
    {
        JsonElement message = Json("""
            {"type":"welcome","id":"me-1","room":"solo:zero","playerCount":2,
             "peers":[{"id":"p2","name":"RANGER","x":1,"y":2,"z":3,"yaw":0.5,"health":80,"alive":true}]}
            """);

        LootopiaProtocol.TryParseWelcome(message, out LootopiaWelcome welcome).Should().BeTrue();
        welcome.Id.Should().Be("me-1");
        welcome.Room.Should().Be("solo:zero");
        welcome.PlayerCount.Should().Be(2);
        welcome.Peers.Should().ContainSingle();

        LootopiaPeerState peer = welcome.Peers[0];
        peer.Name.Should().Be("RANGER");
        peer.X.Should().BeApproximately(1f, 1e-6f);
        peer.Y.Should().BeApproximately(2f, 1e-6f);
        peer.Z.Should().BeApproximately(3f, 1e-6f);
        peer.Health.Should().BeApproximately(80f, 1e-6f);
        // The welcome subset carries no face: it falls back to the aim yaw, as in peers.ts.
        peer.Face.Should().BeApproximately(0.5f, 1e-6f);
        peer.Speed.Should().Be(0f);
        peer.Alive.Should().BeTrue();
    }

    [Fact]
    public void Roster_ParsesTheFullPeerState()
    {
        JsonElement message = Json("""
            {"type":"players","peers":[{"id":"p2","name":"BEA","x":-4,"y":1.5,"z":7,"yaw":0.9,"pitch":-0.2,
             "face":0.7,"speed":8.2,"crouched":false,"dir":3,"sliding":true,"aiming":true,"airborne":false,
             "weapon":1,"health":64,"alive":true}]}
            """);

        LootopiaProtocol.TryParseRoster(message, out IReadOnlyList<LootopiaPeerState> peers).Should().BeTrue();
        LootopiaPeerState peer = peers.Should().ContainSingle().Subject;
        peer.Face.Should().BeApproximately(0.7f, 1e-6f);
        peer.Yaw.Should().BeApproximately(0.9f, 1e-6f);
        peer.Pitch.Should().BeApproximately(-0.2f, 1e-6f);
        peer.Speed.Should().BeApproximately(8.2f, 1e-6f);
        peer.Dir.Should().Be(3);
        peer.Sliding.Should().BeTrue();
        peer.Aiming.Should().BeTrue();
        peer.Weapon.Should().Be(1);
        peer.Health.Should().BeApproximately(64f, 1e-6f);
    }

    [Fact]
    public void Damage_ParsesHitAndStormVariants()
    {
        LootopiaProtocol.TryParseDamage(Json("""
            {"type":"damage","self":"me","target":"me","amount":26,"health":74,"shield":24,
             "eliminated":false,"attacker":"p2"}
            """), out LootopiaDamage hit).Should().BeTrue();
        hit.AttackerId.Should().Be("p2");
        hit.Source.Should().BeEmpty();
        hit.Shield.Should().BeApproximately(24f, 1e-6f);
        hit.Eliminated.Should().BeFalse();

        LootopiaProtocol.TryParseDamage(Json("""
            {"type":"damage","self":"me","target":"me","amount":5,"health":0,"shield":0,
             "eliminated":true,"source":"storm"}
            """), out LootopiaDamage storm).Should().BeTrue();
        storm.Source.Should().Be("storm");
        storm.AttackerId.Should().BeEmpty();
        storm.Eliminated.Should().BeTrue();
    }

    [Fact]
    public void ShotEliminationVictoryAndNotice_Parse()
    {
        LootopiaProtocol.TryParsePlayerShot(Json(
            """{"type":"player-shot","id":"p2","x":3,"z":-8,"yaw":1.2,"pitch":0.1,"weapon":0}"""),
            out LootopiaPlayerShot shot).Should().BeTrue();
        shot.Id.Should().Be("p2");
        shot.Z.Should().BeApproximately(-8f, 1e-6f);
        shot.Yaw.Should().BeApproximately(1.2f, 1e-6f);

        LootopiaProtocol.TryParseElimination(Json(
            """{"type":"elimination","self":"me","killer":"me","name":"BEA"}"""),
            out LootopiaElimination elimination).Should().BeTrue();
        elimination.Killer.Should().Be("me");
        elimination.Name.Should().Be("BEA");

        LootopiaProtocol.TryParseVictory(Json("""{"type":"victory","self":"me"}"""), out string selfId)
            .Should().BeTrue();
        selfId.Should().Be("me");

        LootopiaProtocol.TryParseNotice(Json("""{"type":"notice","message":"BEA DROPPED IN"}"""), out string notice)
            .Should().BeTrue();
        notice.Should().Be("BEA DROPPED IN");
    }

    [Fact]
    public void Parsers_RejectOtherMessageTypes()
    {
        JsonElement roster = Json("""{"type":"players","peers":[]}""");
        LootopiaProtocol.TryParseDamage(roster, out _).Should().BeFalse();
        LootopiaProtocol.TryParseWelcome(roster, out _).Should().BeFalse();
        LootopiaProtocol.TryParseVictory(roster, out _).Should().BeFalse();
        LootopiaProtocol.TryParseRoster(Json("""{"peers":[]}"""), out _).Should().BeFalse();
    }

    // ------------------------------------------------------------------ building

    [Fact]
    public void BuildState_MatchesSendPlayerStatesWireShape()
    {
        LootopiaLocalState state = new()
        {
            X = 1f, Y = 2f, Z = 3f, Yaw = 0.4f, Pitch = -0.1f, Face = 0.3f, Speed = 8f,
            Crouched = true, Dir = 5, Sliding = false, Aiming = true, Airborne = false,
            Weapon = 1, Health = 70f, Alive = true,
        };

        JsonObject packet = LootopiaProtocol.BuildState(state);

        packet.Select(pair => pair.Key).Should().BeEquivalentTo(
            ["type", "x", "y", "z", "yaw", "pitch", "face", "speed", "crouched", "dir",
             "sliding", "aiming", "airborne", "weapon", "health", "alive"]);
        packet["type"]!.GetValue<string>().Should().Be("state");
        packet["yaw"]!.GetValue<float>().Should().BeApproximately(0.4f, 1e-6f);
        packet["dir"]!.GetValue<int>().Should().Be(5);
        packet["crouched"]!.GetValue<bool>().Should().BeTrue();
        packet["weapon"]!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public void BuildShootAndReady_MatchTheWireShape()
    {
        JsonObject shoot = LootopiaProtocol.BuildShoot(1, 0.9f, -0.2f);
        shoot.Select(pair => pair.Key).Should().BeEquivalentTo(["type", "weapon", "yaw", "pitch"]);
        shoot["type"]!.GetValue<string>().Should().Be("shoot");
        shoot["weapon"]!.GetValue<int>().Should().Be(1);

        LootopiaProtocol.BuildReady()["type"]!.GetValue<string>().Should().Be("ready");
    }

    // ------------------------------------------------------------------ sectors and smoothing

    [Fact]
    public void SectorFromVelocity_MatchesMovementTsConventions()
    {
        // Yaw 0 faces +Z in Lootopia convention.
        LootopiaAngles.SectorFromVelocity(0f, 1f, 0f).Should().Be(0);
        LootopiaAngles.SectorFromVelocity(1f, 0f, 0f).Should().Be(6);
        LootopiaAngles.SectorFromVelocity(0f, -1f, 0f).Should().Be(4);
        LootopiaAngles.SectorFromVelocity(-1f, 0f, 0f).Should().Be(2);

        // Yaw π/2 faces +X: moving +X is forward again, moving +Z is the left sector.
        LootopiaAngles.SectorFromVelocity(1f, 0f, MathF.PI / 2f).Should().Be(0);
        LootopiaAngles.SectorFromVelocity(0f, 1f, MathF.PI / 2f).Should().Be(2);
    }

    [Fact]
    public void DirectionFromSector_RoundTripsThroughSectorFromVelocity()
    {
        float yaw = 0.7f;
        float forwardX = MathF.Sin(yaw), forwardZ = MathF.Cos(yaw);
        float rightX = -MathF.Cos(yaw), rightZ = MathF.Sin(yaw);

        for (int sector = 0; sector < 8; sector++)
        {
            (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(sector);
            float velocityX = (rightX * directionX) + (forwardX * directionY);
            float velocityZ = (rightZ * directionX) + (forwardZ * directionY);

            LootopiaAngles.SectorFromVelocity(velocityX, velocityZ, yaw).Should().Be(sector);
        }

        (float x0, float y0) = LootopiaAngles.DirectionFromSector(0);
        x0.Should().BeApproximately(0f, 1e-6f);
        y0.Should().BeApproximately(1f, 1e-6f);
        (float x2, float y2) = LootopiaAngles.DirectionFromSector(2);
        x2.Should().BeApproximately(1f, 1e-6f);
        y2.Should().BeApproximately(0f, 1e-6f);
        (float x4, float y4) = LootopiaAngles.DirectionFromSector(4);
        x4.Should().BeApproximately(0f, 1e-6f);
        y4.Should().BeApproximately(-1f, 1e-6f);
    }

    [Fact]
    public void SmoothDampAngle_ConvergesWithoutOvershoot_OnTheShortestArc()
    {
        float velocity = 0f;
        float angle = 0f;
        for (int step = 0; step < 240; step++)
        {
            angle = LootopiaAngles.SmoothDampAngle(angle, MathF.PI / 2f, ref velocity, 0.12f, 1f / 60f);
        }

        angle.Should().BeApproximately(MathF.PI / 2f, 0.01f);

        // Across the ±π seam the short way is through π, not back through 0.
        velocity = 0f;
        float seam = 3f;
        seam = LootopiaAngles.SmoothDampAngle(seam, -3f, ref velocity, 0.12f, 1f / 60f);
        seam.Should().BeGreaterThan(3f);
        for (int step = 0; step < 240; step++)
        {
            seam = LootopiaAngles.SmoothDampAngle(seam, -3f, ref velocity, 0.12f, 1f / 60f);
        }

        LootopiaAngles.WrapAngle(seam).Should().BeApproximately(-3f, 0.01f);
    }
}
