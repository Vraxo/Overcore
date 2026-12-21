using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

public sealed class NetworkLayerTests
{
    [Fact]
    public void NetworkComponents_AppearInAddComponentCatalog()
    {
        ComponentCatalog.Find("Network Manager")!.ComponentType.Should().Be(typeof(NetworkManager));
        ComponentCatalog.Find("Network Object")!.ComponentType.Should().Be(typeof(NetworkObject));
        ComponentCatalog.Find("Network Transform")!.ComponentType.Should().Be(typeof(NetworkTransform));
    }

    [Fact]
    public void NetworkObject_LocalIdUsesServerIdWhenPresentAndStableGameObjectIdOtherwise()
    {
        GameObject gameObject = new("Remote Player");
        NetworkObject identity = gameObject.AddComponent(new NetworkObject());

        identity.LocalId.Should().Be(gameObject.Id.ToString("N"));
        identity.NetworkId = "server-player-42";
        identity.LocalId.Should().Be("server-player-42");
    }

    [Fact]
    public async Task ConnectAsync_RejectsNonWebSocketEndpointsBeforeConnecting()
    {
        NetworkManager manager = new() { Url = "https://example.test/play" };

        Func<Task> connect = () => manager.ConnectAsync();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(connect);
        exception.Message.Should().Contain("ws:// or wss://");
        manager.State.Should().Be(NetworkConnectionState.Disconnected);
    }
}
