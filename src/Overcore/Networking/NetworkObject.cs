using Overcore.Components;

namespace Overcore.Networking;

/// <summary>Network identity and ownership for a scene object.</summary>
/// <remarks>
/// Assign the same <see cref="NetworkId"/> on the server and every client replica. This component does not spawn
/// objects; your session/server code creates the replica and sets its identity. <see cref="IsOwner"/> determines
/// which peer is allowed to publish the object's transform.
/// </remarks>
public sealed class NetworkObject : Component
{
    /// <summary>Server-assigned identity shared by every replica of this object.</summary>
    public string NetworkId { get; set; } = string.Empty;

    /// <summary>True on the peer that owns and publishes this object.</summary>
    public bool IsOwner { get; set; }

    /// <summary>Convenience identity for a local-only object before a server assigns its network ID.</summary>
    public string LocalId => string.IsNullOrWhiteSpace(NetworkId)
        ? GameObject?.Id.ToString("N") ?? string.Empty
        : NetworkId;
}
