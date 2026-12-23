using System.Net;
using System.Net.Sockets;

namespace Overcore.Netcode;

/// <summary>A non-blocking IPv4 UDP socket.</summary>
public sealed class UdpTransport : IDatagramTransport
{
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

    /// <param name="port">The port to listen on, or 0 for any free one.</param>
    public UdpTransport(int port = 0)
    {
        try
        {
            _socket.Bind(new IPEndPoint(IPAddress.Any, port));
            _socket.Blocking = false;
            // Room for a tick's worth of datagrams from a hundred clients, and a few late ticks besides.
            _socket.ReceiveBufferSize = 1 << 20;
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    /// <summary>The port the socket ended up on.</summary>
    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    /// <summary>Reads "host:port", resolving the host to an IPv4 address.</summary>
    public static IPEndPoint Resolve(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        int colon = address.LastIndexOf(':');
        if (colon <= 0 || !ushort.TryParse(address[(colon + 1)..], out ushort port) || port == 0)
        {
            throw new ArgumentException($"'{address}' is not a host:port address.");
        }

        try
        {
            IPAddress ip = Dns.GetHostAddresses(address[..colon], AddressFamily.InterNetwork).FirstOrDefault()
                ?? throw new ArgumentException($"'{address[..colon]}' has no IPv4 address.");
            return new IPEndPoint(ip, port);
        }
        catch (SocketException exception)
        {
            throw new ArgumentException($"Could not resolve '{address[..colon]}': {exception.Message}");
        }
    }

    public void Send(IPEndPoint to, ReadOnlySpan<byte> data)
    {
        try
        {
            _socket.SendTo(data, SocketFlags.None, to);
        }
        catch (SocketException)
        {
            // A datagram that cannot be sent is a lost datagram, which the protocol already lives with.
        }
    }

    public bool TryReceive(Span<byte> buffer, out int length, out IPEndPoint from)
    {
        // Bounded, so that a run of errors cannot hold the caller here.
        for (int attempt = 0; attempt < 16; attempt++)
        {
            if (_socket.Available == 0) break;

            try
            {
                EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                length = _socket.ReceiveFrom(buffer, SocketFlags.None, ref sender);
                from = (IPEndPoint)sender;
                return true;
            }
            catch (SocketException)
            {
                // An oversized datagram, or (on Windows) the echo of one sent to a closed port. Try the next.
            }
        }

        length = 0;
        from = new IPEndPoint(IPAddress.None, 0);
        return false;
    }

    public void Dispose() => _socket.Dispose();
}
