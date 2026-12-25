using Overcore.Netcode;
using Overcore.Networking;
using System.Diagnostics;
using System.Net;

namespace OvercoreServer;

/// <summary>Real clients over UDP steered by <see cref="ScriptedBot"/>s, to test and load a running server.</summary>
internal static class BotClients
{
    public static int Run(ServerArguments options)
    {
        IPEndPoint server = UdpTransport.Resolve(options.Connect!);
        int count = Math.Max(1, options.Bots);
        List<(GameClient Client, ScriptedBot Bot)> bots = [];
        for (int i = 1; i <= count; i++)
        {
            // The room the server serves is the playlist it was started with, so a load test asks for the same one.
            bots.Add((new GameClient(new UdpTransport()) { Room = (byte)options.Playlist }, new ScriptedBot(i)));
        }

        // A snapshot holds only some of the players, so what each client has heard of adds up over the run.
        Dictionary<GameClient, HashSet<int>> heardOf = [];
        foreach ((GameClient client, _) in bots)
        {
            HashSet<int> ids = heardOf[client] = [];
            client.SnapshotReceived += snapshot => ids.UnionWith(snapshot.Players.Select(p => p.Id));
        }

        Stopwatch elapsed = Stopwatch.StartNew();
        foreach ((GameClient client, _) in bots)
        {
            client.Connect(server, 0);
        }

        uint ticks = options.Ticks == 0 ? uint.MaxValue : options.Ticks;
        FixedTickClock clock = new(options.TickRate);
        double previous = 0;
        for (uint tick = 0; tick < ticks;)
        {
            double now = elapsed.Elapsed.TotalSeconds;
            int due = clock.Advance(now - previous);
            previous = now;
            foreach ((GameClient client, _) in bots)
            {
                client.Poll(now);
            }

            if (bots.All(b => b.Client.State == GameClientState.Disconnected)) break;

            for (; due > 0 && tick < ticks; due--, tick++)
            {
                foreach ((GameClient client, ScriptedBot bot) in bots)
                {
                    client.Send(bot.Next());
                }
            }

            Thread.Sleep(1);
        }

        // How many made it in, what they can see, and whether the server acted on what they sent.
        int joined = bots.Count(b => b.Client.State == GameClientState.Joined);
        int seen = heardOf.Values.Min(ids => ids.Count);
        int moved = bots.Count(b => HasMoved(b.Client));
        uint acked = bots.Min(b => b.Client.Snapshot?.LastCommandTick ?? 0);
        Console.WriteLine($"clients {joined}/{count} joined, each heard of at least {seen} players, {moved} moved, " +
            $"server reached command {acked}");

        foreach ((GameClient client, _) in bots)
        {
            client.Dispose();
        }

        // One snapshot holds about 70, so in a bigger crowd nobody need hear of everyone.
        return joined == count && seen >= Math.Min(count, 60) && moved > 0 ? 0 : 1;
    }

    private static bool HasMoved(GameClient client) =>
        client.Snapshot?.Players.Any(p => p.Id == client.PlayerId
            && LootopiaStateCodec.TryRead(p.State.Span, out LootopiaMovementState state, out _)
            && System.Numerics.Vector3.Distance(state.Position, client.Spawn) > 1f) == true;
}
