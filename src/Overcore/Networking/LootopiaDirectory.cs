namespace Overcore.Networking;

/// <summary>
/// Where a build finds its servers: which playlist lives at which address, so a client joins the room it asked for
/// instead of being told one address and hoping it is the right room.
/// </summary>
/// <remarks>
/// <para>
/// A server process holds one room (see <see cref="Overcore.Netcode.GameServerOptions.Room"/>), so a deployment runs one
/// server per playlist and has to tell clients where each one is. This is that list, in the shape a launcher hands over
/// — command line, environment variable or a file it read itself:
/// <c>solo=127.0.0.1:7777, duos=127.0.0.1:7778, squads=127.0.0.1:7779</c>.
/// </para>
/// <para>
/// Entries are separated by commas, semicolons or line breaks; the playlist's name is matched without regard to case;
/// and anything this build cannot make sense of is skipped rather than fatal, because a directory may be newer than the
/// build reading it. The first entry for a playlist wins.
/// </para>
/// </remarks>
public static class LootopiaDirectory
{
    /// <summary>The environment variable a build reads a directory from when nothing else says where to join.</summary>
    public const string Variable = "OVERCORE_SERVERS";

    /// <summary>The environment variable naming one server, which wins over the directory.</summary>
    public const string ServerVariable = "OVERCORE_SERVER";

    private static readonly char[] Separators = [',', ';', '\n', '\r'];

    /// <summary>Reads a directory into the address of each playlist it names.</summary>
    /// <param name="directory">The text, or null for an empty directory.</param>
    public static IReadOnlyDictionary<LootopiaPlaylist, string> Parse(string? directory)
    {
        Dictionary<LootopiaPlaylist, string> rooms = [];

        if (string.IsNullOrWhiteSpace(directory))
        {
            return rooms;
        }

        foreach (string entry in directory.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = entry.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || equals == entry.Length - 1)
            {
                continue;
            }

            string name = entry[..equals].Trim();
            string address = entry[(equals + 1)..].Trim();
            if (address.Length == 0 || !TryPlaylist(name, out LootopiaPlaylist playlist))
            {
                continue;
            }

            // First one wins: an appended duplicate is a mistake, not an override.
            rooms.TryAdd(playlist, address);
        }

        return rooms;
    }

    /// <summary>The address to join, or null when there is none.</summary>
    /// <param name="explicitAddress">
    /// A server named for this session — the Island Builder's <c>GameServerAddress</c> or <c>OVERCORE_SERVER</c>. It
    /// wins over the directory, because somebody typing an address means it.
    /// </param>
    /// <param name="directory">The directory text, or null.</param>
    /// <param name="playlist">The playlist being joined.</param>
    public static string? Resolve(string? explicitAddress, string? directory, LootopiaPlaylist playlist)
    {
        if (!string.IsNullOrWhiteSpace(explicitAddress))
        {
            return explicitAddress.Trim();
        }

        return Parse(directory).TryGetValue(playlist, out string? address) ? address : null;
    }

    private static bool TryPlaylist(string name, out LootopiaPlaylist playlist) =>
        Enum.TryParse(name, ignoreCase: true, out playlist) && Enum.IsDefined(playlist);
}
