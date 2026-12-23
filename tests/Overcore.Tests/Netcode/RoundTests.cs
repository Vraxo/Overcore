using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Netcode;

/// <summary>Matches as the server runs them: countdown, storm, one winner, and again.</summary>
public sealed class RoundTests : IDisposable
{
    private const int Countdown = 30;
    private const int Result = 30;

    private readonly LootopiaCombat _combat;
    private readonly ServerSimulation _simulation;
    // Where each player starts a match, by the order they are in.
    private readonly Vector3[] _starts = [new(0f, 0f, -2f), new(0f, 0f, 4f), new(20f, 0f, 0f), new(-20f, 0f, 0f)];
    private uint _sequence;

    public RoundTests()
    {
        _combat = new LootopiaCombat
        {
            Rounds = true,
            CountdownTicks = Countdown,
            ResultTicks = Result,
            Spawns = index => _starts[index % 7 % _starts.Length],
        };
        _simulation = new ServerSimulation(new ServerSimulationOptions
        {
            ProjectDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "ProjectTemplates", "lootopia"),
            Rules = _combat,
            CreatePlayer = id =>
            {
                GameObject player = new($"Player {id}");
                player.AddComponent(new LootopiaPawn());
                return player;
            },
        });
    }

    private LootopiaPawn Pawn(int id) => (LootopiaPawn)_simulation.GetPawn(id);

    /// <summary>One tick, with player 1 holding <paramref name="buttons"/> and the rest still.</summary>
    private void Step(PlayerButtons buttons = PlayerButtons.None)
    {
        _sequence++;
        foreach (int id in _simulation.PlayerIds)
        {
            PlayerButtons held = id == 1 ? buttons : PlayerButtons.None;
            _simulation.Submit(id, new PlayerCommand(_sequence, 0, 0, 0f, -0.1f, held));
        }

        _simulation.Step();
    }

    private void Run(int ticks, PlayerButtons buttons = PlayerButtons.None)
    {
        for (int i = 0; i < ticks; i++) Step(buttons);
    }

    private void StartMatch(int players)
    {
        for (int id = 1; id <= players; id++) _simulation.AddPlayer(id, new Vector3(id * 3f, 0f, -20f));
        Run(Countdown + 5);
        _combat.Phase.Should().Be(LootopiaPhase.Running);
    }

    [Fact]
    public void OnePlayerWaitsAndTwoAreCountedDown()
    {
        _simulation.AddPlayer(1, Vector3.Zero);
        Run(Countdown * 2);
        _combat.Phase.Should().Be(LootopiaPhase.Waiting);

        _simulation.AddPlayer(2, new Vector3(3f, 0f, 0f));
        Step();
        _combat.Phase.Should().Be(LootopiaPhase.Countdown);
        Run(Countdown);

        _combat.Phase.Should().Be(LootopiaPhase.Running);
        Pawn(1).State.Position.X.Should().BeApproximately(_starts[0].X, 0.1f);
        Pawn(2).State.Position.Z.Should().BeApproximately(_starts[1].Z, 0.1f);
        Pawn(2).Round.Alive.Should().Be(2);
    }

    [Fact]
    public void TheLastOneStandingWinsAndThenItStartsAgain()
    {
        StartMatch(2);

        // Player 1 faces player 2, six rifle hits away from winning.
        Run(60, PlayerButtons.Fire);

        _combat.Phase.Should().Be(LootopiaPhase.Over);
        LootopiaRound round = Pawn(2).Round;
        round.Winner.Should().Be(1);
        (round.Killer, round.Victim).Should().Be((1, 2));
        Pawn(2).State.Dead.Should().BeTrue();

        Run(Result + Countdown + 5);

        _combat.Phase.Should().Be(LootopiaPhase.Running);
        Pawn(2).State.Dead.Should().BeFalse();
        Pawn(2).Vitals.Health.Should().Be(100);
        Pawn(1).Vitals.Elims.Should().Be(0);
    }

    [Fact]
    public void TheEliminatedStayOutUntilTheMatchEnds()
    {
        StartMatch(3);

        Run(60, PlayerButtons.Fire);
        Run(LootopiaCombat.RespawnTicks * 2);

        _combat.Phase.Should().Be(LootopiaPhase.Running);
        Pawn(2).State.Dead.Should().BeTrue();
        Pawn(3).Round.Alive.Should().Be(2);
    }

    [Fact]
    public void TheEliminatedWatchTheirKillerAndThenSomebodyElse()
    {
        StartMatch(4);

        Run(60, PlayerButtons.Fire);

        Pawn(2).Round.Watching.Should().Be(1);
        _combat.ViewOf(2).Should().Be(1);
        _combat.ViewOf(3).Should().Be(3);
        Pawn(3).Round.Watching.Should().Be(0);

        _simulation.RemovePlayer(1);
        Step();

        _combat.ViewOf(2).Should().Be(3);
    }

    [Fact]
    public void LateArrivalsWaitForTheNextMatch()
    {
        StartMatch(2);

        _simulation.AddPlayer(3, Vector3.Zero);
        Run(LootopiaCombat.RespawnTicks * 2);

        Pawn(3).State.Dead.Should().BeTrue();
        _combat.Phase.Should().Be(LootopiaPhase.Running);
    }

    [Fact]
    public void TheStormWearsDownThoseOutsideIt()
    {
        // Past the storm's opening radius of 56 m.
        _starts[1] = new Vector3(0f, 0f, 60f);
        StartMatch(2);

        Run(10 * 60);

        Pawn(1).Vitals.Shield.Should().Be(50);
        Pawn(2).Vitals.Shield.Should().BeInRange(0, 5);

        // 150 points of shield and health at 5 a second.
        for (int i = 0; i < 25 * 60 && _combat.Phase == LootopiaPhase.Running; i++) Step();

        _combat.Phase.Should().Be(LootopiaPhase.Over);
        Pawn(1).Round.Winner.Should().Be(1);
        Pawn(1).Round.Victim.Should().Be(2);
        Pawn(1).Round.Killer.Should().Be(0);
    }

    [Fact]
    public void TheMatchReachesThePlayer()
    {
        LootopiaRound round = new(LootopiaPhase.Over, 7.5f, 1, 4, 9, 4, 2, Watching: 4);
        byte[] bytes = new byte[LootopiaStateCodec.OwnerSize];
        LootopiaStateCodec.WriteOwner(LootopiaMovementState.At(Vector3.Zero), LootopiaVitals.Full, bytes, round);
        LootopiaStateCodec.TryReadRound(bytes, out LootopiaRound read).Should().BeTrue();
        read.Should().Be(round);

        LootopiaMatch match = new GameObject("Player").AddComponent(new LootopiaMatch());
        List<string> feed = [];
        match.Messaged += (_, text) => feed.Add(text);
        match.ServerOwned = true;

        match.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 2, 0, 0, 0, 0), selfId: 4);
        match.ShowRound(new LootopiaRound(LootopiaPhase.Over, 8f, 1, 4, 1, 4, 2), selfId: 4);

        feed.Should().Equal("YOU ELIMINATED PLAYER 2 · 1 LEFT", "VICTORY ROYALE");
    }

    public void Dispose() => _simulation.Dispose();
}
