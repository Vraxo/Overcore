namespace Overcore.Networking;

/// <summary>
/// Who is on whose side: the playlist's team size and the team a player id falls into.
/// </summary>
/// <remarks>
/// <para>
/// Lootopia's playlists are solo (a team of one), duos (two) and squads (four), and the grouping is arithmetic on the
/// player id: player 1 and 2 are team 0, 3 and 4 are team 1, and so on. Nothing is stored, so the server, every client
/// and a replay all agree on who is with whom without a byte on the wire — and a team whose player leaves does not
/// shift everybody else.
/// </para>
/// <para>
/// The id arithmetic also means a solo match needs no special case: with a team of one, the only player on your side
/// is you. The cost is that teams are as balanced as the server lets them be — it fills the room in id order, so the
/// last team can be a player short.
/// </para>
/// </remarks>
public static class LootopiaTeams
{
    /// <summary>How many players a team holds: 1 in solo, 2 in duos, 4 in squads.</summary>
    /// <param name="playlist">The match's playlist.</param>
    public static int Size(LootopiaPlaylist playlist) => playlist switch
    {
        LootopiaPlaylist.Duos => 2,
        LootopiaPlaylist.Squads => 4,
        _ => 1,
    };

    /// <summary>The team a player is on, counted from zero. Unknown playlists are solo, as everywhere else.</summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="playerId">The server's id for the player; ids start at one.</param>
    public static int Of(LootopiaPlaylist playlist, int playerId) =>
        (Math.Max(playerId, 1) - 1) / Size(playlist);

    /// <summary>Whether two players are on the same side. You are always with yourself.</summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="first">One player id.</param>
    /// <param name="second">The other.</param>
    public static bool Together(LootopiaPlaylist playlist, int first, int second) =>
        Of(playlist, first) == Of(playlist, second);

    /// <summary>How many sides the given players make up.</summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="playerIds">The players in the world.</param>
    public static int Sides(LootopiaPlaylist playlist, IEnumerable<int> playerIds) =>
        playerIds.Select(id => Of(playlist, id)).Distinct().Count();
}
