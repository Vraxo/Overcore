using System.Text.Json;
using System.Text.Json.Nodes;

namespace Overcore.Networking;

/// <summary>
/// One player as Lootopia's server reports it in a roster (<c>players</c> message) or seeds it in
/// the <c>welcome</c> message. Angles are Lootopia's own convention: <c>yaw</c> is the aim
/// (camera) yaw, <c>face</c> the body yaw, both measured so forward is
/// <c>(sin yaw, 0, cos yaw)</c>; <c>pitch</c> is aim elevation in radians. <see cref="Dir"/> is
/// the 8-way movement sector relative to facing (0 = forward, clockwise 45° steps) from
/// Lootopia's <c>movement.ts</c>. Missing wire fields take the same defaults the Lootopia client
/// applies (<c>??</c> fallbacks in <c>peers.ts</c>): numbers zero, flags false.
/// </summary>
public sealed class LootopiaPeerState
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    public float Yaw { get; set; }

    public float Pitch { get; set; }

    public float Face { get; set; }

    public float Speed { get; set; }

    public bool Crouched { get; set; }

    public int Dir { get; set; }

    public bool Sliding { get; set; }

    public bool Aiming { get; set; }

    public bool Airborne { get; set; }

    public int Weapon { get; set; }

    public float Health { get; set; }

    public bool Alive { get; set; } = true;
}

/// <summary>The first server message after a join: who we are, and who was already in the room (partial states).</summary>
public sealed record LootopiaWelcome(string Id, string Room, int PlayerCount, IReadOnlyList<LootopiaPeerState> Peers);

/// <summary>Server-adjudicated damage to a player (a hit, or a storm tick with <c>Source == "storm"</c>).</summary>
public sealed record LootopiaDamage(
    string Self,
    string Target,
    float Amount,
    float Health,
    float Shield,
    bool Eliminated,
    string AttackerId,
    string Source);

/// <summary>A peer's accepted shot, relayed to the room: where it came from and where it was aimed.</summary>
public sealed record LootopiaPlayerShot(string Id, float X, float Z, float Yaw, float Pitch, int Weapon);

/// <summary>Confirmation that the local player eliminated <see cref="Name"/>.</summary>
public sealed record LootopiaElimination(string Self, string Killer, string Name);

/// <summary>
/// Lootopia's wire schema, both directions: parsing the server's messages (<c>welcome</c>,
/// <c>players</c>, <c>player-shot</c>, <c>damage</c>, <c>elimination</c>, <c>victory</c>,
/// <c>notice</c>) with the reference client's tolerance for missing fields, and building the
/// client's (<c>state</c>, <c>shoot</c>, <c>ready</c>) byte-for-byte as Lootopia's <c>peers.ts</c>
/// and <c>combat</c> send them. The server is authoritative for health, shield, storm damage and
/// hit validation; this type only speaks its language.
/// </summary>
public static class LootopiaProtocol
{
    // ------------------------------------------------------------------ parsing (server -> client)

    public static bool TryParseWelcome(JsonElement message, out LootopiaWelcome welcome)
    {
        welcome = null!;
        if (!IsType(message, "welcome") || !TryGetString(message, "id", out string id))
        {
            return false;
        }

        welcome = new LootopiaWelcome(
            id,
            GetStringOr(message, "room", string.Empty),
            GetIntOr(message, "playerCount", 0),
            ParsePeers(message));
        return true;
    }

    /// <summary>Parses a <c>players</c> roster broadcast into full peer states.</summary>
    public static bool TryParseRoster(JsonElement message, out IReadOnlyList<LootopiaPeerState> peers)
    {
        peers = [];
        if (!IsType(message, "players"))
        {
            return false;
        }

        peers = ParsePeers(message);
        return true;
    }

    public static bool TryParsePlayerShot(JsonElement message, out LootopiaPlayerShot shot)
    {
        shot = null!;
        if (!IsType(message, "player-shot"))
        {
            return false;
        }

        shot = new LootopiaPlayerShot(
            GetStringOr(message, "id", string.Empty),
            GetFloatOr(message, "x", 0f),
            GetFloatOr(message, "z", 0f),
            GetFloatOr(message, "yaw", 0f),
            GetFloatOr(message, "pitch", 0f),
            GetIntOr(message, "weapon", 0));
        return true;
    }

    public static bool TryParseDamage(JsonElement message, out LootopiaDamage damage)
    {
        damage = null!;
        if (!IsType(message, "damage"))
        {
            return false;
        }

        damage = new LootopiaDamage(
            GetStringOr(message, "self", string.Empty),
            GetStringOr(message, "target", string.Empty),
            GetFloatOr(message, "amount", 0f),
            GetFloatOr(message, "health", 0f),
            GetFloatOr(message, "shield", 0f),
            GetBoolOr(message, "eliminated", false),
            GetStringOr(message, "attacker", string.Empty),
            GetStringOr(message, "source", string.Empty));
        return true;
    }

    public static bool TryParseElimination(JsonElement message, out LootopiaElimination elimination)
    {
        elimination = null!;
        if (!IsType(message, "elimination"))
        {
            return false;
        }

        elimination = new LootopiaElimination(
            GetStringOr(message, "self", string.Empty),
            GetStringOr(message, "killer", string.Empty),
            GetStringOr(message, "name", string.Empty));
        return true;
    }

    /// <summary>Reads the winning player's id from a <c>victory</c> message.</summary>
    public static bool TryParseVictory(JsonElement message, out string selfId)
    {
        selfId = string.Empty;
        if (!IsType(message, "victory"))
        {
            return false;
        }

        selfId = GetStringOr(message, "self", string.Empty);
        return true;
    }

    public static bool TryParseNotice(JsonElement message, out string notice)
    {
        notice = string.Empty;
        if (!IsType(message, "notice"))
        {
            return false;
        }

        notice = GetStringOr(message, "message", string.Empty);
        return true;
    }

    // ------------------------------------------------------------------ building (client -> server)

    /// <summary>
    /// The <c>state</c> packet Lootopia's <c>sendPlayerState</c> sends about eleven times a
    /// second. Angles are Lootopia-convention radians (see <see cref="LootopiaPeerState"/>).
    /// </summary>
    public static JsonObject BuildState(LootopiaLocalState state) => new()
    {
        ["type"] = "state",
        ["x"] = state.X,
        ["y"] = state.Y,
        ["z"] = state.Z,
        ["yaw"] = state.Yaw,
        ["pitch"] = state.Pitch,
        ["face"] = state.Face,
        ["speed"] = state.Speed,
        ["crouched"] = state.Crouched,
        ["dir"] = state.Dir,
        ["sliding"] = state.Sliding,
        ["aiming"] = state.Aiming,
        ["airborne"] = state.Airborne,
        ["weapon"] = state.Weapon,
        ["health"] = state.Health,
        ["alive"] = state.Alive,
    };

    /// <summary>A shot claim: the server rate-limits, ray-tests against its roster, and adjudicates damage.</summary>
    public static JsonObject BuildShoot(int weapon, float yaw, float pitch) => new()
    {
        ["type"] = "shoot",
        ["weapon"] = weapon,
        ["yaw"] = yaw,
        ["pitch"] = pitch,
    };

    public static JsonObject BuildReady() => new() { ["type"] = "ready" };

    // ------------------------------------------------------------------ tolerant field reads

    private static bool IsType(JsonElement message, string type) =>
        message.ValueKind == JsonValueKind.Object
        && message.TryGetProperty("type", out JsonElement element)
        && element.ValueKind == JsonValueKind.String
        && element.GetString() == type;

    private static IReadOnlyList<LootopiaPeerState> ParsePeers(JsonElement message)
    {
        List<LootopiaPeerState> peers = [];
        if (!message.TryGetProperty("peers", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return peers;
        }

        foreach (JsonElement element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            float yaw = GetFloatOr(element, "yaw", 0f);
            peers.Add(new LootopiaPeerState
            {
                Id = GetStringOr(element, "id", string.Empty),
                Name = GetStringOr(element, "name", string.Empty),
                X = GetFloatOr(element, "x", 0f),
                Y = GetFloatOr(element, "y", 0f),
                Z = GetFloatOr(element, "z", 0f),
                Yaw = yaw,
                Pitch = GetFloatOr(element, "pitch", 0f),
                Face = GetFloatOr(element, "face", yaw),
                Speed = GetFloatOr(element, "speed", 0f),
                Crouched = GetBoolOr(element, "crouched", false),
                Dir = GetIntOr(element, "dir", 0),
                Sliding = GetBoolOr(element, "sliding", false),
                Aiming = GetBoolOr(element, "aiming", false),
                Airborne = GetBoolOr(element, "airborne", false),
                Weapon = GetIntOr(element, "weapon", 0),
                Health = GetFloatOr(element, "health", 0f),
                Alive = GetBoolOr(element, "alive", true),
            });
        }

        return peers;
    }

    private static bool TryGetString(JsonElement message, string name, out string value)
    {
        value = string.Empty;
        if (message.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? string.Empty;
            return true;
        }

        return false;
    }

    private static string GetStringOr(JsonElement message, string name, string fallback) =>
        TryGetString(message, name, out string value) ? value : fallback;

    private static float GetFloatOr(JsonElement message, string name, float fallback) =>
        message.TryGetProperty(name, out JsonElement element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetSingle(out float value)
        && float.IsFinite(value)
            ? value
            : fallback;

    private static int GetIntOr(JsonElement message, string name, int fallback) =>
        message.TryGetProperty(name, out JsonElement element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out int value)
            ? value
            : fallback;

    private static bool GetBoolOr(JsonElement message, string name, bool fallback) =>
        message.TryGetProperty(name, out JsonElement element)
        && (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False)
            ? element.GetBoolean()
            : fallback;
}

/// <summary>Everything the local player reports in a <c>state</c> packet, in Lootopia conventions.</summary>
public sealed class LootopiaLocalState
{
    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    /// <summary>Aim (camera) yaw, Lootopia convention: forward is <c>(sin yaw, 0, cos yaw)</c>.</summary>
    public float Yaw { get; set; }

    /// <summary>Aim elevation in radians, positive looking up.</summary>
    public float Pitch { get; set; }

    /// <summary>Body facing yaw, wrapped to [−π, π] exactly as Lootopia wraps it.</summary>
    public float Face { get; set; }

    public float Speed { get; set; }

    public bool Crouched { get; set; }

    /// <summary>The 8-way movement sector relative to facing; see <see cref="LootopiaAngles.SectorFromVelocity"/>.</summary>
    public int Dir { get; set; }

    public bool Sliding { get; set; }

    public bool Aiming { get; set; }

    public bool Airborne { get; set; }

    public int Weapon { get; set; }

    public float Health { get; set; } = 100f;

    public bool Alive { get; set; } = true;
}

/// <summary>
/// The angle arithmetic both clients share: wrapping, Lootopia's movement sector from a velocity
/// (<c>movement.ts</c>), the sector back to a blend-space direction, and the critically damped
/// shortest-arc smoothing (<c>math.ts</c>'s <c>smoothDampAngle</c>, the Unity SmoothDamp form)
/// that ghosts peers toward their networked facing.
/// </summary>
public static class LootopiaAngles
{
    public static float WrapAngle(float angle) => MathF.Atan2(MathF.Sin(angle), MathF.Cos(angle));

    /// <summary>
    /// The 8-way movement sector of a velocity relative to an aim yaw: 0 forward, then clockwise
    /// in 45° steps (Lootopia's <c>moveSector</c>). The velocity is the X/Z pair in world space.
    /// </summary>
    public static int SectorFromVelocity(float velocityX, float velocityZ, float yaw)
    {
        float forwardX = MathF.Sin(yaw), forwardZ = MathF.Cos(yaw);
        float rightX = -MathF.Cos(yaw), rightZ = MathF.Sin(yaw);
        float relative = MathF.Atan2(
            (velocityX * rightX) + (velocityZ * rightZ),
            (velocityX * forwardX) + (velocityZ * forwardZ));
        // Math.round in JS rounds halves toward +∞; Floor(x + 0.5) is that, Math.Round is not.
        int sector = (int)MathF.Floor((relative / (MathF.PI / 4f)) + 0.5f);
        return ((sector % 8) + 8) % 8;
    }

    /// <summary>
    /// A sector as a blend-space direction: x is the rightward component, y the forward one, so
    /// sector 0 is (0, 1), 2 is (1, 0), 4 is (0, −1) — the ring positions a directional
    /// BlendTree2D carries its clips at.
    /// </summary>
    public static (float X, float Y) DirectionFromSector(int sector)
    {
        float angle = (sector & 7) * (MathF.PI / 4f);
        return (MathF.Sin(angle), MathF.Cos(angle));
    }

    /// <summary>
    /// Critically damped shortest-arc approach (Unity's SmoothDamp), with the velocity carried
    /// across calls: no overshoot, no surge-and-creep. Mirrors Lootopia's <c>smoothDampAngle</c>.
    /// </summary>
    public static float SmoothDampAngle(
        float current,
        float target,
        ref float velocity,
        float smoothTime,
        float deltaTime)
    {
        float adjustedTarget = current + WrapAngle(target - current);
        float omega = 2f / MathF.Max(smoothTime, 0.0001f);
        float x = omega * deltaTime;
        float exp = 1f / (1f + x + (0.48f * x * x) + (0.235f * x * x * x));
        float change = current - adjustedTarget;
        float temp = (velocity + (omega * change)) * deltaTime;
        float newVelocity = (velocity - (omega * temp)) * exp;
        float angle = adjustedTarget + ((change + temp) * exp);

        // Clamp any numerical overshoot past the target, as Lootopia does.
        if ((adjustedTarget - current) * (angle - adjustedTarget) > 0f)
        {
            velocity = 0f;
            return adjustedTarget;
        }

        velocity = newVelocity;
        return angle;
    }
}
