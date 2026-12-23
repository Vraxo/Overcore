using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>The weapons a player carries: the part of combat a client predicts.</summary>
public record struct LootopiaArsenal
{
    /// <summary>0 rifle, 1 shotgun, 2 shield potion.</summary>
    public int Weapon;

    public int Ammo;
    public int Reserve;
    public int ShotgunAmmo;
    public int ShotgunReserve;

    /// <summary>Seconds until the next shot may leave.</summary>
    public float Cooldown;

    public static LootopiaArsenal Full => new()
    {
        Ammo = LootopiaMatch.RifleMagazineSize,
        Reserve = LootopiaMatch.RifleReserveStart,
        ShotgunAmmo = LootopiaMatch.ShotgunMagazineSize,
        ShotgunReserve = LootopiaMatch.ShotgunReserveStart,
    };
}

/// <summary>The part of a player only the server decides. A client is told, and shows it.</summary>
public record struct LootopiaVitals
{
    public int Health;
    public int Shield;
    public int Potions;
    public int Elims;

    /// <summary>Counts shots that landed, wrapping: a change means "show a hit marker".</summary>
    public byte Hits;

    /// <summary>One bit per pickup lying on the island.</summary>
    public byte Pickups;

    public static LootopiaVitals Full => new()
    {
        Health = 100,
        Shield = 50,
        Potions = LootopiaMatch.PotionStart,
        Pickups = 0b111,
    };
}

/// <summary>Weapon handling and aim, shared by client and server.</summary>
public static class LootopiaWeapons
{
    public const float RifleCadence = 0.14f;
    public const float ShotgunCadence = 0.65f;

    // The third-person camera, which shots are aimed with.
    public const float CameraHeight = 1.7f;
    public const float HipCameraDistance = 4.4f;
    public const float AimCameraDistance = 2.0f;

    /// <summary>Applies one tick of weapon buttons. True when a shot leaves on this tick.</summary>
    public static bool Step(ref LootopiaArsenal arsenal, in PlayerCommand command, float deltaTime)
    {
        // A little below zero is kept, so that the cadence does not round up to whole ticks.
        arsenal.Cooldown = MathF.Max(arsenal.Cooldown - deltaTime, -deltaTime);

        if (command.Has(PlayerButtons.Weapon1)) arsenal.Weapon = 0;
        if (command.Has(PlayerButtons.Weapon2)) arsenal.Weapon = 1;
        if (command.Has(PlayerButtons.Weapon3)) arsenal.Weapon = 2;

        if (command.Has(PlayerButtons.Reload)) Reload(ref arsenal);

        if (!command.Has(PlayerButtons.Fire) || arsenal.Cooldown > 0f) return false;

        if (arsenal.Weapon == 0 && arsenal.Ammo > 0)
        {
            arsenal.Ammo--;
            arsenal.Cooldown += RifleCadence;
            return true;
        }

        if (arsenal.Weapon == 1 && arsenal.ShotgunAmmo > 0)
        {
            arsenal.ShotgunAmmo--;
            arsenal.Cooldown += ShotgunCadence;
            return true;
        }

        return false;
    }

    /// <summary>
    /// The line a shot travels: along the middle of the screen, from where that line passes the player, so that
    /// nothing between the camera and the player can be hit.
    /// </summary>
    public static (Vector3 Origin, Vector3 Direction) Ray(Vector3 feet, float yaw, float pitch, bool aiming)
    {
        float cosPitch = MathF.Cos(pitch);
        Vector3 direction = new(MathF.Sin(yaw) * cosPitch, MathF.Sin(pitch), MathF.Cos(yaw) * cosPitch);
        float distance = aiming ? AimCameraDistance : HipCameraDistance;
        Vector3 camera = feet + new Vector3(0f, CameraHeight, 0f) - (direction * distance);
        camera.Y = Math.Max(camera.Y, 0.4f);
        return (camera + (direction * distance), direction);
    }

    private static void Reload(ref LootopiaArsenal arsenal)
    {
        if (arsenal.Weapon == 0)
        {
            int amount = Math.Min(LootopiaMatch.RifleMagazineSize - arsenal.Ammo, arsenal.Reserve);
            arsenal.Ammo += amount;
            arsenal.Reserve -= amount;
        }
        else if (arsenal.Weapon == 1)
        {
            int amount = Math.Min(LootopiaMatch.ShotgunMagazineSize - arsenal.ShotgunAmmo, arsenal.ShotgunReserve);
            arsenal.ShotgunAmmo += amount;
            arsenal.ShotgunReserve -= amount;
        }
    }
}
