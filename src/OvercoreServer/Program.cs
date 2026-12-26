using System.Diagnostics;
using System.Numerics;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using OvercoreServer;

if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(ServerArguments.Usage);
    return 0;
}

try
{
    ServerArguments parsed = ServerArguments.Parse(args);
    return parsed.Connect is null ? Run(parsed) : BotClients.Run(parsed);
}
catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
    or IOException or InvalidDataException or System.Net.Sockets.SocketException)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}

static int Run(ServerArguments options)
{
    using ServerSimulation simulation = new(new ServerSimulationOptions
    {
        ProjectDirectory = options.Project,
        ScenePath = options.Scene,
        TickRate = options.TickRate,
        // The playlist decides the sides as well as the room: duos put two players together, squads four.
        Rules = new LootopiaCombat { Rounds = !options.Deathmatch, Playlist = options.Playlist },
        CreatePlayer = id =>
        {
            GameObject player = new($"Player {id}");
            player.AddComponent(new LootopiaPawn());
            return player;
        },
    });

    if (options.Replay is { } replay)
    {
        using CommandLogReader reader = new(File.OpenRead(replay));
        uint? divergence = simulation.Replay(reader);
        Console.WriteLine(divergence is null
            ? $"Replay matched all {simulation.Tick} ticks. State {simulation.HashState():X16}."
            : $"Replay diverged at tick {divergence}.");
        return divergence is null ? 0 : 1;
    }

    using CommandLogWriter? log = options.Record is { } record
        ? new CommandLogWriter(File.Create(record), options.TickRate)
        : null;
    simulation.Log = log;

    // Server-side bots: they look at the players the simulation holds and submit the commands a client would, so the
    // same rules judge them. On a playlist with sides they will not shoot their team-mates, and a lone client joining
    // finds a match already under way rather than an empty island.
    List<(int Id, LootopiaServerBot Bot)> bots = [];
    for (int id = 1; id <= options.Bots; id++)
    {
        simulation.AddPlayer(id, LootopiaSpawns.At(id - 1));
        bots.Add((id, new LootopiaServerBot(id, options.Playlist)));
    }

    List<LootopiaBotSighting> sightings = [];

    // The playlist is the room: clients ask for the one their island was built with, and this process serves one.
    WarnIfSceneServesAnotherPlaylist(simulation, options);

    using GameServer? server = options.Port == 0
        ? null
        : new GameServer(simulation, Transport(options), new GameServerOptions
        {
            MaxPlayers = options.MaxPlayers,
            Spawn = id => LootopiaSpawns.At(id - 1),
            Room = (byte)options.Playlist,
        });
    if (server is not null && options.Uncapped)
    {
        throw new ArgumentException("--uncapped cannot serve clients, who run in real time.");
    }

    bool stop = false;
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        Volatile.Write(ref stop, true);
    };

    Console.WriteLine($"Simulating {options.Scene} at {options.TickRate} Hz with {bots.Count} bot(s). " +
        (server is null
            ? "Not listening."
            : $"Listening on UDP port {options.Port} for {LootopiaPlaylists.Name(options.Playlist)} clients."));

    FixedTickClock clock = new(options.TickRate);
    Stopwatch elapsed = Stopwatch.StartNew();
    double previous = 0;
    TickTimes times = new();
    uint reportEvery = (uint)options.TickRate * 5;

    while (!Volatile.Read(ref stop) && (options.Ticks == 0 || simulation.Tick < options.Ticks))
    {
        int due = 1;
        if (!options.Uncapped)
        {
            double now = elapsed.Elapsed.TotalSeconds;
            due = clock.Advance(now - previous);
            previous = now;
            if (due == 0)
            {
                Thread.Sleep(1);
                continue;
            }
        }

        for (; due > 0 && (options.Ticks == 0 || simulation.Tick < options.Ticks); due--)
        {
            // Everybody, once for the tick; each bot skips itself and its own side.
            sightings.Clear();
            foreach (int other in simulation.PlayerIds)
            {
                LootopiaMovementState state = ((LootopiaPawn)simulation.GetPawn(other)).State;
                sightings.Add(new LootopiaBotSighting(other, state.Position, !state.Dead));
            }

            foreach ((int id, LootopiaServerBot bot) in bots)
            {
                simulation.Submit(id, bot.Next(((LootopiaPawn)simulation.GetPawn(id)).State, sightings));
            }

            server?.Receive(elapsed.Elapsed.TotalSeconds);
            times.Begin();
            if (server is null)
            {
                simulation.Step();
            }
            else
            {
                server.Step();
            }

            times.End(simulation.Tick);

            if (simulation.Tick % reportEvery == 0)
            {
                Report();
            }
        }
    }

    Report();
    return 0;

    void Report() => Console.WriteLine(
        $"tick {simulation.Tick}  players {simulation.PlayerIds.Count}  clients {server?.ClientCount ?? 0}  " +
        $"{times}  " +
        $"dropped {clock.DroppedTicks}  state {simulation.HashState():X16}" +
        (server is { SnapshotsSent: > 0 }
            ? $"  snapshot avg {server.SnapshotBytesSent / server.SnapshotsSent} bytes"
            : string.Empty));
}

static IDatagramTransport Transport(ServerArguments options)
{
    UdpTransport socket = new(options.Port);
    return options.LagMs == 0 && options.LossPercent == 0
        ? socket
        : new LaggedTransport(socket, TimeSpan.FromMilliseconds(options.LagMs), options.LossPercent / 100.0);
}

/// <summary>
/// Says so when the scene's own playlist disagrees with the room being served. The room decides who is let in; the
/// island's playlist decides its mode line and its bot count — and they are two different properties, so a scene and
/// a command line can be wrong about each other without anything failing.
/// </summary>
static void WarnIfSceneServesAnotherPlaylist(ServerSimulation simulation, ServerArguments options)
{
    LootopiaIslandBuilder? island = simulation.Scene.GameObjects
        .Select(gameObject => gameObject.GetComponent<LootopiaIslandBuilder>())
        .FirstOrDefault(builder => builder is not null);

    if (island is null || island.Playlist == options.Playlist)
    {
        return;
    }

    Console.WriteLine(
        $"Warning: {options.Scene} is a {LootopiaPlaylists.Name(island.Playlist)} match, but this server serves the " +
        $"{LootopiaPlaylists.Name(options.Playlist)} playlist. Clients asking for " +
        $"{LootopiaPlaylists.Name(options.Playlist)} get that island all the same.");
}
