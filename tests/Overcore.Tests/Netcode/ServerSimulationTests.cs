using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Netcode;

/// <summary>The bundled Lootopia template, loaded and ticked as a dedicated server does it.</summary>
public class ServerSimulationTests
{
    private static IEnumerable<GameObject> IslandChildren(ServerSimulation simulation, string name) =>
        simulation.Scene.GameObjects.Single(o => o.Name == "Island").Transform.Children
            .Select(child => child.GameObject)
            .Where(child => child.Name == name);

    private static ServerSimulation Lootopia() => new(new ServerSimulationOptions
    {
        ProjectDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "ProjectTemplates", "lootopia"),
        CreatePlayer = id =>
        {
            GameObject player = new($"Player {id}");
            player.AddComponent(new LootopiaPawn());
            return player;
        },
    });

    private static LootopiaMovementState State(ServerSimulation simulation, int id) =>
        simulation.GetPlayer(id).GetComponent<LootopiaPawn>()!.State;

    private static void Run(ServerSimulation simulation, int ticks, Func<uint, PlayerCommand>? input = null)
    {
        for (uint tick = 1; tick <= ticks; tick++)
        {
            if (input is not null) simulation.Submit(1, input(tick));
            simulation.Step();
        }
    }

    [Fact]
    public void Server_BuildsTheWorldWithoutTheLocalPlayerKit()
    {
        using ServerSimulation simulation = Lootopia();
        simulation.Step();
        IReadOnlyList<GameObject> objects = simulation.Scene.GameObjects;

        objects.Should().Contain(o => o.Name == "Island");
        objects.Should().Contain(o => o.Name == "StormWall");
        objects.Should().NotContain(o => o.Name == "HUD" || o.Name == "Network");

        GameObject template = objects.Single(o => o.Name == "Player");
        template.GetComponent<LootopiaMatch>().Should().BeNull();
        template.GetComponent<LootopiaPlayerController>()!.Enabled.Should().BeFalse();
        template.GetComponent<LootopiaRiggedAvatar>()!.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Server_RestoresTheProcessRoleWhenDisposedOrWhenLoadingFails()
    {
        Lootopia().Dispose();
        RuntimeRole.IsDedicatedServer.Should().BeFalse();

        Action load = () => new ServerSimulation(new ServerSimulationOptions
        {
            ProjectDirectory = AppContext.BaseDirectory,
            ScenePath = "Scenes/Missing.yaml",
            CreatePlayer = _ => new GameObject("unused"),
        });

        load.Should().Throw<InvalidOperationException>();
        RuntimeRole.IsDedicatedServer.Should().BeFalse();
    }

    [Fact]
    public void Server_MovesAPlayerOnlyFromCommands()
    {
        using ServerSimulation simulation = Lootopia();
        simulation.AddPlayer(1, Vector3.Zero);

        Run(simulation, 60, tick => new PlayerCommand(tick, 0, 127, 0f, 0f, PlayerButtons.None));

        // One second of walking from rest at 8 m/s with the exponential ramp: 8 - 8/9, give or take a step.
        State(simulation, 1).Position.Z.Should().BeInRange(6.9f, 7.3f);
        State(simulation, 1).Position.X.Should().BeApproximately(0f, 1e-4f);
        simulation.GetPlayer(1).Transform.WorldPosition.Should().Be(State(simulation, 1).Position);
    }

    [Fact]
    public void Server_CannotBeSpedUpByFloodingCommands()
    {
        float Distance(int commandsPerTick)
        {
            using ServerSimulation simulation = Lootopia();
            simulation.AddPlayer(1, Vector3.Zero);
            uint sequence = 0;
            for (int tick = 0; tick < 60; tick++)
            {
                for (int i = 0; i < commandsPerTick; i++)
                {
                    simulation.Submit(1, new PlayerCommand(++sequence, 0, 127, 0f, 0f, PlayerButtons.None));
                }

                simulation.Step();
            }

            return State(simulation, 1).Position.Z;
        }

        Distance(commandsPerTick: 10).Should().Be(Distance(commandsPerTick: 1));
    }

    [Fact]
    public void Server_JumpsAndLands()
    {
        using ServerSimulation simulation = Lootopia();
        simulation.AddPlayer(1, Vector3.Zero);
        simulation.Submit(1, new PlayerCommand(1, 0, 0, 0f, 0f, PlayerButtons.Jump));
        Run(simulation, 10);
        State(simulation, 1).Position.Y.Should().BeGreaterThan(0.5f);

        Run(simulation, 60);
        State(simulation, 1).Position.Y.Should().BeApproximately(0f, 0.02f);
        State(simulation, 1).Grounded.Should().BeTrue();
    }

    [Fact]
    public void Server_StopsAPlayerAtATreeTrunk()
    {
        using ServerSimulation simulation = Lootopia();
        Vector3[] obstacles = [.. IslandChildren(simulation, "Rock").Select(o => o.Transform.WorldPosition)];
        // A tree with a clear run up to it from the south.
        Vector3 tree = IslandChildren(simulation, "Tree")
            .Select(o => o.Transform.WorldPosition)
            .First(t => t.Length() < 70f && obstacles.All(rock => Vector3.Distance(rock, t) > 7f));
        simulation.AddPlayer(1, tree with { Z = tree.Z - 3f });

        Run(simulation, 120, tick => new PlayerCommand(tick, 0, 127, 0f, 0f, PlayerButtons.None));

        // Head on, so there is nothing to slide along: capsule radius plus trunk radius short of the centre.
        State(simulation, 1).Position.Z.Should().BeApproximately(tree.Z - LootopiaMovement.BodyRadius - 0.18f, 0.05f);
        State(simulation, 1).Position.X.Should().BeApproximately(tree.X, 0.01f);
        State(simulation, 1).Grounded.Should().BeTrue();
    }

    [Fact]
    public void Server_WalksAPlayerUpAMountainAndBackDownWithoutLeavingTheGround()
    {
        using ServerSimulation simulation = Lootopia();
        // Just south of SouthPeak, which is centred on (-14, 42).
        simulation.AddPlayer(1, new Vector3(-14f, 0f, 29.5f));

        uint tick = 0;
        void Walk(int ticks, float yaw)
        {
            for (int i = 0; i < ticks; i++)
            {
                simulation.Submit(1, new PlayerCommand(++tick, 0, 127, yaw, 0f, PlayerButtons.None));
                simulation.Step();
                State(simulation, 1).Grounded.Should().BeTrue($"tick {tick} at {State(simulation, 1).Position}");
            }
        }

        Walk(150, yaw: 0f);
        float top = State(simulation, 1).Position.Y;
        top.Should().BeGreaterThan(3f);

        Walk(150, yaw: MathF.PI);
        State(simulation, 1).Position.Y.Should().BeLessThan(0.1f);
    }

    [Fact]
    public void RecordedRun_ReplaysTickForTick()
    {
        using MemoryStream log = new();
        ulong recorded;
        using (ServerSimulation simulation = Lootopia())
        {
            using CommandLogWriter writer = new(log, simulation.TickRate, leaveOpen: true);
            simulation.Log = writer;
            simulation.AddPlayer(1, Vector3.Zero);
            simulation.AddPlayer(2, new Vector3(3f, 0f, 0f));
            // Player 2 sends nothing, and player 1 goes quiet half way, so held and idle input are replayed too.
            Run(simulation, 120, tick => new PlayerCommand(Math.Min(tick, 60u), 127, 127, tick * 0.01f, 0f,
                tick == 20 ? PlayerButtons.Jump : PlayerButtons.Sprint));
            simulation.RemovePlayer(2);
            Run(simulation, 10);
            recorded = simulation.HashState();
        }

        log.Position = 0;
        using ServerSimulation replay = Lootopia();
        using CommandLogReader reader = new(log);

        replay.Replay(reader).Should().BeNull("every tick should reproduce the recorded state");
        replay.Tick.Should().Be(130u);
        replay.HashState().Should().Be(recorded);
    }

    [Fact]
    public void Replay_ReportsTheFirstTickThatDiffers()
    {
        using MemoryStream log = new();
        using (CommandLogWriter writer = new(log, 60, leaveOpen: true))
        {
            writer.Write(new PlayerJoined(1, Vector3.Zero));
            writer.Write(new TickEnded(1, 0xBAD));
        }

        log.Position = 0;
        using ServerSimulation simulation = Lootopia();
        using CommandLogReader reader = new(log);

        simulation.Replay(reader).Should().Be(1u);
    }
}
