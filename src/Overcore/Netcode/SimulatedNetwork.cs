using System.Net;

namespace Overcore.Netcode;

/// <summary>
/// A network inside the process with chosen delay and loss, for testing netcode. Time passes only when
/// <see cref="Advance"/> is called, and a seed decides which datagrams are lost, so runs repeat.
/// </summary>
public sealed class SimulatedNetwork(int seed = 1)
{
    private sealed record Datagram(double Due, IPEndPoint From, byte[] Data);

    private readonly Random _random = new(seed);
    private readonly Dictionary<IPEndPoint, List<Datagram>> _inboxes = [];

    /// <summary>One-way delay in seconds.</summary>
    public double Latency { get; set; }

    /// <summary>Up to this many seconds are added to each delay at random, so datagrams can overtake each other.</summary>
    public double Jitter { get; set; }

    /// <summary>The share of datagrams that never arrive, 0 to 1.</summary>
    public double Loss { get; set; }

    /// <summary>The network's clock, in seconds.</summary>
    public double Time { get; private set; }

    public void Advance(double seconds) => Time += seconds;

    /// <summary>A transport reachable at 127.0.0.1:<paramref name="port"/> within this network.</summary>
    public IDatagramTransport Open(int port)
    {
        IPEndPoint address = new(IPAddress.Loopback, port);
        if (!_inboxes.TryAdd(address, []))
        {
            throw new InvalidOperationException($"Port {port} is already open.");
        }

        return new Port(this, address);
    }

    private sealed class Port(SimulatedNetwork network, IPEndPoint address) : IDatagramTransport
    {
        public void Send(IPEndPoint to, ReadOnlySpan<byte> data)
        {
            if (network._random.NextDouble() < network.Loss) return;
            if (!network._inboxes.TryGetValue(to, out List<Datagram>? inbox)) return;

            double due = network.Time + network.Latency + (network._random.NextDouble() * network.Jitter);
            inbox.Add(new Datagram(due, address, data.ToArray()));
        }

        public bool TryReceive(Span<byte> buffer, out int length, out IPEndPoint from)
        {
            if (network._inboxes.TryGetValue(address, out List<Datagram>? inbox))
            {
                int next = -1;
                for (int i = 0; i < inbox.Count; i++)
                {
                    if (inbox[i].Due <= network.Time && (next < 0 || inbox[i].Due < inbox[next].Due)) next = i;
                }

                if (next >= 0)
                {
                    Datagram datagram = inbox[next];
                    inbox.RemoveAt(next);
                    length = Math.Min(datagram.Data.Length, buffer.Length);
                    datagram.Data.AsSpan(0, length).CopyTo(buffer);
                    from = datagram.From;
                    return true;
                }
            }

            length = 0;
            from = new IPEndPoint(IPAddress.None, 0);
            return false;
        }

        public void Dispose() => network._inboxes.Remove(address);
    }
}
