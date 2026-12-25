using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Navigation;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The playlist, and the island it fills: a mode line, a lobby size, and — offline — that many bots standing on a
/// navigation mesh the island bakes for them.
/// </summary>
public class LootopiaPlaylistsTests : IDisposable
{
    public LootopiaPlaylistsTests() => NavMesh.RemoveAllNavMeshData();

    public void Dispose() => NavMesh.RemoveAllNavMeshData();

    [Fact]
    public void BotCount_IsTheBrowserBuildsLobbySize()
    {
        // matchFlow.ts: solo fills with ten, duos twelve, squads fifteen.
        LootopiaPlaylists.BotCount(LootopiaPlaylist.Solo).Should().Be(10);
        LootopiaPlaylists.BotCount(LootopiaPlaylist.Duos).Should().Be(12);
        LootopiaPlaylists.BotCount(LootopiaPlaylist.Squads).Should().Be(15);
    }

    [Fact]
    public void Label_IsTheModeLineTheHudCarries()
    {
        LootopiaPlaylists.Label(LootopiaPlaylist.Solo).Should().Be("SOLO · ZERO BUILD");
        LootopiaPlaylists.Label(LootopiaPlaylist.Duos).Should().Be("DUOS · ZERO BUILD");
        LootopiaPlaylists.Label(LootopiaPlaylist.Squads).Should().Be("SQUADS · ZERO BUILD");
    }

    [Fact]
    public void AnUnknownPlaylist_ReadsAsSolo()
    {
        // A scene file from a newer build can name a playlist this one does not have; the match it lands in should
        // be a match, not a crash.
        LootopiaPlaylist unknown = (LootopiaPlaylist)99;

        LootopiaPlaylists.BotCount(unknown).Should().Be(10);
        LootopiaPlaylists.Label(unknown).Should().Be("SOLO · ZERO BUILD");
    }

    [Fact]
    public void Online_AsksForTheRoomsPlaylist()
    {
        // The playlist is the room key on the wire: a squads island must ask for the squads room, or the server it
        // joins would be serving somebody else's match.
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder
        {
            Playlist = LootopiaPlaylist.Duos,
            GameServerAddress = "127.0.0.1:9",
        });
        _ = new Scene("Test.scene", [player]);

        builder.Start();

        player.GetComponent<LootopiaOnline>()!.Playlist.Should().Be(LootopiaPlaylist.Duos);
    }

    [Fact]
    public void Builder_WithBots_DropsThemOnTheIslandWiredToThePlayer()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder { Bots = 3 });
        Scene scene = new("Test.scene", [player]);

        builder.Start();

        GameObject[] bots = [.. scene.GameObjects.Where(go => go.Name.StartsWith("BOT ", StringComparison.Ordinal))];
        bots.Should().HaveCount(3);
        LootopiaMatch match = player.GetComponent<LootopiaMatch>()!;

        foreach (GameObject bot in bots)
        {
            bot.GetComponent<NavMeshAgent>().Should().NotBeNull("a bot without legs is scenery");
            bot.GetComponent<AIController>().Should().NotBeNull();
            bot.GetComponent<AIPerception>().Should().NotBeNull();
            bot.GetComponent<LootopiaBotController>()!.PlayerTarget.Should().BeSameAs(player);
            bot.GetComponent<LootopiaBotController>()!.Match.Should().BeSameAs(match);
            bot.GetComponent<LootopiaTargetDummy>()!.HideWhenDowned.Should().BeTrue("a bot that is eliminated stops standing there");
            bot.Transform.WorldPosition.Length().Should().BeLessThan(30f, "the spawn spiral keeps bots inside the storm's first circle");
        }

        // Different seeds, so three bots do not think in lockstep.
        bots.Select(bot => bot.GetComponent<LootopiaBotController>()!.RandomSeed).Should().OnlyHaveUniqueItems();

        NavMesh.ActiveData.Should().NotBeNull("bots path on a baked mesh; without one they stand still");
    }

    [Fact]
    public void Builder_WithNoBots_LeavesTheIslandAlone()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
        Scene scene = new("Test.scene", [player]);

        builder.Start();

        builder.Bots.Should().Be(0, "an island built in a test is an island, not a lobby");
        scene.GameObjects.Should().NotContain(go => go.Name.StartsWith("BOT ", StringComparison.Ordinal));
        scene.GameObjects.Should().NotContain(go => go.Name == "Navigation");
        NavMesh.ActiveData.Should().BeNull("nothing to path on, so nothing baked");
    }

    [Fact]
    public void Hud_CarriesThePlaylistsModeLine()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder { Playlist = LootopiaPlaylist.Duos });
        Scene scene = new("Test.scene", [player]);

        builder.Start();

        GameObject hud = scene.GameObjects.First(go => go.Name == "HUD");
        GameObject mode = FindDescendant(hud, "ModeText")!;
        mode.GetComponent<Text>()!.Content.Should().Be("DUOS · ZERO BUILD");
    }

    [Fact]
    public void ADownedBotLeavesTheWorldAndAPracticeDummyDoesNot()
    {
        LootopiaTargetDummy bot = new() { HideWhenDowned = true, TargetId = "bot-1" };
        GameObject botObject = new("BOT 1");
        botObject.AddComponent(bot);
        bot.Start();
        bot.Target.Health = 0f;
        bot.Update(0f);

        botObject.ActiveSelf.Should().BeFalse("it was somebody, and somebody eliminated is not still standing there");

        LootopiaTargetDummy dummy = new() { TargetId = "dummy-1" };
        GameObject dummyObject = new("Dummy");
        dummyObject.AddComponent(dummy);
        dummy.Start();
        dummy.Target.Health = 0f;
        dummy.Update(0f);

        dummy.Target.Alive.Should().BeFalse();
        dummyObject.ActiveSelf.Should().BeTrue("a practice target stays where it is; hiding it would take the practice away");
    }

    private static GameObject? FindDescendant(GameObject root, string name)
    {
        if (root.Name == name)
        {
            return root;
        }

        foreach (Transform child in root.Transform.Children)
        {
            if (child.GameObject is { } childObject && FindDescendant(childObject, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
