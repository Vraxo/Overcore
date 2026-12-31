using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using Overcore.Core.Physics;
using Overcore.Terrain;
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

        // The cone mountains are gone — the island is Lootopia's height field now — so the climb is
        // picked from the field itself: the highest ground inside the playable bound whose straight run
        // from the spawn meadow stays clear of everything solid (cottage yards, trunks, rocks, fences).
        List<(Vector2 Point, float Clearance)> obstacles = [];
        obstacles.AddRange(IslandChildren(simulation, "Tree")
            .Select(o => (XZ(o), 1.5f)));
        obstacles.AddRange(IslandChildren(simulation, "Rock")
            .Select(o => (XZ(o), 4f)));
        obstacles.AddRange(IslandChildren(simulation, "FenceCollider")
            .Select(o => (XZ(o), 4.5f)));

        Vector2? peak = null;
        float peakHeight = 0f;
        for (float x = -70f; x <= 70f; x += 2f)
        {
            for (float z = -70f; z <= 70f; z += 2f)
            {
                var spot = new Vector2(x, z);
                float r = spot.Length();
                float h = LootopiaIsland.HeightAt(x, z);
                if (r is < 30f or > 72f || h <= peakHeight)
                {
                    continue;
                }

                if (LootopiaIsland.PoiCenters.Any(center => Vector2.Distance(center, spot) < 9f)
                    || obstacles.Any(o => SegmentDistance(spot, Vector2.Zero, o.Point) < o.Clearance))
                {
                    continue;
                }

                peakHeight = h;
                peak = spot;
            }
        }

        peak.Should().NotBeNull("the island has climbable high ground inside the bound");
        peakHeight.Should().BeGreaterThan(3.5f, "the knolls rise well clear of the meadow");
        Vector2 summit = peak!.Value;
        simulation.AddPlayer(1, Vector3.Zero);

        uint tick = 0;
        void WalkToward(Vector2 target)
        {
            for (int guard = 0; guard < 1500; guard++)
            {
                Vector3 at = State(simulation, 1).Position;
                float yaw = MathF.Atan2(target.X - at.X, target.Y - at.Z);
                simulation.Submit(1, new PlayerCommand(++tick, 0, 127, yaw, 0f, PlayerButtons.None));
                simulation.Step();
                Vector3 now = State(simulation, 1).Position;
                State(simulation, 1).Grounded.Should().BeTrue($"tick {tick} at {now}");
                if (Vector2.Distance(XZ(now), target) < 2.5f)
                {
                    return;
                }
            }
        }

        WalkToward(summit);
        State(simulation, 1).Position.Y.Should().BeGreaterThan(3f, "the walk climbed the knoll, settling on the terrain colliders");

        WalkToward(Vector2.Zero);
        State(simulation, 1).Position.Y.Should().BeLessThan(0.1f);
    }

    private static Vector2 XZ(GameObject o) => new(o.Transform.WorldPosition.X, o.Transform.WorldPosition.Z);

    private static Vector2 XZ(Vector3 v) => new(v.X, v.Z);

    /// <summary>Distance from <paramref name="point"/> to the segment <paramref name="a"/>–<paramref name="b"/>.</summary>
    private static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Math.Clamp(Vector2.Dot(point - a, ab) / Math.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
        return Vector2.Distance(point, a + (ab * t));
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

    /// <summary> TEMPORARY diagnostic probe (removed once the cause is pinned):
    /// proves terrain chunk colliders exist, are registered with the active world, and are
    /// raycast-visible, and that stepping settles the pawn on the heightfield. </summary>
    [Fact]
    public void Probe_TerrainCollidersSettleThePawn()
    {
        using ServerSimulation sim = Lootopia();
        sim.AddPlayer(1, Vector3.Zero);
        sim.Step();

        IEnumerable<GameObject> All(GameObject root)
        {
            yield return root;
            foreach (Transform child in root.Transform.Children)
                foreach (GameObject o in All(child.GameObject))
                    yield return o;
        }
        global::Overcore.Terrain.Terrain? terrain = sim.Scene.GameObjects
            .SelectMany(All)
            .Select(go => go.GetComponent<global::Overcore.Terrain.Terrain>())
            .FirstOrDefault(t => t is not null);
        Assert.True(terrain is not null, "terrain missing");

        var colliders = terrain!.ChunkObjects
            .Select(go => go.GetComponent<MeshCollider>())
            .Where(c => c is not null).Cast<MeshCollider>().ToList();
        var summit = SummitAbove(3f);
        float expectedY = LootopiaIsland.HeightAt(summit.x, summit.z);

        bool anyRegistered = colliders.Any(c => c.IsRegistered);
        bool anyInActiveWorld = colliders.Any(c => c.RegisteredWorld == PhysicsSystem.Active);
        bool rayHit = Physics.Raycast(
            new Vector3(summit.x, expectedY + 30f, summit.z), new Vector3(0f, -1f, 0f),
            out RaycastHit hit, 60f);
        float pawnY = State(sim, 1).Position.Y;

        string dump =
            $"chunks={terrain.ChunkObjects.Count} colliders={colliders.Count} " +
            $"anyRegistered={anyRegistered} anyInActiveWorld={anyInActiveWorld} " +
            $"physicsEnabled={TerrainRuntime.PhysicsEnabled} " +
            $"sceneStarted={sim.Scene.IsStarted} activeWorldNull={PhysicsSystem.Active is null} " +
            $"rayHit={rayHit} hitY={(rayHit ? hit.Point.Y : float.NaN)} " +
            $"summit=({summit.x:F1},{expectedY:F2},{summit.z:F1}) pawnY={pawnY:F2}";
        Assert.True(anyRegistered && anyInActiveWorld, dump);
        Assert.True(rayHit && Math.Abs(hit.Point.Y - expectedY) < 0.5f, dump);
    }

    private static (float x, float z) SummitAbove(float minHeight)
    {
        float best = float.NegativeInfinity; var at = (0f, 0f);
        for (float x = -72f; x <= 72f; x += 2f)
        for (float z = -72f; z <= 72f; z += 2f)
        {
            float r = MathF.Sqrt(x * x + z * z);
            if (r < 30f || r > 72f) continue;
            float h = LootopiaIsland.HeightAt(x, z);
            if (h > best) { best = h; at = (x, z); }
        }
        return at;
    }

}