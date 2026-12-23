using System.Diagnostics;
using System.Net;

namespace Overcore.Netcode;

/// <summary>
/// Makes a real transport behave like a worse connection, to try a game at a chosen ping on one machine. Half the
/// added round trip and the loss apply in each direction. Delayed datagrams move when <see cref="TryReceive"/> is
/// called, so keep calling it.
/// </summary>
public sealed class LaggedTransport(IDatagramTransport inner, TimeSpan roundTrip, double loss) : IDatagramTransport
{
    private readonly long _delay = (long)(roundTrip.TotalSeconds / 2 * Stopwatch.Frequency);
    private readonly Queue<(long Due, IPEndPoint To, byte[] Data)> _outgoing = new();
    private readonly Queue<(long Due, IPEndPoint From, byte[] Data)> _incoming = new();
    private readonly byte[] _buffer = new byte[NetProtocol.MaxDatagram];
    private readonly Random _random = new();

    public void Send(IPEndPoint to, ReadOnlySpan<byte> data)
    {
        if (_random.NextDouble() >= loss) _outgoing.Enqueue((Stopwatch.GetTimestamp() + _delay, to, data.ToArray()));
        Flush();
    }

    public bool TryReceive(Span<byte> buffer, out int length, out IPEndPoint from)
    {
        Flush();
        while (inner.TryReceive(_buffer, out int arrived, out IPEndPoint sender))
        {
            if (_random.NextDouble() >= loss)
            {
                _incoming.Enqueue((Stopwatch.GetTimestamp() + _delay, sender, _buffer[..arrived]));
            }
        }

        if (_incoming.TryPeek(out var next) && next.Due <= Stopwatch.GetTimestamp())
        {
            _incoming.Dequeue();
            length = Math.Min(next.Data.Length, buffer.Length);
            next.Data.AsSpan(0, length).CopyTo(buffer);
            from = next.From;
            return true;
        }

        length = 0;
        from = new IPEndPoint(IPAddress.None, 0);
        return false;
    }

    public void Dispose() => inner.Dispose();

    private void Flush()
    {
        while (_outgoing.TryPeek(out var next) && next.Due <= Stopwatch.GetTimestamp())
        {
            _outgoing.Dequeue();
            inner.Send(next.To, next.Data);
        }
    }
}
