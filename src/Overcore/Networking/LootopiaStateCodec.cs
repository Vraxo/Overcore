using System.Buffers.Binary;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// A Lootopia player as it travels in a snapshot. Everyone is told where each player is, exactly enough to resume
/// from; only the player themselves is told what they carry and how hurt they are.
/// </summary>
public static class LootopiaStateCodec
{
    /// <summary>Encoded size in bytes of what everyone is told.</summary>
    public const int Size = 47;

    /// <summary>Encoded size in bytes of what only the player is told.</summary>
    public const int OwnerSize = 14;

    public static int Write(
        in LootopiaMovementState state, float yaw, Span<byte> destination, float pitch = 0f, byte shots = 0)
    {
        ReadOnlySpan<float> values =
        [
            state.Position.X, state.Position.Y, state.Position.Z, state.Velocity.X, state.Velocity.Y,
            state.VerticalVelocity, state.SlideTimer, state.SlideDirection.X, state.SlideDirection.Y, yaw, pitch,
        ];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], values[i]);
        }

        destination[44] = (byte)((state.Grounded ? 1 : 0) | (state.CrouchToggled ? 2 : 0) | (state.Aiming ? 4 : 0)
            | (state.Crouched ? 8 : 0) | (state.Sliding ? 16 : 0) | (state.Dead ? 32 : 0));
        destination[45] = (byte)state.Arsenal.Weapon;
        destination[46] = shots;
        return Size;
    }

    /// <summary>Decodes a state, refusing short input and numbers that are not finite.</summary>
    public static bool TryRead(ReadOnlySpan<byte> source, out LootopiaMovementState state, out float yaw) =>
        TryRead(source, out state, out yaw, out _, out _);

    /// <summary>Also reads where the player is looking and how many shots they have fired (wrapping).</summary>
    public static bool TryRead(
        ReadOnlySpan<byte> source, out LootopiaMovementState state, out float yaw, out float pitch, out byte shots)
    {
        state = default;
        (yaw, pitch, shots) = (0f, 0f, 0);
        if (source.Length < Size) return false;

        Span<float> values = stackalloc float[11];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(source[(i * 4)..]);
            if (!float.IsFinite(values[i])) return false;
        }

        byte flags = source[44];
        state = new LootopiaMovementState
        {
            Position = new Vector3(values[0], values[1], values[2]),
            Velocity = new Vector2(values[3], values[4]),
            VerticalVelocity = values[5],
            SlideTimer = values[6],
            SlideDirection = new Vector2(values[7], values[8]),
            Grounded = (flags & 1) != 0,
            CrouchToggled = (flags & 2) != 0,
            Aiming = (flags & 4) != 0,
            Crouched = (flags & 8) != 0,
            Sliding = (flags & 16) != 0,
            Dead = (flags & 32) != 0,
        };
        state.Arsenal.Weapon = source[45];
        (yaw, pitch, shots) = (values[9], values[10], source[46]);
        return true;
    }

    public static int WriteOwner(in LootopiaArsenal arsenal, in LootopiaVitals vitals, Span<byte> destination)
    {
        destination[0] = (byte)arsenal.Ammo;
        destination[1] = (byte)arsenal.Reserve;
        destination[2] = (byte)arsenal.ShotgunAmmo;
        destination[3] = (byte)arsenal.ShotgunReserve;
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], arsenal.Cooldown);
        destination[8] = (byte)vitals.Health;
        destination[9] = (byte)vitals.Shield;
        destination[10] = (byte)vitals.Potions;
        destination[11] = (byte)Math.Min(vitals.Elims, byte.MaxValue);
        destination[12] = vitals.Hits;
        destination[13] = vitals.Pickups;
        return OwnerSize;
    }

    /// <summary>Reads what only we are told, filling in the arsenal of our own state.</summary>
    public static bool TryReadOwner(
        ReadOnlySpan<byte> source, ref LootopiaArsenal arsenal, out LootopiaVitals vitals)
    {
        vitals = default;
        if (source.Length < OwnerSize) return false;

        float cooldown = BinaryPrimitives.ReadSingleLittleEndian(source[4..]);
        if (!float.IsFinite(cooldown)) return false;

        arsenal.Ammo = source[0];
        arsenal.Reserve = source[1];
        arsenal.ShotgunAmmo = source[2];
        arsenal.ShotgunReserve = source[3];
        arsenal.Cooldown = cooldown;
        vitals = new LootopiaVitals
        {
            Health = source[8],
            Shield = source[9],
            Potions = source[10],
            Elims = source[11],
            Hits = source[12],
            Pickups = source[13],
        };
        return true;
    }
}
