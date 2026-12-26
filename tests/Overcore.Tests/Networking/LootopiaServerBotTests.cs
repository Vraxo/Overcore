using AwesomeAssertions;
using Overcore.Netcode;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The bots that live on the server: they see the players the simulation holds, aim at the ones who are not on their
/// side, close to Lootopia's fighting range, and hand back the command a client would have sent.
/// </summary>
public class LootopiaServerBotTests
{
    private static LootopiaBotSighting At(int id, float x, float z, bool alive = true) =>
        new(id, new Vector3(x, 0f, z), alive);

    private static LootopiaServerBot Bot(LootopiaPlaylist playlist = LootopiaPlaylist.Solo, int id = 1)
    {
        LootopiaServerBot bot = new(id, playlist) { Spread = 0f };

        return bot;
    }

    [Fact]
    public void AimsAtTheNearestPlayerItCanSee()
    {
        LootopiaServerBot bot = Bot();
        LootopiaMovementState self = LootopiaMovementState.At(Vector3.Zero);

        // Straight ahead down +Z, twenty metres off: no yaw, no pitch but for the body's middle.
        PlayerCommand command = bot.Next(self, [At(2, 0f, 20f)]);

        command.Yaw.Should().BeApproximately(0f, 1e-3f);
        command.Pitch.Should().BeInRange(-0.05f, 0.05f);
        command.Has(PlayerButtons.Fire).Should().BeTrue("20 m is inside Lootopia's 31 m");
    }

    [Fact]
    public void PicksTheNearestEnemy()
    {
        LootopiaServerBot bot = Bot();

        PlayerCommand command = bot.Next(LootopiaMovementState.At(Vector3.Zero), [At(2, 30f, 0f), At(3, 0f, 12f)]);

        command.Yaw.Should().BeApproximately(0f, 1e-3f, "player 3 at twelve metres is nearer than player 2 at thirty");
    }

    [Fact]
    public void SkipsTheEliminated()
    {
        LootopiaServerBot bot = Bot();

        PlayerCommand command = bot.Next(
            LootopiaMovementState.At(Vector3.Zero), [At(2, 0f, 5f, alive: false), At(3, 10f, 0f)]);

        command.Yaw.Should().BeApproximately(MathF.PI / 2f, 1e-3f, "the one at five metres is out of the match");
    }

    [Fact]
    public void NeverAimsAtATeamMate()
    {
        // In duos players 1 and 2 are one side, and 3 is the other.
        LootopiaServerBot bot = Bot(LootopiaPlaylist.Duos);

        PlayerCommand command = bot.Next(
            LootopiaMovementState.At(Vector3.Zero), [At(2, 0f, 4f), At(3, 20f, 0f)]);

        command.Yaw.Should().BeApproximately(MathF.PI / 2f, 1e-3f, "the team-mate in front of it is not a target");
        command.Has(PlayerButtons.Fire).Should().BeTrue();

        // Nothing but team-mates in sight: it has no target at all and goes back to wandering.
        LootopiaServerBot alone = Bot(LootopiaPlaylist.Duos);
        PlayerCommand noTarget = alone.Next(LootopiaMovementState.At(Vector3.Zero), [At(2, 0f, 4f)]);

        noTarget.Has(PlayerButtons.Fire).Should().BeFalse();
    }

    [Fact]
    public void OnlyFiresInsideItsRangeAndRunsAtWhatIsBeyondIt()
    {
        LootopiaServerBot bot = Bot();
        LootopiaMovementState self = LootopiaMovementState.At(Vector3.Zero);

        PlayerCommand far = bot.Next(self, [At(2, 0f, 45f)]);

        far.Has(PlayerButtons.Fire).Should().BeFalse("45 m is outside Lootopia's 31 m");
        far.MoveY.Should().Be(PlayerCommand.Axis(1f), "it closes the distance");
        far.Has(PlayerButtons.Sprint).Should().BeTrue("and does it at a run");

        LootopiaServerBot close = Bot();
        PlayerCommand near = close.Next(self, [At(2, 0f, 20f)]);

        near.Has(PlayerButtons.Fire).Should().BeTrue();
        near.Has(PlayerButtons.Sprint).Should().BeFalse("there is nothing to run to inside fighting range");
    }

    [Fact]
    public void NobodyInSightMeansItWanders()
    {
        LootopiaServerBot bot = Bot();
        LootopiaMovementState self = LootopiaMovementState.At(Vector3.Zero);

        PlayerCommand first = bot.Next(self, []);
        PlayerCommand second = bot.Next(self, []);

        first.Tick.Should().Be(1u);
        second.Tick.Should().Be(2u, "a command's tick is its sender's sequence number");
        first.Has(PlayerButtons.Fire).Should().BeFalse();

        // Wandering is seeded by the id, so two servers replaying the same run ask for the same commands.
        LootopiaServerBot twin = Bot();
        twin.Next(self, []).Should().Be(first);
    }

    [Fact]
    public void StrafesInsideCloseRange()
    {
        LootopiaServerBot bot = Bot();
        LootopiaMovementState self = LootopiaMovementState.At(Vector3.Zero);

        // The strafe is a sine of about a 2 s period, so a window has to be longer than half of one to see both ways.
        List<sbyte> sideways = [];
        for (int tick = 0; tick < 200; tick++)
        {
            PlayerCommand command = bot.Next(self, [At(2, 0f, 5f)]);
            command.MoveY.Should().Be(0, "it has arrived");
            sideways.Add(command.MoveX);
        }

        sideways.Should().Contain(value => value > 0).And.Contain(value => value < 0, "it crosses back and forth");
    }

    [Fact]
    public void ReloadsWhenEmptyAndPutsThePotionAway()
    {
        LootopiaServerBot bot = Bot();
        LootopiaMovementState empty = LootopiaMovementState.At(Vector3.Zero);
        empty.Arsenal.Ammo = 0;

        bot.Next(empty, [At(2, 0f, 10f)]).Has(PlayerButtons.Reload).Should().BeTrue();

        LootopiaMovementState potion = LootopiaMovementState.At(Vector3.Zero);
        potion.Arsenal.Weapon = 2;

        bot.Next(potion, [At(2, 0f, 10f)]).Has(PlayerButtons.Weapon1).Should().BeTrue("a bot with a potion out has no gun");
    }

    [Fact]
    public void DoesNothingWhileEliminated()
    {
        LootopiaServerBot bot = Bot();
        LootopiaMovementState dead = LootopiaMovementState.At(Vector3.Zero);
        dead.Dead = true;

        PlayerCommand command = bot.Next(dead, [At(2, 0f, 5f)]);

        command.Buttons.Should().Be(PlayerButtons.None);
        command.MoveY.Should().Be(0);
    }

    [Fact]
    public void SpreadMovesTheAimAndIsBounded()
    {
        LootopiaServerBot bot = new(1) { Spread = 0.05f };
        LootopiaMovementState self = LootopiaMovementState.At(Vector3.Zero);

        // The aim is jittered on a timer, so it wanders around the target instead of pinning it.
        float[] yaws = [.. Enumerable.Range(0, 200).Select(_ => bot.Next(self, [At(2, 0f, 20f)]).Yaw)];

        yaws.Min().Should().BeGreaterThanOrEqualTo(-0.0501f);
        yaws.Max().Should().BeLessThanOrEqualTo(0.0501f);
        (yaws.Max() - yaws.Min()).Should().BeGreaterThan(0.01f,
            "a bot that never misses is an executioner, not a nuisance");
    }
}
