using System.Net;
using System.Numerics;
using System.Security.Cryptography;

namespace Overcore.Netcode;

public enum GameClientState
{
    Disconnected,
    Connecting,
    Joined,
}

/// <summary>One player in a <see cref="ServerSnapshot"/>.</summary>
/// <param name="Id">The server's id for the player.</param>
/// <param name="State">What the player's <see cref="ICommandDriven.WriteState"/> wrote.</param>
public readonly record struct PlayerSnapshot(int Id, ReadOnlyMemory<byte> State);

/// <summary>What one client is told of the players after a tick.</summary>
/// <param name="Tick">The server's tick.</param>
/// <param name="LastCommandTick">The newest of this client's commands the server had simulated by then.</param>
/// <param name="Buffered">How many more of this client's commands the server had waiting.</param>
/// <param name="Players">
/// This client's player and those near it. Others farther off are not in every snapshot.
/// </param>
public sealed record ServerSnapshot(
    uint Tick, uint LastCommandTick, int Buffered, IReadOnlyList<PlayerSnapshot> Players)
{
    /// <summary>What <see cref="ICommandDriven.WriteOwnerState"/> wrote for this client's player.</summary>
    public ReadOnlyMemory<byte> OwnState { get; init; }
}

/// <summary>
/// One player's connection to a <see cref="GameServer"/>. Call <see cref="Poll"/> every frame and
/// <see cref="Send"/> once per simulation tick while joined.
/// </summary>
public sealed class GameClient : IDisposable
{
    private const double ResendInterval = 0.25;

    private readonly IDatagramTransport _transport;
    private readonly double _timeout;
    private readonly byte[] _incoming = new byte[NetProtocol.MaxDatagram];
    private readonly byte[] _outgoing = new byte[NetProtocol.MaxDatagram];
    private readonly Queue<PlayerCommand> _recent = new(NetProtocol.CommandRedundancy);
    private IPEndPoint? _server;
    private ulong _salt;
    private ulong? _cookie;
    private double _lastHeard;
    private double _lastSent;

    /// <param name="transport">Owned by the client from here on.</param>
    /// <param name="timeout">Seconds of silence after which the server counts as gone.</param>
    public GameClient(IDatagramTransport transport, double timeout = 5)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
        _timeout = timeout;
    }

    public GameClientState State { get; private set; }

    /// <summary>Why the last connection ended.</summary>
    public DisconnectReason Reason { get; private set; }

    /// <summary>This client's player id, once joined.</summary>
    public int PlayerId { get; private set; }

    public int TickRate { get; private set; }

    /// <summary>Where the server put this player on joining.</summary>
    public Vector3 Spawn { get; private set; }

    /// <summary>
    /// The room to ask for on joining, sent with the <c>Connect</c>. Defaults to 0, which is what a client that does
    /// not care — or a server that serves the only room it has — means.
    /// </summary>
    public byte Room { get; set; }

    /// <summary>The newest snapshot received, or null before the first.</summary>
    public ServerSnapshot? Snapshot { get; private set; }

    public event Action? Joined;

    public event Action<ServerSnapshot>? SnapshotReceived;

    public event Action<DisconnectReason>? Disconnected;

    /// <summary>Starts joining. The outcome arrives through <see cref="Poll"/>.</summary>
    /// <param name="server">The server's address.</param>
    /// <param name="now">The current time in seconds, on any clock that only moves forward.</param>
    public void Connect(IPEndPoint server, double now)
    {
        ArgumentNullException.ThrowIfNull(server);
        Disconnect();
        _server = server;
        _salt = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
        _cookie = null;
        _recent.Clear();
        Snapshot = null;
        Reason = DisconnectReason.None;
        State = GameClientState.Connecting;
        _lastHeard = now;
        SendHandshake(now);
    }

    /// <summary>Handles what has arrived, repeats an unanswered handshake and notices a silent server.</summary>
    public void Poll(double now)
    {
        for (int i = 0; i < 256 && State != GameClientState.Disconnected; i++)
        {
            if (!_transport.TryReceive(_incoming, out int length, out IPEndPoint from)) break;

            if (from.Equals(_server)) Handle(_incoming.AsSpan(0, length), now);
        }

        if (State == GameClientState.Disconnected) return;

        if (now - _lastHeard > _timeout)
        {
            End(DisconnectReason.TimedOut);
        }
        else if (State == GameClientState.Connecting && now - _lastSent >= ResendInterval)
        {
            SendHandshake(now);
        }
    }

    /// <summary>Sends this tick's command, with the few before it in case those were lost.</summary>
    public void Send(in PlayerCommand command)
    {
        if (State != GameClientState.Joined) return;

        if (_recent.Count == NetProtocol.CommandRedundancy) _recent.Dequeue();
        _recent.Enqueue(command);

        PacketWriter writer = new(_outgoing, MessageType.Commands, _salt);
        writer.UInt64(_cookie!.Value);
        writer.Byte((byte)_recent.Count);
        Span<byte> encoded = stackalloc byte[PlayerCommand.Size];
        foreach (PlayerCommand recent in _recent)
        {
            recent.Write(encoded);
            writer.Bytes(encoded);
        }

        _transport.Send(_server!, writer.Written);
    }

    /// <summary>Leaves, telling the server if it had let us in.</summary>
    public void Disconnect()
    {
        if (State == GameClientState.Joined)
        {
            // Sent a few times because nothing acknowledges it; the server's timeout covers losing all of them.
            for (int i = 0; i < 3; i++)
            {
                PacketWriter writer = new(_outgoing, MessageType.Disconnect, _salt);
                writer.UInt64(_cookie!.Value);
                _transport.Send(_server!, writer.Written);
            }
        }

        if (State != GameClientState.Disconnected) End(DisconnectReason.Closed);
    }

    public void Dispose()
    {
        Disconnect();
        _transport.Dispose();
    }

    private void SendHandshake(double now)
    {
        PacketWriter writer = new(_outgoing, _cookie is null ? MessageType.Hello : MessageType.Connect, _salt);
        if (_cookie is { } cookie)
        {
            writer.UInt64(cookie);
            // Hello carries nothing but its salt: the room is asked for once the address is proven to answer.
            writer.Byte(Room);
        }

        writer.PadTo(NetProtocol.HandshakeSize);
        _transport.Send(_server!, writer.Written);
        _lastSent = now;
    }

    private void Handle(ReadOnlySpan<byte> data, double now)
    {
        PacketReader reader = new(data);
        // The salt ties a reply to this attempt, so leftovers of an earlier one and blind forgeries are ignored.
        if (!reader.TryReadHeader(out MessageType type, out ulong salt) || salt != _salt) return;

        switch (type)
        {
            case MessageType.Challenge when State == GameClientState.Connecting:
                ulong cookie = reader.UInt64();
                if (reader.Failed) return;

                _cookie = cookie;
                _lastHeard = now;
                SendHandshake(now);
                break;

            case MessageType.Welcome when State == GameClientState.Connecting && _cookie is not null:
                int playerId = reader.UInt16();
                int tickRate = reader.UInt16();
                Vector3 spawn = reader.Vector3();
                if (reader.Failed) return;

                (PlayerId, TickRate, Spawn) = (playerId, tickRate, spawn);
                State = GameClientState.Joined;
                _lastHeard = now;
                Joined?.Invoke();
                break;

            case MessageType.Reject when State == GameClientState.Connecting:
                End((DisconnectReason)reader.Byte());
                break;

            case MessageType.Snapshot when State == GameClientState.Joined:
                _lastHeard = now;
                if (ReadSnapshot(ref reader) is not { } snapshot || snapshot.Tick <= (Snapshot?.Tick ?? 0)) return;

                Snapshot = snapshot;
                SnapshotReceived?.Invoke(snapshot);
                break;

            case MessageType.Disconnect:
                End((DisconnectReason)reader.Byte());
                break;
        }
    }

    private static ServerSnapshot? ReadSnapshot(ref PacketReader reader)
    {
        uint tick = reader.UInt32();
        uint lastCommandTick = reader.UInt32();
        int buffered = reader.Byte();
        var players = new PlayerSnapshot[reader.Byte()];
        for (int i = 0; i < players.Length; i++)
        {
            int id = reader.UInt16();
            players[i] = new PlayerSnapshot(id, reader.Bytes(reader.Byte()).ToArray());
        }

        byte[] own = reader.Bytes(reader.Byte()).ToArray();
        return reader.Failed
            ? null
            : new ServerSnapshot(tick, lastCommandTick, buffered, players) { OwnState = own };
    }

    private void End(DisconnectReason reason)
    {
        State = GameClientState.Disconnected;
        Reason = reason;
        Disconnected?.Invoke(reason);
    }
}
