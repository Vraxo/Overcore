using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overcore.Components;

namespace Overcore.Networking;

/// <summary>Publishes an owned object's transform and interpolates snapshots for remote replicas.</summary>
/// <remarks>
/// The server must relay <c>transform</c> JSON messages to relevant clients. Replicas must already exist in the
/// scene with matching <see cref="NetworkObject.NetworkId"/> values. This first implementation is snapshot-based:
/// it does not provide prediction, rollback, lag compensation, interest management, or spawn/despawn replication.
/// </remarks>
public sealed class NetworkTransform : Component
{
    private float _sendAccumulator;
    private Vector3 _targetPosition;
    private Quaternion _targetRotation = Quaternion.Identity;
    private bool _hasSnapshot;

    /// <summary>How often an owner publishes its state, in messages per second.</summary>
    public float SendRate { get; set; } = 20f;

    /// <summary>Exponential smoothing speed for received position and rotation.</summary>
    public float InterpolationSpeed { get; set; } = 12f;

    /// <summary>Replicate position.</summary>
    public bool SyncPosition { get; set; } = true;

    /// <summary>Replicate rotation.</summary>
    public bool SyncRotation { get; set; } = true;

    /// <summary>Reset interpolation to the current pose after a received snapshot.</summary>
    public bool SnapOnFirstSnapshot { get; set; } = true;

    internal JsonObject? TickOwner(float deltaTime, NetworkObject identity)
    {
        if (!identity.IsOwner || GameObject is null) return null;
        float rate = Math.Clamp(SendRate, 1f, 120f);
        _sendAccumulator += Math.Max(0f, deltaTime);
        if (_sendAccumulator < 1f / rate) return null;
        _sendAccumulator %= 1f / rate;

        var message = new JsonObject
        {
            ["type"] = "transform",
            ["id"] = identity.LocalId
        };
        if (SyncPosition)
        {
            Vector3 position = Transform.WorldPosition;
            message["position"] = new JsonObject { ["x"] = position.X, ["y"] = position.Y, ["z"] = position.Z };
        }
        if (SyncRotation)
        {
            Quaternion rotation = Transform.WorldRotation;
            message["rotation"] = new JsonObject
            {
                ["x"] = rotation.X, ["y"] = rotation.Y, ["z"] = rotation.Z, ["w"] = rotation.W
            };
        }
        return message;
    }

    internal bool ReceiveSnapshot(JsonElement message)
    {
        if (GameObject is null) return false;
        if (SyncPosition && TryReadVector3(message, "position", out Vector3 position))
            _targetPosition = position;
        else if (SyncPosition) return false;

        if (SyncRotation && TryReadQuaternion(message, "rotation", out Quaternion rotation))
            _targetRotation = Quaternion.Normalize(rotation);
        else if (SyncRotation) return false;

        if (!_hasSnapshot && SnapOnFirstSnapshot)
        {
            if (SyncPosition) Transform.WorldPosition = _targetPosition;
            if (SyncRotation) Transform.WorldRotation = _targetRotation;
        }
        _hasSnapshot = true;
        return true;
    }

    internal void TickRemote(float deltaTime, NetworkObject identity)
    {
        if (identity.IsOwner || !_hasSnapshot || GameObject is null) return;
        float blend = 1f - MathF.Exp(-Math.Max(0f, InterpolationSpeed) * Math.Max(0f, deltaTime));
        if (SyncPosition)
            Transform.WorldPosition = Vector3.Lerp(Transform.WorldPosition, _targetPosition, blend);
        if (SyncRotation)
            Transform.WorldRotation = Quaternion.Slerp(Transform.WorldRotation, _targetRotation, blend);
    }

    private static bool TryReadVector3(JsonElement parent, string name, out Vector3 value)
    {
        value = default;
        if (!parent.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.Object ||
            !TryReadFinite(element, "x", out float x) || !TryReadFinite(element, "y", out float y) ||
            !TryReadFinite(element, "z", out float z)) return false;
        value = new Vector3(x, y, z);
        return true;
    }

    private static bool TryReadQuaternion(JsonElement parent, string name, out Quaternion value)
    {
        value = Quaternion.Identity;
        if (!parent.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.Object ||
            !TryReadFinite(element, "x", out float x) || !TryReadFinite(element, "y", out float y) ||
            !TryReadFinite(element, "z", out float z) || !TryReadFinite(element, "w", out float w)) return false;
        var candidate = new Quaternion(x, y, z, w);
        if (candidate.LengthSquared() < 1e-8f) return false;
        value = Quaternion.Normalize(candidate);
        return true;
    }

    private static bool TryReadFinite(JsonElement element, string name, out float value)
    {
        value = 0;
        return element.TryGetProperty(name, out JsonElement property) && property.TryGetSingle(out value) &&
               float.IsFinite(value);
    }
}
