namespace Overcore.Networking;

/// <summary>
/// Which lobby a match is: Lootopia's playlist, chosen in its match picker before the island loads.
/// </summary>
/// <remarks>
/// The name promises more than the browser build delivers, and the browser build is what is being copied: a playlist
/// sizes the lobby and labels the mode — solo fills it with ten bots, duos twelve, squads fifteen — and online it is
/// the room, because people who chose the same playlist share a match. That is all it is there. The sides this build
/// adds on top are <see cref="LootopiaTeams"/>'s arrangement of the players in that room, not a Lootopia rule, and
/// offline there are no sides at all: a duo is a twelve-player lobby, not two players who cannot shoot each other.
/// </remarks>
public enum LootopiaPlaylist
{
    /// <summary>Ten in the lobby.</summary>
    Solo,

    /// <summary>Twelve in the lobby.</summary>
    Duos,

    /// <summary>Fifteen in the lobby.</summary>
    Squads,
}

/// <summary>What each playlist means: its label, and how many bots fill it when nobody else is playing.</summary>
/// <remarks>
/// The numbers are <c>matchFlow.ts</c>'s <c>getBotCount</c> — the same table that sizes the online room, which is why
/// they read high for a solo game. Ten bots is what the browser build drops on its island in solo; this is that.
/// </remarks>
public static class LootopiaPlaylists
{
    /// <summary>How many bots fill the lobby on this playlist.</summary>
    /// <param name="playlist">The playlist.</param>
    public static int BotCount(LootopiaPlaylist playlist) => playlist switch
    {
        LootopiaPlaylist.Duos => 12,
        LootopiaPlaylist.Squads => 15,
        _ => 10,
    };

    /// <summary>The playlist's name, as the picker and the HUD show it.</summary>
    /// <param name="playlist">The playlist.</param>
    public static string Name(LootopiaPlaylist playlist) => playlist switch
    {
        LootopiaPlaylist.Duos => "DUOS",
        LootopiaPlaylist.Squads => "SQUADS",
        _ => "SOLO",
    };

    /// <summary>The mode line the HUD carries — <c>"DUOS · ZERO BUILD"</c>, as <c>matchFlow.ts</c> sets it.</summary>
    /// <param name="playlist">The playlist.</param>
    public static string Label(LootopiaPlaylist playlist) => $"{Name(playlist)} · ZERO BUILD";
}
