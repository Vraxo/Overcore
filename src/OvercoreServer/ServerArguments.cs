using Overcore.Netcode;
using Overcore.Networking;
using System.Globalization;

namespace OvercoreServer;

internal sealed class ServerArguments
{
    public const string Usage = """
        OvercoreServer [options]

          --project <dir>    Project to serve (default: the bundled Lootopia template)
          --scene <path>     Scene inside the project (default: Scenes/Main.yaml)
          --tick-rate <hz>   Simulation rate (default: 60)
          --bots <n>         Server-side bots that fight (default: 0). They are players like any other, so a
                             client joining sees them as opponents.
          --deathmatch       Endless play with respawning, instead of matches with a winner
          --port <n>         Listen for clients on this UDP port
          --max-players <n>  Players the world holds, bots included (default: 16, at most 100)
          --playlist <p>     The room this server serves: solo, duos or squads (default: solo). Clients that ask
                             for another playlist are turned away — a process holds one world, and the playlist
                             is Lootopia's room.
          --lag <ms>         Add this round trip to every client's connection, for testing
          --loss <percent>   Drop this share of datagrams each way, for testing
          --connect <h:p>    Join a server with --bots scripted clients instead of serving
          --ticks <n>        Stop after n ticks (default: run until Ctrl+C)
          --uncapped         Run ticks back to back instead of in real time
          --record <file>    Write a command log
          --replay <file>    Repeat a command log and check every tick matches
        """;

    public string Project { get; private set; } =
        Path.Combine(AppContext.BaseDirectory, "Resources", "ProjectTemplates", "lootopia");

    public string Scene { get; private set; } = "Scenes/Main.yaml";

    public int TickRate { get; private set; } = 60;

    public int Bots { get; private set; }

    public int Port { get; private set; }

    public int MaxPlayers { get; private set; } = 16;

    /// <summary>The room served, which is Lootopia's playlist — the key a client asks for when it joins.</summary>
    public LootopiaPlaylist Playlist { get; private set; } = LootopiaPlaylist.Solo;

    public string? Connect { get; private set; }

    public int LagMs { get; private set; }

    public int LossPercent { get; private set; }

    public uint Ticks { get; private set; }

    public bool Uncapped { get; private set; }

    public bool Deathmatch { get; private set; }

    public string? Record { get; private set; }

    public string? Replay { get; private set; }

    public static ServerArguments Parse(string[] args)
    {
        ServerArguments parsed = new();
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (name == "--uncapped")
            {
                parsed.Uncapped = true;
                continue;
            }

            if (name == "--deathmatch")
            {
                parsed.Deathmatch = true;
                continue;
            }

            string value = ++i < args.Length
                ? args[i]
                : throw new ArgumentException($"{name} needs a value, or is not an option.");
            switch (name)
            {
                case "--project": parsed.Project = value; break;
                case "--scene": parsed.Scene = value; break;
                case "--tick-rate": parsed.TickRate = (int)Number(name, value, 1, 1000); break;
                case "--bots": parsed.Bots = (int)Number(name, value, 0, 1000); break;
                case "--ticks": parsed.Ticks = (uint)Number(name, value, 0, uint.MaxValue); break;
                case "--port": parsed.Port = (int)Number(name, value, 1, ushort.MaxValue); break;
                case "--max-players":
                    parsed.MaxPlayers = (int)Number(name, value, 1, GameServer.PlayerLimit);
                    break;
                case "--lag": parsed.LagMs = (int)Number(name, value, 0, 2000); break;
                case "--loss": parsed.LossPercent = (int)Number(name, value, 0, 90); break;
                case "--playlist": parsed.Playlist = PlaylistNamed(value); break;
                case "--connect": parsed.Connect = value; break;
                case "--record": parsed.Record = value; break;
                case "--replay": parsed.Replay = value; break;
                default: throw new ArgumentException($"Unknown option {name}.");
            }
        }

        return parsed;
    }

    private static LootopiaPlaylist PlaylistNamed(string value) =>
        Enum.TryParse(value, ignoreCase: true, out LootopiaPlaylist playlist) && Enum.IsDefined(playlist)
            ? playlist
            : throw new ArgumentException("--playlist takes solo, duos or squads.");

    private static long Number(string name, string value, long min, long max) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
        && number >= min && number <= max
            ? number
            : throw new ArgumentException($"{name} takes a whole number from {min} to {max}.");
}
