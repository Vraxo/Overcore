using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using System.Net;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Netcode;

/// <summary>
/// The plan's acceptance for movement: a client at a 150 ms round trip with 2% loss moves at once, agrees with the
/// server, and is overruled when it does not play by the rules.
/// </summary>
public sealed class PredictionTests : IDisposable
{
    private const float Interval = 1f / 60f;
    private static readonly IPEndPoint ServerAddress = new(IPAddress.Loopback, 7000);

    private readonly SimulatedNetwork _network = new() { Latency = 0.075, Jitter = 0.008, Loss = 0.02 };
    private readonly ServerSimulation _simulation;
    private readonly GameServer _server;
    private readonly GameClient _client;
    private readonly CommandClockSync _sync = new();
    private readonly FixedTickClock _clock = new(60);
    private readonly LootopiaPrediction _prediction = new();
    private readonly CharacterController _body;
    private LootopiaMovementState _state;
    private uint _commandTick;
    private int _serverTicks;
    private float _speedHack = 1f;

    public PredictionTests()
    {
        _simulation = new ServerSimulation(new ServerSimulationOptions
        {
            ProjectDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "ProjectTemplates", "lootopia"),
            Rules = new LootopiaCombat(),
            CreatePlayer = id =>
            {
                GameObject player = new($"Player {id}");
                player.AddComponent(new LootopiaPawn());
                return player;
            },
        });
        _server = new GameServer(_simulation, _network.Open(7000));
        // Physics is process-wide, so the client predicts with a capsule of its own in the server's world. Players
        // do not collide with each other, so it is as if it were alone in an identical one.
        GameObject predicted = new("Predicted");
        _simulation.Scene.AddGameObject(predicted);
        _body = LootopiaMovement.Body(predicted);

        _client = new GameClient(_network.Open(8000));
        _client.Joined += () => _state = LootopiaMovementState.At(_client.Spawn);
        _client.SnapshotReceived += Correct;
        _client.Connect(ServerAddress, 0);
    }

    private LootopiaMovementState Step(LootopiaMovementState state, PlayerCommand command) =>
        LootopiaSimulation.Step(state, command, Interval * _speedHack, _body, out _);

    private void Correct(ServerSnapshot snapshot)
    {
        _sync.Observe(snapshot.Buffered);
        PlayerSnapshot own = snapshot.Players.Single(p => p.Id == _client.PlayerId);
        LootopiaStateCodec.TryRead(own.State.Span, out LootopiaMovementState server, out _).Should().BeTrue();
        LootopiaStateCodec.TryReadOwner(snapshot.OwnState.Span, ref server.Arsenal, out _).Should().BeTrue();
        _prediction.Reconcile(snapshot.LastCommandTick, server, ref _state, Step);
    }

    /// <summary>One server tick of real time, with the client's own clock deciding how many commands it makes.</summary>
    private void Frame(Func<uint, PlayerCommand> input, double clientSpeed = 1.0)
    {
        _network.Advance(Interval);
        _client.Poll(_network.Time);
        if (_client.State == GameClientState.Joined)
        {
            for (int due = _clock.Advance(Interval * clientSpeed * _sync.Scale); due > 0; due--)
            {
                PlayerCommand command = input(++_commandTick);
                _state = Step(_state, command);
                _prediction.Record(command, _state);
                _client.Send(command);
            }
        }

        _server.Receive(_network.Time);
        _server.Step();
        _serverTicks++;
    }

    // Changes direction every second and jumps now and then: enough to meet the island's obstacles.
    private static PlayerCommand Wander(uint tick) => new(
        tick, 0, 127, (tick / 60) * 1.9f, 0f,
        PlayerButtons.Sprint | (tick % 100 == 0 ? PlayerButtons.Jump : PlayerButtons.None)
        | (tick / 120 % 2 == 0 ? PlayerButtons.Fire : PlayerButtons.None)
        | (tick % 400 == 0 ? PlayerButtons.Reload : PlayerButtons.None));

    private static PlayerCommand Still(uint tick) => new(tick, 0, 0, 0f, 0f, PlayerButtons.None);

    private void Run(int frames, Func<uint, PlayerCommand> input, double clientSpeed = 1.0)
    {
        for (int i = 0; i < frames; i++) Frame(input, clientSpeed);
    }

    private float Disagreement()
    {
        // Let the server catch up with everything sent, standing still.
        Run(120, Still);
        ICommandDriven pawn = _simulation.GetPawn(_client.PlayerId);
        Span<byte> bytes = stackalloc byte[ICommandDriven.MaxStateSize];
        pawn.WriteState(bytes);
        LootopiaStateCodec.TryRead(bytes, out LootopiaMovementState server, out _).Should().BeTrue();
        return Vector3.Distance(server.Position, _state.Position);
    }

    [Fact]
    public void Prediction_MovesAtOnce()
    {
        Run(60, Still);
        Vector3 before = _state.Position;

        Run(6, Wander);

        // A tenth of a second in, well before the server could have answered, the player is already under way.
        Vector3.Distance(before, _state.Position).Should().BeGreaterThan(0.1f);
    }

    [Fact]
    public void Prediction_AgreesWithTheServerOverALaggyLossyLink()
    {
        Run(120, Still);
        int before = _prediction.Corrections;
        Vector3 start = _state.Position;

        Run(900, Wander);

        Vector3.Distance(start, _state.Position).Should().BeGreaterThan(3f);
        // Fifteen seconds and 450 snapshots, of which only a handful may find anything to correct.
        (_prediction.Corrections - before).Should().BeLessThan(10);
        Disagreement().Should().BeLessThan(0.03f);
        // Weapons are predicted too: the client's ammunition is the server's.
        LootopiaArsenal server = ((LootopiaPawn)_simulation.GetPawn(_client.PlayerId)).State.Arsenal;
        _state.Arsenal.Ammo.Should().Be(server.Ammo).And.BeLessThan(LootopiaMatch.RifleMagazineSize);
        _state.Arsenal.Reserve.Should().Be(server.Reserve);
    }

    [Theory]
    [InlineData(0.98)]
    [InlineData(1.02)]
    public void ClockSync_KeepsTheCommandBufferSmallWhenTheClientClockIsOff(double clientSpeed)
    {
        Run(1200, Still, clientSpeed);

        int most = 0;
        int starved = 0;
        for (int i = 0; i < 600; i++)
        {
            Frame(Still, clientSpeed);
            int buffered = _simulation.BufferedCommands(_client.PlayerId);
            most = Math.Max(most, buffered);
            if (buffered == 0) starved++;
        }

        most.Should().BeLessThan(8, "unsynchronised, a fast client fills all 16");
        starved.Should().BeLessThan(120, "unsynchronised, a slow client leaves the server guessing");
    }

    [Fact]
    public void Server_OverrulesAClientThatMovesTooFast()
    {
        Run(60, Still);
        _speedHack = 1.5f;
        Run(300, Wander);
        _prediction.Corrections.Should().BeGreaterThan(10);

        ICommandDriven pawn = _simulation.GetPawn(_client.PlayerId);
        Span<byte> bytes = stackalloc byte[ICommandDriven.MaxStateSize];
        pawn.WriteState(bytes);
        LootopiaStateCodec.TryRead(bytes, out LootopiaMovementState server, out _).Should().BeTrue();

        // The cheat only ever gets as far ahead as the commands still in flight.
        Vector3.Distance(server.Position, _state.Position).Should().BeLessThan(5f);
    }

    [Fact]
    public void Interpolation_DrawsBetweenSnapshotsAndHoldsInSilence()
    {
        InterpolationClock clock = new(60);
        InterpolationBuffer<float> buffer = new((a, b, t) => a + ((b - a) * t));
        for (uint tick = 2; tick <= 20; tick += 2)
        {
            clock.Observe(tick);
            buffer.Add(tick, tick * 10f);
            clock.Advance(2 * Interval);
        }

        buffer.TrySample(clock.Tick, out float value).Should().BeTrue();
        clock.Tick.Should().BeInRange(12, 17);
        value.Should().BeApproximately((float)clock.Tick * 10f, 0.01f);

        clock.Advance(1.0);
        clock.Tick.Should().Be(20);
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        _simulation.Dispose();
    }
}
