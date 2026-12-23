using System.Buffers.Binary;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// A Lootopia player as it travels in a snapshot. Everyone is told just enough to draw each player, compactly
/// because there may be many; only the player themselves is told everything, exactly enough to resume from.
/// </summary>
public static class LootopiaStateCodec
{
    /// <summary>Encoded size in bytes of what everyone is told.</summary>
    public const int Size = 13;

    /// <summary>Encoded size in bytes of what only the player is told.</summary>
    public const int OwnerSize = 65;

    private const float Centimetres = 100f;
    private const float PitchScale = short.MaxValue / (MathF.PI / 2f);

    public static int Write(
        in LootopiaMovementState state, float yaw, Span<byte> destination, float pitch = 0f, byte shots = 0)
    {
        BinaryPrimitives.WriteInt16LittleEndian(destination, Quantize(state.Position.X * Centimetres));
        BinaryPrimitives.WriteInt16LittleEndian(destination[2..], Quantize(state.Position.Y * Centimetres));
        BinaryPrimitives.WriteInt16LittleEndian(destination[4..], Quantize(state.Position.Z * Centimetres));
        // A full turn is the whole range, so wrapping around is free.
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination[6..], unchecked((ushort)(long)MathF.Round(yaw / MathF.Tau * 65536f)));
        BinaryPrimitives.WriteInt16LittleEndian(destination[8..], Quantize(pitch * PitchScale));
        destination[10] = Flags(state);
        destination[11] = (byte)state.Arsenal.Weapon;
        destination[12] = shots;
        return Size;
    }

    /// <summary>Decodes what everyone is told, refusing short input. Velocities and timers are not in it.</summary>
    public static bool TryRead(ReadOnlySpan<byte> source, out LootopiaMovementState state, out float yaw) =>
        TryRead(source, out state, out yaw, out _, out _);

    /// <summary>Also reads where the player is looking and how many shots they have fired (wrapping).</summary>
    public static bool TryRead(
        ReadOnlySpan<byte> source, out LootopiaMovementState state, out float yaw, out float pitch, out byte shots)
    {
        state = default;
        (yaw, pitch, shots) = (0f, 0f, 0);
        if (source.Length < Size) return false;

        state = FromFlags(source[10]);
        state.Position = new Vector3(
            BinaryPrimitives.ReadInt16LittleEndian(source),
            BinaryPrimitives.ReadInt16LittleEndian(source[2..]),
            BinaryPrimitives.ReadInt16LittleEndian(source[4..])) / Centimetres;
        state.Arsenal.Weapon = source[11];
        yaw = unchecked((short)BinaryPrimitives.ReadUInt16LittleEndian(source[6..])) / 65536f * MathF.Tau;
        pitch = BinaryPrimitives.ReadInt16LittleEndian(source[8..]) / PitchScale;
        shots = source[12];
        return true;
    }

    public static int WriteOwner(
        in LootopiaMovementState state, in LootopiaVitals vitals, Span<byte> destination,
        in LootopiaRound round = default)
    {
        ReadOnlySpan<float> values =
        [
            state.Position.X, state.Position.Y, state.Position.Z, state.Velocity.X, state.Velocity.Y,
            state.VerticalVelocity, state.SlideTimer, state.SlideDirection.X, state.SlideDirection.Y,
            state.Arsenal.Cooldown,
        ];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], values[i]);
        }

        destination[40] = Flags(state);
        destination[41] = (byte)state.Arsenal.Weapon;
        destination[42] = (byte)state.Arsenal.Ammo;
        destination[43] = (byte)state.Arsenal.Reserve;
        destination[44] = (byte)state.Arsenal.ShotgunAmmo;
        destination[45] = (byte)state.Arsenal.ShotgunReserve;
        destination[46] = (byte)vitals.Health;
        destination[47] = (byte)vitals.Shield;
        destination[48] = (byte)vitals.Potions;
        destination[49] = (byte)Math.Min(vitals.Elims, byte.MaxValue);
        destination[50] = vitals.Hits;
        destination[51] = vitals.Pickups;
        destination[52] = (byte)round.Phase;
        // Tenths of a second.
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination[53..], (ushort)Math.Clamp(round.Seconds * 10f, 0f, ushort.MaxValue));
        destination[55] = (byte)Math.Min(round.Alive, byte.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[56..], (ushort)round.Winner);
        destination[58] = round.Eliminations;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[59..], (ushort)round.Killer);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[61..], (ushort)round.Victim);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[63..], (ushort)round.Watching);
        return OwnerSize;
    }

    /// <summary>Decodes what only we are told, refusing short input and numbers that are not finite.</summary>
    public static bool TryReadOwner(
        ReadOnlySpan<byte> source, out LootopiaMovementState state, out LootopiaVitals vitals)
    {
        state = default;
        vitals = default;
        if (source.Length < OwnerSize) return false;

        Span<float> values = stackalloc float[10];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(source[(i * 4)..]);
            if (!float.IsFinite(values[i])) return false;
        }

        state = FromFlags(source[40]);
        state.Position = new Vector3(values[0], values[1], values[2]);
        state.Velocity = new Vector2(values[3], values[4]);
        state.VerticalVelocity = values[5];
        state.SlideTimer = values[6];
        state.SlideDirection = new Vector2(values[7], values[8]);
        state.Arsenal = new LootopiaArsenal
        {
            Cooldown = values[9],
            Weapon = source[41],
            Ammo = source[42],
            Reserve = source[43],
            ShotgunAmmo = source[44],
            ShotgunReserve = source[45],
        };
        vitals = new LootopiaVitals
        {
            Health = source[46],
            Shield = source[47],
            Potions = source[48],
            Elims = source[49],
            Hits = source[50],
            Pickups = source[51],
        };
        return true;
    }

    /// <summary>Reads the state of the match out of what only we are told.</summary>
    public static bool TryReadRound(ReadOnlySpan<byte> source, out LootopiaRound round)
    {
        round = default;
        if (source.Length < OwnerSize || source[52] > (byte)LootopiaPhase.Over) return false;

        round = new LootopiaRound(
            (LootopiaPhase)source[52],
            BinaryPrimitives.ReadUInt16LittleEndian(source[53..]) / 10f,
            source[55],
            BinaryPrimitives.ReadUInt16LittleEndian(source[56..]),
            source[58],
            BinaryPrimitives.ReadUInt16LittleEndian(source[59..]),
            BinaryPrimitives.ReadUInt16LittleEndian(source[61..]),
            BinaryPrimitives.ReadUInt16LittleEndian(source[63..]));
        return true;
    }

    private static short Quantize(float value) =>
        (short)Math.Clamp(MathF.Round(value), short.MinValue, short.MaxValue);

    private static byte Flags(in LootopiaMovementState state) =>
        (byte)((state.Grounded ? 1 : 0) | (state.CrouchToggled ? 2 : 0) | (state.Aiming ? 4 : 0)
            | (state.Crouched ? 8 : 0) | (state.Sliding ? 16 : 0) | (state.Dead ? 32 : 0));

    private static LootopiaMovementState FromFlags(byte flags) => new()
    {
        Grounded = (flags & 1) != 0,
        CrouchToggled = (flags & 2) != 0,
        Aiming = (flags & 4) != 0,
        Crouched = (flags & 8) != 0,
        Sliding = (flags & 16) != 0,
        Dead = (flags & 32) != 0,
    };
}
