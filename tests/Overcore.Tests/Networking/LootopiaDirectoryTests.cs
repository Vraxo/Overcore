using AwesomeAssertions;
using Overcore.Core;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The directory that says which playlist lives at which address: one room per server process means somebody has to
/// know where each room is, and this is the shape that knowledge takes.
/// </summary>
public class LootopiaDirectoryTests
{
    [Fact]
    public void Parse_ReadsAPlaylistPerServer()
    {
        IReadOnlyDictionary<LootopiaPlaylist, string> rooms =
            LootopiaDirectory.Parse("solo=127.0.0.1:7777, duos=127.0.0.1:7778, squads=10.0.0.4:7779");

        rooms.Should().HaveCount(3);
        rooms[LootopiaPlaylist.Solo].Should().Be("127.0.0.1:7777");
        rooms[LootopiaPlaylist.Duos].Should().Be("127.0.0.1:7778");
        rooms[LootopiaPlaylist.Squads].Should().Be("10.0.0.4:7779");
    }

    [Fact]
    public void Parse_TakesAnySeparatorAndAnySpacing()
    {
        // A launcher writing this by hand, a file with a line per room, and an environment variable on one line all
        // have to work.
        IReadOnlyDictionary<LootopiaPlaylist, string> rooms =
            LootopiaDirectory.Parse("solo = a:1\n  squads=b:2 ;duos\t=\tc:3,,");

        rooms[LootopiaPlaylist.Solo].Should().Be("a:1");
        rooms[LootopiaPlaylist.Squads].Should().Be("b:2");
        rooms[LootopiaPlaylist.Duos].Should().Be("c:3");
    }

    [Fact]
    public void Parse_MatchesTheNameWithoutRegardToCase()
    {
        LootopiaDirectory.Parse("SQUADS=a:1")[LootopiaPlaylist.Squads].Should().Be("a:1");
        LootopiaDirectory.Parse("Duos=a:1")[LootopiaPlaylist.Duos].Should().Be("a:1");
    }

    [Fact]
    public void Parse_SkipsWhatItDoesNotUnderstand()
    {
        // A directory can be newer than the build reading it, so an unknown room is skipped, not a failure.
        IReadOnlyDictionary<LootopiaPlaylist, string> rooms =
            LootopiaDirectory.Parse("weekly=a:1, solo=, =b:2, duel=, solo=c:3");

        rooms.Should().ContainSingle();
        rooms[LootopiaPlaylist.Solo].Should().Be("c:3", "the empty entry was skipped, not the playlist");
    }

    [Fact]
    public void Parse_SaysNothingForAnEmptyDirectory()
    {
        LootopiaDirectory.Parse(null).Should().BeEmpty();
        LootopiaDirectory.Parse("   ").Should().BeEmpty();
    }

    [Fact]
    public void Resolve_KeepsTheFirstEntryForAPlaylist()
    {
        // Appending to a directory should not silently redirect a room.
        LootopiaDirectory.Parse("solo=a:1, solo=b:2")[LootopiaPlaylist.Solo].Should().Be("a:1");
    }

    [Fact]
    public void Resolve_LetsANamedServerWinOverTheDirectory()
    {
        LootopiaDirectory.Resolve(" typed:9 ", "solo=a:1", LootopiaPlaylist.Solo).Should().Be("typed:9");
        LootopiaDirectory.Resolve(null, "solo=a:1", LootopiaPlaylist.Solo).Should().Be("a:1");
    }

    [Fact]
    public void Resolve_FindsThePlaylistAndNothingElse()
    {
        LootopiaDirectory.Resolve(null, "duos=127.0.0.1:7778", LootopiaPlaylist.Duos).Should().Be("127.0.0.1:7778");
        // No entry is "stay offline", not "join whatever is there": the wrong room is worse than none.
        LootopiaDirectory.Resolve(null, "duos=127.0.0.1:7778", LootopiaPlaylist.Squads).Should().BeNull();
        LootopiaDirectory.Resolve(string.Empty, null, LootopiaPlaylist.Solo).Should().BeNull();
    }

    [Fact]
    public void TheIslandJoinsTheRoomItsPlaylistIsIn()
    {
        string? before = Environment.GetEnvironmentVariable(LootopiaDirectory.Variable);
        try
        {
            Environment.SetEnvironmentVariable(
                LootopiaDirectory.Variable, "solo=127.0.0.1:7001, squads=127.0.0.1:7002");

            GameObject player = new("Player");
            LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder
            {
                Playlist = LootopiaPlaylist.Squads,
            });
            _ = new Scene("Test.scene", [player]);

            builder.Start();

            player.GetComponent<LootopiaOnline>()!.Address.Should().Be("127.0.0.1:7002");
            player.GetComponent<LootopiaOnline>()!.Playlist.Should().Be(LootopiaPlaylist.Squads);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LootopiaDirectory.Variable, before);
        }
    }

    [Fact]
    public void WithNoRoomForItsPlaylistTheIslandStaysOffline()
    {
        string? before = Environment.GetEnvironmentVariable(LootopiaDirectory.Variable);
        try
        {
            Environment.SetEnvironmentVariable(LootopiaDirectory.Variable, "duos=127.0.0.1:7002");

            GameObject player = new("Player");
            LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder
            {
                Playlist = LootopiaPlaylist.Solo,
            });
            _ = new Scene("Test.scene", [player]);

            builder.Start();

            player.GetComponent<LootopiaOnline>().Should().BeNull("there is no solo room to join");
        }
        finally
        {
            Environment.SetEnvironmentVariable(LootopiaDirectory.Variable, before);
        }
    }
}
