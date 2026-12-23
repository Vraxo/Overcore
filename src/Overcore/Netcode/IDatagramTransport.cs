using System.Net;

namespace Overcore.Netcode;

/// <summary>Unreliable, unordered datagrams: what <see cref="GameServer"/> and <see cref="GameClient"/> talk over.</summary>
public interface IDatagramTransport : IDisposable
{
    /// <summary>Sends without any guarantee of arrival.</summary>
    void Send(IPEndPoint to, ReadOnlySpan<byte> data);

    /// <summary>Takes the next datagram that has arrived, without waiting. False when there is none.</summary>
    bool TryReceive(Span<byte> buffer, out int length, out IPEndPoint from);
}
