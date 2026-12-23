using System.Buffers.Binary;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>A Lootopia player's movement state as it travels in a snapshot: exact, so it can be resumed from.</summary>
public static class LootopiaStateCodec
{
    /// <summary>Encoded size in bytes.</summary>
    public const int Size = 41;

    public static int Write(in LootopiaMovementState state, float yaw, Span<byte> destination)
    {
        ReadOnlySpan<float> values =
        [
            state.Position.X, state.Position.Y, state.Position.Z, state.Velocity.X, state.Velocity.Y,
            state.VerticalVelocity, state.SlideTimer, state.SlideDirection.X, state.SlideDirection.Y, yaw,
        ];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], values[i]);
        }

        destination[40] = (byte)((state.Grounded ? 1 : 0) | (state.CrouchToggled ? 2 : 0) | (state.Aiming ? 4 : 0)
            | (state.Crouched ? 8 : 0) | (state.Sliding ? 16 : 0));
        return Size;
    }

    /// <summary>Decodes a state, refusing short input and numbers that are not finite.</summary>
    public static bool TryRead(ReadOnlySpan<byte> source, out LootopiaMovementState state, out float yaw)
    {
        state = default;
        yaw = 0f;
        if (source.Length < Size) return false;

        Span<float> values = stackalloc float[10];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(source[(i * 4)..]);
            if (!float.IsFinite(values[i])) return false;
        }

        byte flags = source[40];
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
        };
        yaw = values[9];
        return true;
    }
}
