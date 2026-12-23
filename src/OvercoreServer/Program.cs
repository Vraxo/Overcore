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
        Rules = new LootopiaCombat(),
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

    List<(int Id, ScriptedBot Bot)> bots = [];
    for (int id = 1; id <= options.Bots; id++)
    {
        float angle = id * MathF.Tau / options.Bots;
        simulation.AddPlayer(id, new Vector3(MathF.Sin(angle) * 5f, 0f, MathF.Cos(angle) * 5f));
        bots.Add((id, new ScriptedBot(id)));
    }

    using GameServer? server = options.Port == 0
        ? null
        : new GameServer(simulation, Transport(options),
            new GameServerOptions { MaxPlayers = options.MaxPlayers });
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
        (server is null ? "Not listening." : $"Listening on UDP port {options.Port}."));

    FixedTickClock clock = new(options.TickRate);
    Stopwatch elapsed = Stopwatch.StartNew();
    double previous = 0;
    double worstMs = 0;
    double totalMs = 0;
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
            foreach ((int id, ScriptedBot bot) in bots)
            {
                simulation.Submit(id, bot.Next());
            }

            server?.Receive(elapsed.Elapsed.TotalSeconds);
            long started = Stopwatch.GetTimestamp();
            if (server is null)
            {
                simulation.Step();
            }
            else
            {
                server.Step();
            }

            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            totalMs += ms;
            worstMs = Math.Max(worstMs, ms);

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
        $"tick time avg {totalMs / Math.Max(1u, simulation.Tick):F3} ms, worst {worstMs:F3} ms  " +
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
