using System.Globalization;

namespace Overcore.Networking;

/// <summary>
/// How a match is counted out loud: players alive, and — on a playlist with sides — how many sides those players make.
/// </summary>
/// <remarks>
/// <para>
/// The browser build counts heads, because in solo a head is a side. Duos and squads were added here and the counting
/// was not: "3 LEFT" in duos could be three players on one side or a player and a pair, which are completely different
/// situations. A side is arithmetic on the id (<see cref="LootopiaTeams"/>), so this needs nothing from the server — the
/// client already knows who is in the match and who is down, and counting separately on each client cannot disagree
/// with counting on the server because it is the same sum.
/// </para>
/// <para>
/// Solo keeps the old wording exactly. A number that changed because a playlist was added would be a change to the game
/// nobody asked for.
/// </para>
/// </remarks>
public static class LootopiaScore
{
    /// <summary>How many sides still have somebody standing.</summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="aliveIds">The ids of the players still standing, in any order.</param>
    /// <remarks>
    /// In solo this is the number of players: every player is a side of one. A dead player's id in the list is a caller
    /// bug, not something this can detect, so the caller passes who is standing.
    /// </remarks>
    public static int SidesLeft(LootopiaPlaylist playlist, IEnumerable<int> aliveIds) =>
        aliveIds.Select(id => LootopiaTeams.Of(playlist, id)).Distinct().Count();

    /// <summary>What a side is called in the score line, pluralised for the count.</summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="count">How many sides the line is about.</param>
    /// <returns><c>"SQUADS"</c>, <c>"SQUAD"</c>, <c>"DUOS"</c>, <c>"DUO"</c>, or an empty string in solo.</returns>
    public static string Noun(LootopiaPlaylist playlist, int count)
    {
        string singular = playlist switch
        {
            LootopiaPlaylist.Duos => "DUO",
            LootopiaPlaylist.Squads => "SQUAD",
            _ => string.Empty,
        };

        if (singular.Length == 0)
        {
            // Solo has no side to name; the plural of nothing is not "S".
            return string.Empty;
        }

        return count == 1 ? singular : singular + "S";
    }

    /// <summary>
    /// The count that opens a match: <c>"10 ALIVE"</c> in solo, <c>"10 ALIVE · 5 DUOS"</c> when sides are a thing.
    /// </summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="players">Players still standing.</param>
    /// <param name="sides">Sides still standing; ignored in solo, and for a playlist without sides.</param>
    public static string Alive(LootopiaPlaylist playlist, int players, int sides) =>
        Detail(players.ToString(CultureInfo.InvariantCulture) + " ALIVE", playlist, sides);

    /// <summary>
    /// The count that follows an elimination: <c>"4 LEFT"</c> in solo, <c>"4 LEFT · 2 SQUADS"</c> when sides are a thing.
    /// </summary>
    /// <param name="playlist">The match's playlist.</param>
    /// <param name="players">Players still standing.</param>
    /// <param name="sides">Sides still standing; ignored in solo, and for a playlist without sides.</param>
    public static string Left(LootopiaPlaylist playlist, int players, int sides) =>
        Detail(players.ToString(CultureInfo.InvariantCulture) + " LEFT", playlist, sides);

    private static string Detail(string count, LootopiaPlaylist playlist, int sides)
    {
        if (playlist == LootopiaPlaylist.Solo || sides <= 0)
        {
            return count;
        }

        return $"{count} · {sides.ToString(CultureInfo.InvariantCulture)} {Noun(playlist, sides)}";
    }
}
