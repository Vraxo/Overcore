using System.Numerics;

namespace Overcore.Netcode;

/// <summary>One entry of a command log.</summary>
public abstract record CommandLogEntry;

/// <summary>A player entered the simulation before the next tick.</summary>
public sealed record PlayerJoined(int PlayerId, Vector3 Spawn) : CommandLogEntry;

/// <summary>A player left the simulation before the next tick.</summary>
public sealed record PlayerLeft(int PlayerId) : CommandLogEntry;

/// <summary>The command a player's pawn was actually given this tick.</summary>
public sealed record CommandApplied(int PlayerId, PlayerCommand Command) : CommandLogEntry;

/// <summary>A tick was simulated with the entries since the previous one.</summary>
public sealed record TickEnded(uint Tick, ulong Hash) : CommandLogEntry;

/// <summary>
/// Writes what a server simulated, so the run can be repeated exactly: <c>OVCL</c>, a version, the tick rate, then
/// tagged entries.
/// </summary>
public sealed class CommandLogWriter : IDisposable
{
    internal const uint Magic = 0x4C43564F; // "OVCL"
    internal const ushort Version = 1;

    private readonly BinaryWriter _writer;

    public CommandLogWriter(Stream stream, int tickRate, bool leaveOpen = false)
    {
        _writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen);
        _writer.Write(Magic);
        _writer.Write(Version);
        _writer.Write(tickRate);
    }

    public void Write(CommandLogEntry entry)
    {
        switch (entry)
        {
            case PlayerJoined joined:
                _writer.Write((byte)1);
                _writer.Write(joined.PlayerId);
                _writer.Write(joined.Spawn.X);
                _writer.Write(joined.Spawn.Y);
                _writer.Write(joined.Spawn.Z);
                break;
            case PlayerLeft left:
                _writer.Write((byte)2);
                _writer.Write(left.PlayerId);
                break;
            case CommandApplied applied:
                _writer.Write((byte)3);
                _writer.Write(applied.PlayerId);
                Span<byte> bytes = stackalloc byte[PlayerCommand.Size];
                applied.Command.Write(bytes);
                _writer.Write(bytes);
                break;
            case TickEnded ended:
                _writer.Write((byte)4);
                _writer.Write(ended.Tick);
                _writer.Write(ended.Hash);
                break;
            default:
                throw new ArgumentException($"Unknown log entry {entry.GetType().Name}.", nameof(entry));
        }
    }

    public void Dispose() => _writer.Dispose();
}

/// <summary>Reads a log written by <see cref="CommandLogWriter"/>.</summary>
public sealed class CommandLogReader : IDisposable
{
    private readonly BinaryReader _reader;

    public CommandLogReader(Stream stream, bool leaveOpen = false)
    {
        _reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen);
        if (_reader.ReadUInt32() != CommandLogWriter.Magic || _reader.ReadUInt16() != CommandLogWriter.Version)
        {
            throw new InvalidDataException("Not a version 1 Overcore command log.");
        }

        TickRate = _reader.ReadInt32();
    }

    public int TickRate { get; }

    /// <summary>
    /// The entries in order. A log cut off mid-entry (a killed server) ends at the last whole one.
    /// </summary>
    public IEnumerable<CommandLogEntry> Read()
    {
        while (TryReadEntry(out CommandLogEntry? entry))
        {
            yield return entry!;
        }
    }

    private bool TryReadEntry(out CommandLogEntry? entry)
    {
        entry = null;
        try
        {
            byte tag = _reader.ReadByte();
            switch (tag)
            {
                case 1:
                    entry = new PlayerJoined(_reader.ReadInt32(),
                        new Vector3(_reader.ReadSingle(), _reader.ReadSingle(), _reader.ReadSingle()));
                    return true;
                case 2:
                    entry = new PlayerLeft(_reader.ReadInt32());
                    return true;
                case 3:
                    int player = _reader.ReadInt32();
                    byte[] bytes = _reader.ReadBytes(PlayerCommand.Size);
                    if (bytes.Length < PlayerCommand.Size) return false;
                    if (!PlayerCommand.TryRead(bytes, out PlayerCommand command))
                    {
                        throw new InvalidDataException("The log holds a malformed command.");
                    }

                    entry = new CommandApplied(player, command);
                    return true;
                case 4:
                    entry = new TickEnded(_reader.ReadUInt32(), _reader.ReadUInt64());
                    return true;
                default:
                    throw new InvalidDataException($"Unknown log entry tag {tag}.");
            }
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    public void Dispose() => _reader.Dispose();
}
