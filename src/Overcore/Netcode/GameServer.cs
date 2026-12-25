using Overcore.Core.Logging;
using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;

namespace Overcore.Netcode;

/// <summary>How a <see cref="GameServer"/> admits and updates its clients.</summary>
public sealed class GameServerOptions
{
    /// <summary>Players in the world, scripted ones included, at most <see cref="GameServer.PlayerLimit"/>.</summary>
    public int MaxPlayers { get; init; } = 16;

    /// <summary>Ticks between snapshots. 2 sends 30 a second at 60 Hz.</summary>
    public int SnapshotInterval { get; init; } = 2;

    /// <summary>Players farther from a client's than this are left out of its snapshots.</summary>
    public float InterestRadius { get; init; } = 90f;

    /// <summary>Players farther than this, but of interest, are sent in every other snapshot.</summary>
    public float NearRadius { get; init; } = 40f;

    /// <summary>Seconds of silence after which a client is dropped.</summary>
    public double Timeout { get; init; } = 5;

    /// <summary>Where a joining player appears. By default, spread around the origin.</summary>
    public Func<int, Vector3> Spawn { get; init; } = DefaultSpawn;

    /// <summary>
    /// The room this server serves, which clients ask for in their <c>Connect</c>. Anyone asking for another is
    /// turned away with <see cref="DisconnectReason.WrongPlaylist"/>, because one process holds one world — physics,
    /// the active scene and the clock are process-wide — so a second room cannot exist here to put them in.
    /// </summary>
    /// <remarks>
    /// Lootopia's room key is its playlist: the browser build's rooms are playlists, and everybody who picked the same
    /// one lands in the same match. A desktop deployment therefore runs one server per playlist and passes the key it
    /// serves; the client sends the playlist its island was built with.
    /// </remarks>
    public byte Room { get; init; }

    private static Vector3 DefaultSpawn(int playerId)
    {
        // The golden angle keeps successive joiners apart however many there are.
        float angle = playerId * 2.399963f;
        return new Vector3(MathF.Sin(angle) * 5f, 0f, MathF.Cos(angle) * 5f);
    }
}

/// <summary>
/// Puts a <see cref="ServerSimulation"/> on the network: admits clients, feeds it their commands and sends each
/// the state of the players near their own. Call <see cref="Receive"/> and then <see cref="Step"/> once per tick.
/// </summary>
public sealed class GameServer : IDisposable
{
    /// <summary>The most players a server holds.</summary>
    public const int PlayerLimit = 100;

    private sealed class Connection(IPEndPoint address, ulong salt, int playerId, Vector3 spawn)
    {
        public IPEndPoint Address { get; } = address;
        public ulong Salt { get; } = salt;
        public int PlayerId { get; } = playerId;
        public Vector3 Spawn { get; } = spawn;
        public double LastHeard { get; set; }
    }

    private readonly ServerSimulation _simulation;
    private readonly IDatagramTransport _transport;
    private readonly GameServerOptions _options;
    private readonly Dictionary<IPEndPoint, Connection> _connections = [];
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _incoming = new byte[NetProtocol.MaxDatagram];
    private readonly byte[] _outgoing = new byte[NetProtocol.MaxDatagram];
    // Every player's entry, encoded once a snapshot and copied to whoever should have it.
    private readonly List<(int Id, Vector3 Position, int Start, int Length)> _entries = [];
    private readonly List<(float Distance, int Entry)> _chosen = [];
    private byte[] _players = new byte[PlayerLimit * (3 + ICommandDriven.MaxStateSize)];
    private int _nextPlayerId = 1;
    private bool _disposed;

    /// <param name="simulation">The world. The caller keeps ownership of it.</param>
    /// <param name="transport">Owned by the server from here on.</param>
    public GameServer(ServerSimulation simulation, IDatagramTransport transport, GameServerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(transport);
        _options = options ?? new GameServerOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxPlayers, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(_options.MaxPlayers, PlayerLimit);
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.SnapshotInterval, 1);
        _simulation = simulation;
        _transport = transport;
    }

    /// <summary>The number of connected clients.</summary>
    public int ClientCount => _connections.Count;

    public long SnapshotsSent { get; private set; }

    /// <summary>The bytes in all those snapshots.</summary>
    public long SnapshotBytesSent { get; private set; }

    /// <summary>Handles what has arrived and drops clients that have gone quiet.</summary>
    /// <param name="now">The current time in seconds, on any clock that only moves forward.</param>
    public void Receive(double now)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Bounded, so that a flood cannot keep the server from ticking.
        for (int i = 0; i < 64 * PlayerLimit; i++)
        {
            if (!_transport.TryReceive(_incoming, out int length, out IPEndPoint from)) break;

            Handle(from, _incoming.AsSpan(0, length), now);
        }

        foreach (Connection quiet in _connections.Values.Where(c => now - c.LastHeard > _options.Timeout).ToList())
        {
            Drop(quiet, DisconnectReason.TimedOut);
        }
    }

    /// <summary>Simulates one tick and, when one is due, sends every client a snapshot.</summary>
    public void Step()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _simulation.Step();
        if (_connections.Count > 0 && _simulation.Tick % (uint)_options.SnapshotInterval == 0)
        {
            SendSnapshots();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;

        foreach (Connection connection in _connections.Values.ToList())
        {
            Drop(connection, DisconnectReason.Closed);
        }

        _disposed = true;
        _transport.Dispose();
    }

    private void Handle(IPEndPoint from, ReadOnlySpan<byte> data, double now)
    {
        PacketReader reader = new(data);
        if (!reader.TryReadHeader(out MessageType type, out ulong salt)) return;

        switch (type)
        {
            case MessageType.Hello when data.Length >= NetProtocol.HandshakeSize:
                SendChallenge(from, salt);
                break;

            case MessageType.Connect when data.Length >= NetProtocol.HandshakeSize:
                {
                    // The cookie proves the sender receives at the address it claims, before anything is kept for it.
                    ulong cookie = reader.UInt64();
                    byte room = reader.Byte();
                    if (reader.Failed || cookie != Cookie(from, salt)) break;

                    if (room != _options.Room)
                    {
                        // Said before anything is stored, so a client that wants the wrong match costs the server
                        // nothing but the reply it asked for.
                        Reject(from, salt, DisconnectReason.WrongPlaylist);
                        break;
                    }

                    Admit(from, salt, now);
                    break;
                }

            case MessageType.Commands:
                if (Verified(from, salt, ref reader) is not { } connection) return;

                connection.LastHeard = now;
                int count = Math.Min((int)reader.Byte(), NetProtocol.CommandRedundancy);
                for (int i = 0; i < count; i++)
                {
                    if (!PlayerCommand.TryRead(reader.Bytes(PlayerCommand.Size), out PlayerCommand command)) break;

                    _simulation.Submit(connection.PlayerId, command);
                }

                break;

            case MessageType.Disconnect:
                if (Verified(from, salt, ref reader) is { } leaving) Drop(leaving, DisconnectReason.Closed, notify: false);
                break;
        }
    }

    private Connection? Verified(IPEndPoint from, ulong salt, ref PacketReader reader) =>
        _connections.TryGetValue(from, out Connection? connection) && connection.Salt == salt
        && reader.UInt64() == Cookie(from, salt)
            ? connection
            : null;

    private ulong Cookie(IPEndPoint from, ulong salt)
    {
        Span<byte> input = stackalloc byte[16 + 2 + 8];
        from.Address.TryWriteBytes(input, out int length);
        BinaryPrimitives.WriteUInt16LittleEndian(input[length..], (ushort)from.Port);
        BinaryPrimitives.WriteUInt64LittleEndian(input[(length + 2)..], salt);
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(_secret, input[..(length + 10)], hash);
        return BinaryPrimitives.ReadUInt64LittleEndian(hash);
    }

    private void Reject(IPEndPoint to, ulong salt, DisconnectReason reason)
    {
        PacketWriter writer = new(_outgoing, MessageType.Reject, salt);
        writer.Byte((byte)reason);
        _transport.Send(to, writer.Written);
    }

    private void SendChallenge(IPEndPoint to, ulong salt)
    {
        PacketWriter writer = new(_outgoing, MessageType.Challenge, salt);
        writer.UInt64(Cookie(to, salt));
        _transport.Send(to, writer.Written);
    }

    private void Admit(IPEndPoint from, ulong salt, double now)
    {
        if (_connections.TryGetValue(from, out Connection? existing))
        {
            if (existing.Salt == salt)
            {
                // The welcome was lost.
                existing.LastHeard = now;
                SendWelcome(existing);
                return;
            }

            // The same address starting over: the old session is dead.
            Drop(existing, DisconnectReason.Closed, notify: false);
        }

        if (_simulation.PlayerIds.Count >= _options.MaxPlayers)
        {
            Reject(from, salt, DisconnectReason.ServerFull);
            return;
        }

        while (_simulation.PlayerIds.Contains(_nextPlayerId)) _nextPlayerId = (_nextPlayerId % ushort.MaxValue) + 1;

        int playerId = _nextPlayerId;
        _nextPlayerId = (_nextPlayerId % ushort.MaxValue) + 1;
        Connection connection = new(from, salt, playerId, _options.Spawn(playerId)) { LastHeard = now };
        _simulation.AddPlayer(playerId, connection.Spawn);
        _connections.Add(from, connection);
        Logger.Info($"[Server] Player {playerId} joined from {from}.");
        SendWelcome(connection);
    }

    private void SendWelcome(Connection connection)
    {
        PacketWriter writer = new(_outgoing, MessageType.Welcome, connection.Salt);
        writer.UInt16((ushort)connection.PlayerId);
        writer.UInt16((ushort)_simulation.TickRate);
        writer.Vector3(connection.Spawn);
        _transport.Send(connection.Address, writer.Written);
    }

    private void Drop(Connection connection, DisconnectReason reason, bool notify = true)
    {
        _connections.Remove(connection.Address);
        _simulation.RemovePlayer(connection.PlayerId);
        Logger.Info($"[Server] Player {connection.PlayerId} left ({reason}).");
        if (!notify) return;

        PacketWriter writer = new(_outgoing, MessageType.Disconnect, connection.Salt);
        writer.Byte((byte)reason);
        _transport.Send(connection.Address, writer.Written);
    }

    private void SendSnapshots()
    {
        Span<byte> state = stackalloc byte[ICommandDriven.MaxStateSize];
        _entries.Clear();
        int length = 0;
        foreach (int id in _simulation.PlayerIds)
        {
            // Scripted players may be added past the limit.
            if (length + 3 + state.Length > _players.Length) Array.Resize(ref _players, _players.Length * 2);

            int size = _simulation.GetPawn(id).WriteState(state);
            BinaryPrimitives.WriteUInt16LittleEndian(_players.AsSpan(length), (ushort)id);
            _players[length + 2] = (byte)size;
            state[..size].CopyTo(_players.AsSpan(length + 3));
            _entries.Add((id, _simulation.GetPlayer(id).Transform.WorldPosition, length, 3 + size));
            length += 3 + size;
        }

        foreach (Connection connection in _connections.Values)
        {
            SendSnapshot(connection);
        }
    }

    private void SendSnapshot(Connection connection)
    {
        Choose(connection.PlayerId);
        Span<byte> own = stackalloc byte[ICommandDriven.MaxStateSize];
        own = own[.._simulation.GetPawn(connection.PlayerId).WriteOwnerState(own)];

        PacketWriter writer = new(_outgoing, MessageType.Snapshot, connection.Salt);
        writer.UInt32(_simulation.Tick);
        writer.UInt32(_simulation.LastCommandTick(connection.PlayerId));
        writer.Byte((byte)Math.Min(_simulation.BufferedCommands(connection.PlayerId), byte.MaxValue));

        // Nearest first, so that when a crowd does not fit it is the farthest who are left out.
        int room = NetProtocol.MaxDatagram - writer.Written.Length - 2 - own.Length;
        int count = 0;
        while (count < Math.Min(_chosen.Count, byte.MaxValue) && _entries[_chosen[count].Entry].Length <= room)
        {
            room -= _entries[_chosen[count].Entry].Length;
            count++;
        }

        writer.Byte((byte)count);
        for (int i = 0; i < count; i++)
        {
            (_, _, int start, int size) = _entries[_chosen[i].Entry];
            writer.Bytes(_players.AsSpan(start, size));
        }

        writer.Byte((byte)own.Length);
        writer.Bytes(own);
        _transport.Send(connection.Address, writer.Written);
        SnapshotsSent++;
        SnapshotBytesSent += writer.Written.Length;
    }

    // Which players go into this client's snapshot: its own, those near, and in turn those farther off.
    private void Choose(int playerId)
    {
        _chosen.Clear();
        int view = _simulation.Rules?.ViewOf(playerId) ?? playerId;
        if (!_simulation.PlayerIds.Contains(view)) view = playerId;
        Vector3 centre = _simulation.GetPlayer(view).Transform.WorldPosition;
        uint turn = _simulation.Tick / (uint)_options.SnapshotInterval;
        for (int i = 0; i < _entries.Count; i++)
        {
            (int id, Vector3 position, _, _) = _entries[i];
            float distance = id == playerId ? -1f : Vector3.Distance(centre, position);
            if (distance > _options.InterestRadius) continue;
            // Alternate by player, so that half of the distant ones travel in each snapshot.
            if (distance > _options.NearRadius && (turn + (uint)id) % 2 != 0) continue;

            _chosen.Add((distance, i));
        }

        _chosen.Sort();
    }
}
