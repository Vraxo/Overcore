using AwesomeAssertions;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The score line: how many players, and how many sides they make. The second number is the one duos and squads needed —
/// "3 LEFT" on a duos island could be three players or two sides and reads as neither.
/// </summary>
public class LootopiaScoreTests
{
    [Theory]
    [InlineData(LootopiaPlaylist.Solo, new[] { 1, 2, 3, 4 }, 4)]
    [InlineData(LootopiaPlaylist.Duos, new[] { 1, 2, 3, 4 }, 2)]
    [InlineData(LootopiaPlaylist.Duos, new[] { 1, 3 }, 2)]
    [InlineData(LootopiaPlaylist.Duos, new[] { 1, 2 }, 1)]
    [InlineData(LootopiaPlaylist.Squads, new[] { 1, 2, 3, 4 }, 1)]
    [InlineData(LootopiaPlaylist.Squads, new[] { 1, 5 }, 2)]
    [InlineData(LootopiaPlaylist.Squads, new int[0], 0)]
    public void SidesLeft_CountsTheSidesStanding(LootopiaPlaylist playlist, int[] aliveIds, int expected)
    {
        // A whole duo standing is one side, not two; ids 5 and 6 open a second squad.
        LootopiaScore.SidesLeft(playlist, aliveIds).Should().Be(expected);
    }

    [Fact]
    public void SidesLeft_DoesNotCareWhatOrderTheIdsArriveIn()
    {
        LootopiaScore.SidesLeft(LootopiaPlaylist.Squads, new[] { 9, 1, 5, 2 }).Should().Be(3);
        LootopiaScore.SidesLeft(LootopiaPlaylist.Squads, new[] { 5, 2, 9, 1 }).Should().Be(3);
    }

    [Fact]
    public void Solo_KeepsTheWordingItAlwaysHad()
    {
        // Nothing about the game should change because a playlist was added to it.
        LootopiaScore.Alive(LootopiaPlaylist.Solo, 10, 10).Should().Be("10 ALIVE");
        LootopiaScore.Left(LootopiaPlaylist.Solo, 4, 4).Should().Be("4 LEFT");
        LootopiaScore.Noun(LootopiaPlaylist.Solo, 4).Should().BeEmpty();
    }

    [Theory]
    [InlineData(LootopiaPlaylist.Duos, 2, "2 DUOS")]
    [InlineData(LootopiaPlaylist.Duos, 1, "1 DUO")]
    [InlineData(LootopiaPlaylist.Squads, 3, "3 SQUADS")]
    [InlineData(LootopiaPlaylist.Squads, 1, "1 SQUAD")]
    public void SidesAreCountedOutLoudAndPluralised(LootopiaPlaylist playlist, int sides, string expected)
    {
        LootopiaScore.Alive(playlist, 6, sides).Should().Be($"6 ALIVE · {expected}");
        LootopiaScore.Left(playlist, 6, sides).Should().Be($"6 LEFT · {expected}");
    }

    [Fact]
    public void AClientThatHasNotCountedSidesFallsBackToPlayers()
    {
        // Zero is "no count", which is what an offline island and an unjoined client both have: an island of bots is
        // solo by construction, and a number nobody counted must not be printed as one.
        LootopiaScore.Left(LootopiaPlaylist.Squads, 5, 0).Should().Be("5 LEFT");
        LootopiaScore.Alive(LootopiaPlaylist.Duos, 5, 0).Should().Be("5 ALIVE");
        LootopiaScore.Left(LootopiaPlaylist.Squads, 5, -1).Should().Be("5 LEFT");
    }
}
