using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Netcode;

/// <summary>
/// Sides — duos and squads as the server plays them: players 1 and 2 together, 3 and 4 together, and a match that is
/// won by a side rather than by a player.
/// </summary>
public sealed class TeamTests : IDisposable
{
    private const int Countdown = 30;

    private readonly List<ServerSimulation> _simulations = [];
    private LootopiaCombat? _combat;
    private ServerSimulation? _simulation;
    private uint _sequence;

    private LootopiaPawn Pawn(int id) => (LootopiaPawn)_simulation!.GetPawn(id);

    /// <summary>
    /// A world on <paramref name="playlist"/> whose players start <paramref name="starts"/> metres apart, player 1
    /// facing +Z (yaw 0) six rifle hits from the player in front of it.
    /// </summary>
    private void World(LootopiaPlaylist playlist = LootopiaPlaylist.Duos)
    {
        _combat = new LootopiaCombat
        {
            Rounds = true,
            Playlist = playlist,
            CountdownTicks = Countdown,
            ResultTicks = 30,
            Spawns = index => StartFor(index),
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
        _simulations.Add(_simulation);
    }

    // Player 1 faces +Z, and its team-mate in duos — player 2 — stands in that line, six metres out. The other side
    // is off to either hand, out of the shot.
    private static Vector3 StartFor(int index) => index switch
    {
        0 => new Vector3(0f, 0f, -2f),
        1 => new Vector3(0f, 0f, 4f),
        2 => new Vector3(30f, 0f, 0f),
        _ => new Vector3(-30f, 0f, 0f),
    };

    /// <summary>One tick, with player 1 holding <paramref name="buttons"/> and the rest still.</summary>
    private void Step(PlayerButtons buttons = PlayerButtons.None)
    {
        _sequence++;
        foreach (int id in _simulation!.PlayerIds)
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
        for (int id = 1; id <= players; id++) _simulation!.AddPlayer(id, StartFor(id - 1));
        Run(Countdown + 5);
        _combat!.Phase.Should().Be(LootopiaPhase.Running);
    }

    [Fact]
    public void Sides_AreSizedByThePlaylist()
    {
        LootopiaTeams.Size(LootopiaPlaylist.Solo).Should().Be(1);
        LootopiaTeams.Size(LootopiaPlaylist.Duos).Should().Be(2);
        LootopiaTeams.Size(LootopiaPlaylist.Squads).Should().Be(4);

        // Ids start at one, and a solo match is a team of one — every player for themselves, with no special case.
        LootopiaTeams.Of(LootopiaPlaylist.Duos, 1).Should().Be(0);
        LootopiaTeams.Of(LootopiaPlaylist.Duos, 2).Should().Be(0);
        LootopiaTeams.Of(LootopiaPlaylist.Duos, 3).Should().Be(1);
        LootopiaTeams.Of(LootopiaPlaylist.Squads, 5).Should().Be(1);
        LootopiaTeams.Of(LootopiaPlaylist.Solo, 5).Should().Be(4);

        LootopiaTeams.Together(LootopiaPlaylist.Duos, 1, 2).Should().BeTrue();
        LootopiaTeams.Together(LootopiaPlaylist.Duos, 1, 3).Should().BeFalse();
        LootopiaTeams.Together(LootopiaPlaylist.Solo, 1, 2).Should().BeFalse();
        LootopiaTeams.Sides(LootopiaPlaylist.Duos, new[] { 1, 2, 3, 4 }).Should().Be(2);
        LootopiaTeams.Sides(LootopiaPlaylist.Solo, new[] { 1, 2, 3, 4 }).Should().Be(4);
    }

    [Fact]
    public void APlaylistWithOneSideIsNotAMatch()
    {
        World(LootopiaPlaylist.Duos);

        // Two players who are team-mates are one side, and one side is no match at all.
        _simulation!.AddPlayer(1, StartFor(0));
        _simulation.AddPlayer(2, StartFor(1));
        Run(Countdown * 2);

        _combat!.Phase.Should().Be(LootopiaPhase.Waiting);

        _simulation.AddPlayer(3, StartFor(2));
        Step();
        _combat.Phase.Should().Be(LootopiaPhase.Countdown);
    }

    [Fact]
    public void TeamMatesCannotShootEachOther()
    {
        World(LootopiaPlaylist.Duos);
        StartMatch(4);

        // Player 1 is two metres from player 2 with a rifle and a clear line; they are on the same side.
        Run(60, PlayerButtons.Fire);

        Pawn(2).Vitals.Health.Should().Be(100, "a team-mate is not a target");
        Pawn(2).State.Dead.Should().BeFalse();
        Pawn(1).Vitals.Hits.Should().Be(0);
        _combat!.Phase.Should().Be(LootopiaPhase.Running);
    }

    [Fact]
    public void AMatchIsNotOverWhileASideHasSomebodyStanding()
    {
        World(LootopiaPlaylist.Duos);
        StartMatch(4);

        // Player 3 is team 1's first player, and 4 is its second.
        LootopiaTeams.Together(LootopiaPlaylist.Duos, 3, 4).Should().BeTrue();

        Pawn(3).Eliminate();
        Step();

        _combat!.Phase.Should().Be(LootopiaPhase.Running, "team 1 is still in it through player 4");
        Pawn(3).State.Dead.Should().BeTrue();

        Pawn(4).Eliminate();
        Step();

        _combat.Phase.Should().Be(LootopiaPhase.Over);
        // The winner is a player on the side that is left, named as the lowest of those still standing.
        Pawn(1).Round.Winner.Should().Be(1);
    }

    [Fact]
    public void SoloStillEndsWhenOnePlayerIsLeft()
    {
        World(LootopiaPlaylist.Solo);
        StartMatch(3);

        Pawn(2).Eliminate();
        Step();
        _combat!.Phase.Should().Be(LootopiaPhase.Running);

        Pawn(3).Eliminate();
        Step();

        _combat.Phase.Should().Be(LootopiaPhase.Over, "in solo a team of one is a side of one");
        Pawn(1).Round.Winner.Should().Be(1);
    }

    [Fact]
    public void ASideWinsTogetherInTheFeed()
    {
        List<string> feed = FeedFor(LootopiaPlaylist.Duos, out LootopiaMatch mate);
        mate.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 2);
        mate.ShowRound(new LootopiaRound(LootopiaPhase.Over, 8f, 2, 1, 0, 0, 0), selfId: 2);
        feed.Should().Contain("VICTORY ROYALE", "player 1 is player 2's team-mate, so their win is yours");

        List<string> enemy = FeedFor(LootopiaPlaylist.Duos, out LootopiaMatch other);
        other.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 2);
        other.ShowRound(new LootopiaRound(LootopiaPhase.Over, 8f, 1, 3, 0, 0, 0), selfId: 2);
        enemy.Should().Contain("PLAYER 3 WINS", "player 3 is on the other side");

        List<string> nobody = FeedFor(LootopiaPlaylist.Solo, out LootopiaMatch solo);
        solo.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 2);
        solo.ShowRound(new LootopiaRound(LootopiaPhase.Over, 8f, 0, 0, 0, 0, 0), selfId: 2);
        nobody.Should().Contain("NOBODY SURVIVED", "winner 0 is nobody, not the first team");
    }

    [Fact]
    public void ATeamMatesEliminationSaysSo()
    {
        List<string> feed = FeedFor(LootopiaPlaylist.Duos, out LootopiaMatch duo);
        duo.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 1);
        duo.ShowRound(new LootopiaRound(LootopiaPhase.Running, 2f, 3, 0, 1, 3, 2), selfId: 1);

        feed.Should().Contain("PLAYER 3 ELIMINATED TEAM-MATE 2 · 3 LEFT");

        List<string> freeForAll = FeedFor(LootopiaPlaylist.Solo, out LootopiaMatch solo);
        solo.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 1);
        solo.ShowRound(new LootopiaRound(LootopiaPhase.Running, 2f, 3, 0, 1, 3, 2), selfId: 1);

        freeForAll.Should().Contain("PLAYER 3 ELIMINATED PLAYER 2 · 3 LEFT", "in solo player 2 is a stranger");
    }

    [Fact]
    public void TheEliminatedWatchTheirTeamMate()
    {
        World(LootopiaPlaylist.Duos);
        StartMatch(4);

        // The storm takes player 3, whose duo partner is 4. The body worth watching is the one still playing for the
        // same side — not whoever the killer chain happens to lead to.
        Pawn(3).Eliminate();
        Step();

        Pawn(3).Round.Watching.Should().Be(4);
        _combat!.ViewOf(3).Should().Be(4);
    }

    [Fact]
    public void WithTheSideGoneTheChainTakesOver()
    {
        World(LootopiaPlaylist.Duos);
        StartMatch(4);

        Pawn(3).Eliminate();
        Step();
        Pawn(4).Eliminate();
        Step();

        // Players 3 and 4 were one side and both are down, so there is no team-mate left to watch: the fallback picks
        // the lowest surviving id, exactly as it did before sides could be watched.
        Pawn(4).Round.Watching.Should().Be(1);
        _combat!.ViewOf(4).Should().Be(1);
    }

    [Fact]
    public void TheEliminationLineCountsSidesWhenThereAreAny()
    {
        List<string> duos = FeedFor(LootopiaPlaylist.Duos, out LootopiaMatch match);
        match.SidesAlive = 2;
        match.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 1);
        match.ShowRound(new LootopiaRound(LootopiaPhase.Running, 2f, 3, 0, 1, 3, 2), selfId: 1);

        duos.Should().Contain("PLAYER 3 ELIMINATED TEAM-MATE 2 · 3 LEFT · 2 DUOS");

        // One side left reads as a singular, and the line we did the killing on says so.
        match.SidesAlive = 1;
        match.ShowRound(new LootopiaRound(LootopiaPhase.Running, 3f, 2, 0, 2, 1, 5), selfId: 1);
        duos.Should().Contain("YOU ELIMINATED PLAYER 5 · 2 LEFT · 1 DUO");

        List<string> solo = FeedFor(LootopiaPlaylist.Solo, out LootopiaMatch freeForAll);
        freeForAll.SidesAlive = 0;
        freeForAll.ShowRound(new LootopiaRound(LootopiaPhase.Running, 1f, 4, 0, 0, 0, 0), selfId: 1);
        freeForAll.ShowRound(new LootopiaRound(LootopiaPhase.Running, 2f, 3, 0, 1, 3, 2), selfId: 1);

        solo.Should().Contain("PLAYER 3 ELIMINATED PLAYER 2 · 3 LEFT");
    }

    [Fact]
    public void TheOpeningLineCountsSidesWhenThereAreAny()
    {
        List<string> squads = FeedFor(LootopiaPlaylist.Squads, out LootopiaMatch match);
        match.SidesAlive = 3;
        match.ShowRound(new LootopiaRound(LootopiaPhase.Countdown, 1f, 12, 0, 0, 0, 0), selfId: 1);
        match.ShowRound(new LootopiaRound(LootopiaPhase.Running, 0f, 12, 0, 0, 0, 0), selfId: 1);

        squads.Should().Contain("MATCH STARTED · 12 ALIVE · 3 SQUADS");
    }

    private static List<string> FeedFor(LootopiaPlaylist playlist, out LootopiaMatch match)
    {
        List<string> feed = [];
        match = new GameObject("Player").AddComponent(new LootopiaMatch());
        match.Playlist = playlist;
        match.Messaged += (_, text) => feed.Add(text);
        match.ServerOwned = true;

        return feed;
    }

    public void Dispose()
    {
        foreach (ServerSimulation simulation in _simulations)
        {
            simulation.Dispose();
        }
    }
}
