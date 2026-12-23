namespace Overcore.Networking;

/// <summary>Wrapping, and the eight-way movement sector the locomotion blend tree is driven by.</summary>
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
}
