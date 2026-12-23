using System.Buffers.Binary;
using System.Numerics;

namespace Overcore.Netcode;

/// <summary>The buttons of one <see cref="PlayerCommand"/>.</summary>
[Flags]
public enum PlayerButtons : ushort
{
    None = 0,
    Jump = 1 << 0,
    Crouch = 1 << 1,
    Sprint = 1 << 2,
    Aim = 1 << 3,
    Fire = 1 << 4,
    Reload = 1 << 5,
    Use = 1 << 6,
    Weapon1 = 1 << 7,
    Weapon2 = 1 << 8,
    Weapon3 = 1 << 9,

    /// <summary>Buttons that mean "pressed on this tick", as opposed to "held during it".</summary>
    Presses = Jump | Crouch | Reload | Use | Weapon1 | Weapon2 | Weapon3,
}

/// <summary>
/// What one player wants to do during one simulation tick. A command carries intent only — never a position — so a
/// server that simulates commands does not have to believe anything a client says about where it is.
/// </summary>
/// <param name="Tick">The sender's sequence number, one per tick.</param>
/// <param name="MoveX">Strafe, -127 (left) to 127 (right).</param>
/// <param name="MoveY">Forward, -127 (back) to 127 (forward).</param>
/// <param name="Yaw">Look heading in radians.</param>
/// <param name="Pitch">Look elevation in radians, up positive.</param>
/// <param name="Buttons">Held and pressed buttons.</param>
/// <param name="ViewTick">The server tick the sender was drawing other players at, or 0 if it was not.</param>
/// <param name="ViewFraction">How far past <paramref name="ViewTick"/>, in 256ths of a tick.</param>
public readonly record struct PlayerCommand(
    uint Tick, sbyte MoveX, sbyte MoveY, float Yaw, float Pitch, PlayerButtons Buttons,
    uint ViewTick = 0, byte ViewFraction = 0)
{
    /// <summary>Encoded size in bytes.</summary>
    public const int Size = 21;

    /// <summary>The steepest look elevation a command may carry.</summary>
    public const float MaxPitch = 1.35f;

    private const float AxisScale = 127f;

    /// <summary><see cref="ViewTick"/> and <see cref="ViewFraction"/> together.</summary>
    public double ViewTime => ViewTick + (ViewFraction / 256.0);

    /// <summary>The move stick: X right, Y forward, each in [-1, 1].</summary>
    public Vector2 Move => new(Math.Max(MoveX, (sbyte)-127) / AxisScale, Math.Max(MoveY, (sbyte)-127) / AxisScale);

    /// <summary>Quantizes a [-1, 1] axis, so both ends of a connection simulate the very same number.</summary>
    public static sbyte Axis(float value) =>
        float.IsFinite(value) ? (sbyte)MathF.Round(Math.Clamp(value, -1f, 1f) * AxisScale) : (sbyte)0;

    public bool Has(PlayerButtons button) => (Buttons & button) != 0;

    /// <summary>The same intent with the one-shot presses removed: what "still holding" looks like.</summary>
    public PlayerCommand WithoutPresses() => this with { Buttons = Buttons & ~PlayerButtons.Presses };

    public void Write(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, Tick);
        destination[4] = (byte)MoveX;
        destination[5] = (byte)MoveY;
        BinaryPrimitives.WriteSingleLittleEndian(destination[6..], Yaw);
        BinaryPrimitives.WriteSingleLittleEndian(destination[10..], Pitch);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[14..], (ushort)Buttons);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..], ViewTick);
        destination[20] = ViewFraction;
    }

    /// <summary>
    /// Decodes bytes from an untrusted sender. Short input and non-finite angles are refused; pitch is clamped.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> source, out PlayerCommand command)
    {
        command = default;
        if (source.Length < Size) return false;

        float yaw = BinaryPrimitives.ReadSingleLittleEndian(source[6..]);
        float pitch = BinaryPrimitives.ReadSingleLittleEndian(source[10..]);
        if (!float.IsFinite(yaw) || !float.IsFinite(pitch)) return false;

        command = new PlayerCommand(
            BinaryPrimitives.ReadUInt32LittleEndian(source),
            (sbyte)source[4],
            (sbyte)source[5],
            yaw,
            Math.Clamp(pitch, -MaxPitch, MaxPitch),
            (PlayerButtons)BinaryPrimitives.ReadUInt16LittleEndian(source[14..]),
            BinaryPrimitives.ReadUInt32LittleEndian(source[16..]),
            source[20]);
        return true;
    }
}
