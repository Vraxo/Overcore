using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overcore.Core;
using Overcore.Components;

namespace Overcore.Networking;

/// <summary>Connection lifecycle for the built-in WebSocket client.</summary>
public enum NetworkConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Closing
}

/// <summary>
/// A scene-level WebSocket client and message pump. The transport deliberately leaves the game protocol to the
/// project: send JSON messages and handle received JSON on the engine thread. This keeps the engine independent of
/// a particular server framework while providing a small, usable foundation for multiplayer games.
/// </summary>
/// <remarks>
/// This is a client transport, not a dedicated-server host or a complete authoritative rollback/prediction stack.
/// It accepts <c>ws://</c> and <c>wss://</c> endpoints and supports the JSON message shape used by Lootopia's
/// WebSocket server. Calls to <see cref="SendMessageAsync(JsonObject, CancellationToken)"/> are safe from other
/// threads; events are raised from <see cref="Update(float)"/> on the scene thread.
/// </remarks>
public sealed class NetworkManager : Script
{
    private const int ReceiveBufferSize = 8192;
    private const int MaximumMessageBytes = 1_048_576;
    private readonly ConcurrentQueue<string> _received = new();
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _connectionCancellation;

    /// <summary>The active scene's manager, if one is enabled.</summary>
    public static NetworkManager? Instance { get; private set; }

    /// <summary>WebSocket endpoint, for example <c>wss://example.com/play</c>.</summary>
    public string Url { get; set; } = "ws://127.0.0.1:3000/play";

    /// <summary>Name sent with the optional automatic join message.</summary>
    public string PlayerName { get; set; } = "PLAYER";

    /// <summary>Lootopia-compatible playlist sent when <see cref="AutoJoin"/> is enabled.</summary>
    public string Playlist { get; set; } = "solo";

    /// <summary>Lootopia-compatible build-mode flag sent when <see cref="AutoJoin"/> is enabled.</summary>
    public bool BuildMode { get; set; }

    /// <summary>Automatically send a join request after the WebSocket opens.</summary>
    public bool AutoJoin { get; set; } = true;

    /// <summary>Current transport state.</summary>
    public NetworkConnectionState State { get; private set; } = NetworkConnectionState.Disconnected;

    /// <summary>Server-assigned client identity, populated by a Lootopia-style <c>welcome</c> message.</summary>
    public string ClientId { get; private set; } = string.Empty;

    /// <summary>Raised on the scene thread after the WebSocket handshake succeeds.</summary>
    public event Action? Connected;

    /// <summary>Raised on the scene thread after a connection closes or fails.</summary>
    public event Action<string>? Disconnected;

    /// <summary>Raised on the scene thread for each valid JSON object received.</summary>
    public event Action<JsonElement>? MessageReceived;

    /// <summary>Raised on the scene thread for transport errors.</summary>
    public event Action<string>? Error;

    public override void OnEnable()
    {
        if (Instance is not null && Instance != this)
            throw new InvalidOperationException("Only one active NetworkManager is supported per process.");
        Instance = this;
    }

    public override void OnDisable()
    {
        if (Instance == this) Instance = null;
        Disconnect();
    }

    /// <summary>Begin connecting without blocking the scene lifecycle.</summary>
    public void Connect() => _ = ConnectSafelyAsync();

    private async Task ConnectSafelyAsync()
    {
        try { await ConnectAsync().ConfigureAwait(false); }
        catch (Exception exception) { _errors.Enqueue(exception.Message); }
    }

    /// <summary>Connect to <see cref="Url"/> and optionally send the project's join message.</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (State != NetworkConnectionState.Disconnected)
            throw new InvalidOperationException("NetworkManager must be disconnected before connecting.");
        if (!Uri.TryCreate(Url, UriKind.Absolute, out Uri? endpoint) ||
            (endpoint.Scheme != "ws" && endpoint.Scheme != "wss"))
            throw new InvalidOperationException("NetworkManager.Url must be an absolute ws:// or wss:// URL.");

        _connectionCancellation?.Dispose();
        _connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = _connectionCancellation.Token;
        var socket = new ClientWebSocket();
        _socket = socket;
        ClientId = string.Empty;
        State = NetworkConnectionState.Connecting;
        try
        {
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            State = NetworkConnectionState.Connected;
            if (AutoJoin)
            {
                await SendMessageAsync(new JsonObject
                {
                    ["type"] = "join",
                    ["name"] = PlayerName,
                    ["playlist"] = Playlist,
                    ["build"] = BuildMode
                }, token).ConfigureAwait(false);
            }
            _received.Enqueue("{\"type\":\"__overcore_connected\"}");
            _ = ReceiveLoopAsync(socket, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            socket.Dispose();
            if (ReferenceEquals(_socket, socket)) _socket = null;
            State = NetworkConnectionState.Disconnected;
            throw;
        }
        catch (Exception exception)
        {
            socket.Dispose();
            if (ReferenceEquals(_socket, socket)) _socket = null;
            State = NetworkConnectionState.Disconnected;
            throw;
        }
    }

    /// <summary>Close the connection. Safe to call more than once.</summary>
    public void Disconnect()
    {
        ClientWebSocket? socket = _socket;
        if (socket is null) return;
        State = NetworkConnectionState.Closing;
        _connectionCancellation?.Cancel();
        _ = CloseSocketAsync(socket);
    }

    /// <summary>Send a JSON message object. The send is serialized with other concurrent sends.</summary>
    public async Task SendMessageAsync(JsonObject message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ClientWebSocket? socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
            throw new InvalidOperationException("NetworkManager is not connected.");

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (socket.State != WebSocketState.Open)
                throw new InvalidOperationException("NetworkManager is not connected.");
            await socket.SendAsync(new ReadOnlyMemory<byte>(payload), WebSocketMessageType.Text, true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Convenience overload for anonymous objects and serializable DTOs.</summary>
    public Task SendMessageAsync<T>(T message, CancellationToken cancellationToken = default) =>
        SendMessageAsync(JsonSerializer.SerializeToNode(message) as JsonObject
            ?? throw new ArgumentException("A network message must serialize to a JSON object.", nameof(message)), cancellationToken);

    /// <summary>Dispatch queued network messages and transport events on the scene thread.</summary>
    public override void Update(float deltaTime)
    {
        while (_errors.TryDequeue(out string? error)) Error?.Invoke(error);
        while (_received.TryDequeue(out string? json))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Error?.Invoke("Received a JSON message that was not an object.");
                    continue;
                }
                if (root.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String)
                {
                    string? messageType = type.GetString();
                    if (messageType == "__overcore_connected")
                    {
                        Connected?.Invoke();
                        continue;
                    }
                    if (messageType == "__overcore_disconnected")
                    {
                        Disconnected?.Invoke("Connection closed.");
                        continue;
                    }
                    if (messageType == "welcome" && root.TryGetProperty("id", out JsonElement id) &&
                        id.ValueKind == JsonValueKind.String)
                        ClientId = id.GetString() ?? string.Empty;
                    if (messageType == "transform") ApplyTransformSnapshot(root);
                }
                MessageReceived?.Invoke(root.Clone());
            }
            catch (JsonException exception)
            {
                Error?.Invoke($"Received invalid JSON: {exception.Message}");
            }
        }

        Scene? scene = GameObject?.scene;
        if (scene is null) return;
        foreach (GameObject sceneObject in scene.GameObjects)
        {
            NetworkObject? identity = sceneObject.GetComponent<NetworkObject>();
            NetworkTransform? networkTransform = sceneObject.GetComponent<NetworkTransform>();
            if (identity is null || networkTransform is null || !networkTransform.IsActive) continue;
            if (identity.IsOwner && State == NetworkConnectionState.Connected)
            {
                JsonObject? message = networkTransform.TickOwner(deltaTime, identity);
                if (message is not null) _ = SendWithoutThrowingAsync(message);
            }
            else
            {
                networkTransform.TickRemote(deltaTime, identity);
            }
        }
    }

    public override void OnDestroy()
    {
        Disconnect();
        _connectionCancellation?.Dispose();
        base.OnDestroy();
    }

    private void ApplyTransformSnapshot(JsonElement message)
    {
        if (!message.TryGetProperty("id", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.String)
            return;
        string id = idElement.GetString() ?? string.Empty;
        if (id.Length == 0 || GameObject?.scene is not { } scene) return;
        foreach (GameObject sceneObject in scene.GameObjects)
        {
            NetworkObject? identity = sceneObject.GetComponent<NetworkObject>();
            NetworkTransform? networkTransform = sceneObject.GetComponent<NetworkTransform>();
            if (identity is null || networkTransform is null || identity.IsOwner || identity.LocalId != id) continue;
            networkTransform.ReceiveSnapshot(message);
        }
    }

    private async Task SendWithoutThrowingAsync(JsonObject message)
    {
        try { await SendMessageAsync(message).ConfigureAwait(false); }
        catch (Exception exception) { _errors.Enqueue(exception.Message); }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[ReceiveBufferSize];
        try
        {
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new Memory<byte>(buffer), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    if (result.MessageType != WebSocketMessageType.Text)
                        throw new InvalidDataException("Only text JSON WebSocket messages are supported.");
                    if (message.Length + result.Count > MaximumMessageBytes)
                        throw new InvalidDataException($"WebSocket message exceeded the {MaximumMessageBytes} byte limit.");
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                _received.Enqueue(Encoding.UTF8.GetString(message.GetBuffer(), 0, checked((int)message.Length)));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (WebSocketException exception)
        {
            _errors.Enqueue(exception.Message);
        }
        catch (Exception exception)
        {
            _errors.Enqueue(exception.Message);
        }
        finally
        {
            if (ReferenceEquals(_socket, socket))
            {
                _socket = null;
                State = NetworkConnectionState.Disconnected;
                _received.Enqueue("{\"type\":\"__overcore_disconnected\"}");
            }
            socket.Dispose();
        }
    }

    private async Task CloseSocketAsync(ClientWebSocket socket)
    {
        try
        {
            if (socket.State == WebSocketState.Open)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", CancellationToken.None)
                    .ConfigureAwait(false);
        }
        catch (WebSocketException exception) { _errors.Enqueue(exception.Message); }
        catch (ObjectDisposedException) { }
        finally
        {
            socket.Dispose();
            if (ReferenceEquals(_socket, socket))
            {
                _socket = null;
                State = NetworkConnectionState.Disconnected;
                _received.Enqueue("{\"type\":\"__overcore_disconnected\"}");
            }
        }
    }
}
