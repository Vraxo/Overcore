using AwesomeAssertions;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Netcode;

/// <summary>A server and its clients over a network that delays and loses datagrams on request.</summary>
public sealed class NetworkTests : IDisposable
{
    private static readonly IPEndPoint ServerAddress = new(IPAddress.Loopback, 7000);

    private readonly SimulatedNetwork _network = new();
    private readonly List<GameClient> _clients = [];
    private readonly List<PlayerCommand> _held = [];
    private ServerSimulation? _simulation;
    private GameServer? _server;

    private GameServer Server(int maxPlayers = 16, Func<int, Vector3>? spawn = null, IGameRules? rules = null,
        byte room = 0)
    {
        _simulation = new ServerSimulation(new ServerSimulationOptions
        {
            Rules = rules,
            ProjectDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "ProjectTemplates", "lootopia"),
            CreatePlayer = id =>
            {
                GameObject player = new($"Player {id}");
                player.AddComponent(new LootopiaPawn());
                return player;
            },
        });
        return _server = new GameServer(
            _simulation, _network.Open(ServerAddress.Port), spawn is null
                ? new GameServerOptions { MaxPlayers = maxPlayers, Room = room }
                : new GameServerOptions { MaxPlayers = maxPlayers, Spawn = spawn, Room = room });
    }

    private GameClient Client(byte room = 0)
    {
        GameClient client = new(_network.Open(8000 + _clients.Count)) { Room = room };
        _clients.Add(client);
        client.Connect(ServerAddress, _network.Time);
        return client;
    }

    /// <summary>Runs whole ticks: every joined client sends, then the server receives and simulates.</summary>
    private void Run(int ticks, sbyte moveY = 0)
    {
        for (int i = 0; i < ticks; i++)
        {
            _network.Advance(1.0 / 60);
            _held.Add(default);
            uint tick = (uint)_held.Count;
            foreach (GameClient client in _clients)
            {
                client.Poll(_network.Time);
                client.Send(new PlayerCommand(tick, 0, moveY, 0f, 0f, PlayerButtons.None));
            }

            _server!.Receive(_network.Time);
            _server.Step();
        }
    }

    private static LootopiaMovementState StateOf(ServerSnapshot snapshot, int playerId)
    {
        PlayerSnapshot player = snapshot.Players.Single(p => p.Id == playerId);
        LootopiaStateCodec.TryRead(player.State.Span, out LootopiaMovementState state, out _).Should().BeTrue();
        return state;
    }

    [Fact]
    public void Clients_JoinSpawnSeeEachOtherAndMoveByCommands()
    {
        Server();
        GameClient first = Client();
        GameClient second = Client();

        Run(10);
        first.State.Should().Be(GameClientState.Joined);
        second.State.Should().Be(GameClientState.Joined);
        first.PlayerId.Should().NotBe(second.PlayerId);
        first.TickRate.Should().Be(60);
        Vector3.Distance(first.Spawn, second.Spawn).Should().BeGreaterThan(1f);
        first.Snapshot!.Players.Select(p => p.Id).Should().BeEquivalentTo([first.PlayerId, second.PlayerId]);

        Run(60, moveY: 127);

        // What the second client is told about the first is what the server simulated.
        LootopiaMovementState seen = StateOf(second.Snapshot!, first.PlayerId);
        (seen.Position.Z - first.Spawn.Z).Should().BeGreaterThan(4f);
        first.Snapshot!.LastCommandTick.Should().BeGreaterThan(60u);
    }

    [Fact]
    public void Client_StaysInStepOverALaggyLossyLink()
    {
        _network.Latency = 0.075;
        _network.Jitter = 0.01;
        _network.Loss = 0.05;
        Server();
        GameClient client = Client();

        Run(120);
        client.State.Should().Be(GameClientState.Joined);
        Run(300, moveY: 127);

        // Commands travel eight times over, so 5% loss costs none: the newest simulated is one trip old.
        uint sent = (uint)_held.Count;
        _simulation!.LastCommandTick(client.PlayerId).Should().BeInRange(sent - 12, sent);
        client.Snapshot!.Tick.Should().BeGreaterThan(_simulation.Tick - 30);
    }

    [Fact]
    public void Snapshots_LeaveOutTheFarAndSendTheMiddleDistanceLessOften()
    {
        // Player 1 watches, 2 is beside it, 3 in the middle distance and 4 out of range. The island ends at 78 m
        // from its centre, so 4 is put across it.
        float[] places = [-60f, -55f, 0f, 60f];
        Server(spawn: id => new Vector3(places[id - 1], 0f, 0f));
        GameClient viewer = Client();
        Run(10);
        for (int i = 0; i < 3; i++)
        {
            Client();
            Run(10);
        }

        Dictionary<int, int> seen = [];
        viewer.SnapshotReceived += snapshot =>
        {
            foreach (PlayerSnapshot player in snapshot.Players)
            {
                seen[player.Id] = seen.GetValueOrDefault(player.Id) + 1;
            }
        };
        Run(120);

        seen[1].Should().Be(60);
        seen[2].Should().Be(60);
        seen[3].Should().Be(30);
        seen.Should().NotContainKey(4);
    }

    private sealed class Watching(int viewer, int watched) : IGameRules
    {
        public void AfterPlayers(ServerSimulation simulation, uint tick) { }

        public int ViewOf(int playerId) => playerId == viewer ? watched : playerId;
    }

    [Fact]
    public void Snapshots_AreCentredOnWhoeverIsBeingWatched()
    {
        // Player 1 watches player 2, who is across the island beside player 3.
        float[] places = [-60f, 60f, 62f];
        Server(spawn: id => new Vector3(places[id - 1], 0f, 0f), rules: new Watching(1, 2));
        GameClient viewer = Client();
        Run(10);
        Client();
        Client();
        Run(20);

        viewer.Snapshot!.Players.Select(p => p.Id).Should().BeEquivalentTo([1, 2, 3]);
    }

    [Fact]
    public void Snapshots_OfACrowdKeepToOneDatagramAndKeepTheNearest()
    {
        // A hundred players in a line, the first of them watching.
        Server(maxPlayers: 100, spawn: id => new Vector3(id * 0.3f, 0f, 0f));
        GameClient viewer = Client();
        Run(10);
        for (int id = 2; id <= 100; id++) _simulation!.AddPlayer(id, new Vector3(id * 0.3f, 0f, 0f));

        Run(4);

        List<int> ids = [.. viewer.Snapshot!.Players.Select(p => p.Id)];
        ids.Count.Should().BeInRange(60, 80);
        ids.Should().Equal(Enumerable.Range(1, ids.Count));
    }

    [Fact]
    public void Server_RemovesPlayersWhoLeaveOrGoSilent()
    {
        Server();
        GameClient leaver = Client();
        GameClient silent = Client();
        GameClient stayer = Client();
        Run(10);
        _server!.ClientCount.Should().Be(3);

        leaver.Disconnect();
        Run(5);
        _server.ClientCount.Should().Be(2);
        stayer.Snapshot!.Players.Should().HaveCount(2);

        _clients.Remove(silent);
        Run(6 * 60);
        _simulation!.PlayerIds.Should().Equal(stayer.PlayerId);
        silent.Dispose();
    }

    [Fact]
    public void Server_TurnsAwayClientsWhenFull()
    {
        Server(maxPlayers: 1);
        GameClient first = Client();
        Run(10);
        GameClient second = Client();
        Run(10);

        first.State.Should().Be(GameClientState.Joined);
        second.State.Should().Be(GameClientState.Disconnected);
        second.Reason.Should().Be(DisconnectReason.ServerFull);
    }

    [Fact]
    public void Client_SaysWhichRoomItWants()
    {
        // A client that never says is asking for room 0, which is the only room a server has unless told otherwise.
        using GameClient client = new(_network.Open(8999));

        client.Room.Should().Be(0);
    }

    [Fact]
    public void Server_LetsInThePlaylistItServes()
    {
        Server(room: (byte)LootopiaPlaylist.Squads);
        GameClient client = Client((byte)LootopiaPlaylist.Squads);
        Run(10);

        client.State.Should().Be(GameClientState.Joined);
        _simulation!.PlayerIds.Should().Equal(client.PlayerId);
    }

    [Fact]
    public void Server_TurnsAwayAClientAskingForAnotherPlaylist()
    {
        // A room is a playlist — everybody who picked the same one shares a match — and a process holds one world, so
        // the wrong playlist is turned away rather than dropped into the right one's island.
        Server(room: (byte)LootopiaPlaylist.Solo);
        GameClient client = Client((byte)LootopiaPlaylist.Squads);
        Run(10);

        client.State.Should().Be(GameClientState.Disconnected);
        client.Reason.Should().Be(DisconnectReason.WrongPlaylist);
        _server!.ClientCount.Should().Be(0);
        _simulation!.PlayerIds.Should().BeEmpty("nothing was kept for a client that wanted another room");
    }

    [Fact]
    public void Client_NoticesTheServerStopping()
    {
        Server();
        GameClient client = Client();
        Run(10);

        _server!.Dispose();
        _network.Advance(0.1);
        client.Poll(_network.Time);

        client.State.Should().Be(GameClientState.Disconnected);
        client.Reason.Should().Be(DisconnectReason.Closed);
    }

    [Fact]
    public void Server_IgnoresGarbageAndForgedPackets()
    {
        Server();
        GameClient client = Client();
        Run(10);
        using IDatagramTransport attacker = _network.Open(9999);
        Random random = new(7);
        for (int i = 0; i < 500; i++)
        {
            byte[] noise = new byte[random.Next(0, 200)];
            random.NextBytes(noise);
            // Half carry a valid protocol id and a known message type, to get past the first check.
            if (i % 2 == 0 && noise.Length >= 5)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(noise, 0x3643564F);
                noise[4] = (byte)random.Next(1, 9);
            }

            attacker.Send(ServerAddress, noise);
        }

        Action run = () => Run(10);

        run.Should().NotThrow();
        _server!.ClientCount.Should().Be(1);
        client.State.Should().Be(GameClientState.Joined);
    }

    [Fact]
    public void Udp_CarriesAHandshakeOverLoopback()
    {
        using UdpTransport receiver = new();
        using UdpTransport sender = new();
        sender.Send(new IPEndPoint(IPAddress.Loopback, receiver.Port), [1, 2, 3]);

        byte[] buffer = new byte[16];
        int length = 0;
        IPEndPoint? from = null;
        SpinWait.SpinUntil(() => receiver.TryReceive(buffer, out length, out from), TimeSpan.FromSeconds(2))
            .Should().BeTrue();

        buffer[..length].Should().Equal(1, 2, 3);
        from!.Port.Should().Be(sender.Port);
        receiver.TryReceive(buffer, out _, out _).Should().BeFalse();
    }

    public void Dispose()
    {
        foreach (GameClient client in _clients) client.Dispose();
        _server?.Dispose();
        _simulation?.Dispose();
    }
}
