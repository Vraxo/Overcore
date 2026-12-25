using System.Buffers.Binary;
using System.Numerics;

namespace Overcore.Netcode;

/// <summary>Why a server would not let a client in, or why a connection ended.</summary>
public enum DisconnectReason : byte
{
    None = 0,
    /// <summary>Nothing has been heard from the other end for too long.</summary>
    TimedOut = 1,
    ServerFull = 2,
    /// <summary>One end said goodbye.</summary>
    Closed = 3,
    /// <summary>
    /// The server is serving a different room than the one asked for, so letting the client in would put it in the
    /// wrong match. Lootopia's rooms are playlists: a solo client against a squads server is this reason.
    /// </summary>
    WrongPlaylist = 4,
}

internal enum MessageType : byte
{
    Hello = 1,
    Challenge,
    Connect,
    Welcome,
    Reject,
    Commands,
    Snapshot,
    Disconnect,
}

/// <summary>
/// The datagram format. Every message starts with the protocol id, its type and the client's salt (a random number
/// naming the connection attempt), all little endian. Nothing is retransmitted by the transport: the handshake is
/// repeated until answered, commands are sent several times over, and a newer snapshot replaces a lost one.
/// </summary>
internal static class NetProtocol
{
    /// <summary>
    /// "OVC7". Changes whenever the format does, so mismatched builds ignore each other. Seven added the room byte to
    /// <c>Connect</c>, which OVC6 builds do not send — a zero that lands in the byte's place is a room, so the two
    /// would half-understand each other.
    /// </summary>
    public const uint Id = 0x3743564F;

    /// <summary>The largest datagram sent, below common path MTUs so it is not fragmented.</summary>
    public const int MaxDatagram = 1200;

    public const int HeaderSize = 13;

    /// <summary>
    /// What a client pads its unverified messages to. Replies are no bigger, so the server cannot be used to
    /// amplify traffic aimed at a forged address.
    /// </summary>
    public const int HandshakeSize = 32;

    /// <summary>How many recent commands each packet repeats, which rides out that many lost packets less one.</summary>
    public const int CommandRedundancy = 8;
}

internal ref struct PacketWriter
{
    private readonly Span<byte> _buffer;

    public PacketWriter(Span<byte> buffer, MessageType type, ulong salt)
    {
        _buffer = buffer;
        Length = 0;
        UInt32(NetProtocol.Id);
        Byte((byte)type);
        UInt64(salt);
    }

    public int Length { get; private set; }

    public readonly ReadOnlySpan<byte> Written => _buffer[..Length];

    public void Byte(byte value) => Take(1)[0] = value;

    public void UInt16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), value);

    public void UInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), value);

    public void UInt64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Take(8), value);

    public void Single(float value) => BinaryPrimitives.WriteSingleLittleEndian(Take(4), value);

    public void Vector3(Vector3 value)
    {
        Single(value.X);
        Single(value.Y);
        Single(value.Z);
    }

    public void Bytes(scoped ReadOnlySpan<byte> value) => value.CopyTo(Take(value.Length));

    public void PadTo(int length)
    {
        if (length > Length) Take(length - Length).Clear();
    }

    private Span<byte> Take(int count)
    {
        Span<byte> slice = _buffer.Slice(Length, count);
        Length += count;
        return slice;
    }
}

/// <summary>Reads bytes from an untrusted sender: running short sets <see cref="Failed"/> instead of throwing.</summary>
internal ref struct PacketReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _position;

    public bool Failed { get; private set; }

    public bool TryReadHeader(out MessageType type, out ulong salt)
    {
        uint id = UInt32();
        type = (MessageType)Byte();
        salt = UInt64();
        return !Failed && id == NetProtocol.Id;
    }

    public byte Byte() => Take(1) is { Length: 1 } bytes ? bytes[0] : (byte)0;

    public ushort UInt16() => Take(2) is { Length: 2 } bytes ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : (ushort)0;

    public uint UInt32() => Take(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0u;

    public ulong UInt64() => Take(8) is { Length: 8 } bytes ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : 0ul;

    public float Single() => Take(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadSingleLittleEndian(bytes) : 0f;

    public Vector3 Vector3() => new(Single(), Single(), Single());

    public ReadOnlySpan<byte> Bytes(int count) => Take(count);

    private ReadOnlySpan<byte> Take(int count)
    {
        if (Failed || count > _data.Length - _position)
        {
            Failed = true;
            return [];
        }

        ReadOnlySpan<byte> slice = _data.Slice(_position, count);
        _position += count;
        return slice;
    }
}
