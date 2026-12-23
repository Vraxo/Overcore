using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The server's side of Lootopia combat: hits, damage, elimination, respawning and pickups. A shot is judged
/// against where the others were on the shooter's screen when it was fired (lag compensation), by rewinding
/// them along a short history, up to half a second.
/// </summary>
public sealed class LootopiaCombat : IGameRules
{
    public const int MaxRewindTicks = 30;
    public const int RespawnTicks = 180;
    public const int PickupReturnTicks = 1800;

    // Beyond this between two ticks a player was moved, not walking; rewinding does not slide them across.
    private const float TeleportDistance = 3f;
    private const int HistoryLength = 64;
    private const float RifleRange = 67f;
    private const float ShotgunRange = 27f;
    // A single ray stands in for the pellets, so it forgives a near miss.
    private const float ShotgunSpread = 0.45f;

    private static readonly (PickupKind Kind, Vector3 Position)[] Pickups =
    [
        (PickupKind.Ammo, new Vector3(0f, 1f, 6f)),
        (PickupKind.Shield, new Vector3(29f, 1f, 18f)),
        (PickupKind.Ammo, new Vector3(-30f, 1f, -20f)),
    ];

    private readonly record struct Sample(uint Tick, Vector3 Position, float Height, bool Alive);

    private readonly Dictionary<int, Sample[]> _history = [];
    private readonly uint[] _pickupReturns = new uint[3];

    public void AfterPlayers(ServerSimulation simulation, uint tick)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        List<(int Id, LootopiaPawn Pawn)> players =
            [.. simulation.PlayerIds.Select(id => (id, Pawn: (LootopiaPawn)simulation.GetPawn(id)))];
        Record(players, tick);

        foreach ((int id, LootopiaPawn shooter) in players)
        {
            if (shooter.FiredThisTick) Resolve(id, shooter, players, tick);
        }

        foreach ((_, LootopiaPawn pawn) in players)
        {
            if (pawn.State.Dead)
            {
                if (tick >= pawn.RespawnAt) pawn.Respawn();
                continue;
            }

            UseItems(pawn, tick);
        }

        byte lying = 0;
        for (int i = 0; i < Pickups.Length; i++)
        {
            if (tick >= _pickupReturns[i]) lying |= (byte)(1 << i);
        }

        foreach ((_, LootopiaPawn pawn) in players)
        {
            pawn.Vitals.Pickups = lying;
        }
    }

    private void Record(List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        foreach (int gone in _history.Keys.Except(players.Select(p => p.Id)).ToList())
        {
            _history.Remove(gone);
        }

        foreach ((int id, LootopiaPawn pawn) in players)
        {
            if (!_history.TryGetValue(id, out Sample[]? samples)) _history[id] = samples = new Sample[HistoryLength];

            LootopiaMovementState state = pawn.State;
            float height = state.Sliding ? LootopiaMovement.SlideHeight
                : state.Crouched ? LootopiaMovement.CrouchHeight
                : LootopiaMovement.StandHeight;
            samples[tick % HistoryLength] = new Sample(tick, state.Position, height, !state.Dead);
        }
    }

    // Where a player was at a moment between ticks, as a client drawing that moment would have shown them.
    private bool TryRewind(int playerId, double time, out Sample sample)
    {
        Sample[] samples = _history[playerId];
        uint from = (uint)time;
        sample = samples[from % HistoryLength];
        if (sample.Tick != from) return false;

        Sample next = samples[(from + 1) % HistoryLength];
        if (next.Tick == from + 1 && Vector3.Distance(sample.Position, next.Position) <= TeleportDistance)
        {
            sample = sample with
            {
                Position = Vector3.Lerp(sample.Position, next.Position, (float)(time - from)),
            };
        }

        return true;
    }

    private void Resolve(int shooterId, LootopiaPawn shooter, List<(int Id, LootopiaPawn Pawn)> players, uint tick)
    {
        LootopiaMovementState state = shooter.State;
        PlayerCommand command = shooter.LastCommand;
        bool shotgun = state.Arsenal.Weapon == 1;
        (Vector3 origin, Vector3 direction) =
            LootopiaWeapons.Ray(state.Position, command.Yaw, command.Pitch, state.Aiming);

        // The client says what it was looking at; how far back that may be is the server's to limit.
        double earliest = Math.Max(1, (double)tick - MaxRewindTicks);
        double view = command.ViewTick == 0 ? tick : Math.Clamp(command.ViewTime, earliest, tick);

        LootopiaPawn? victim = null;
        float nearest = shotgun ? ShotgunRange : RifleRange;
        Vector3 point = default;
        foreach ((int id, LootopiaPawn pawn) in players)
        {
            if (id == shooterId || pawn.State.Dead || !TryRewind(id, view, out Sample then) || !then.Alive) continue;

            float radius = LootopiaMovement.BodyRadius + (shotgun ? ShotgunSpread : 0f);
            float body = LootopiaMovement.BodyRadius;
            ShapeInstance hitbox = new()
            {
                Kind = ShapeKind.Capsule,
                Center = then.Position + new Vector3(0f, then.Height / 2f, 0f),
                Rotation = Quaternion.Identity,
                Radius = radius,
                SegmentA = then.Position + new Vector3(0f, body, 0f),
                SegmentB = then.Position + new Vector3(0f, then.Height - body, 0f),
            };
            if (ColliderGeometry.Raycast(hitbox, origin, direction, nearest, out float distance, out Vector3 at, out _))
            {
                (victim, nearest, point) = (pawn, distance, at);
            }
        }

        // Cover must block both the line of sight and the line from the player's own eyes, or they could shoot
        // over a wall with a camera that sees past it.
        Vector3 eye = state.Position + new Vector3(0f, LootopiaPlayerController.EyeHeight, 0f);
        if (victim is null || Blocked(origin, point) || Blocked(eye, point)) return;

        shooter.Vitals.Hits++;
        float damage = shotgun ? LootopiaMatch.ShotgunDamage : LootopiaMatch.RifleDamage;
        if (victim.Damage((int)damage, tick + RespawnTicks)) shooter.Vitals.Elims++;
    }

    private static bool Blocked(Vector3 from, Vector3 to)
    {
        Vector3 line = to - from;
        float length = line.Length();
        return length > 1e-3f && Physics.RaycastAll(from, line / length, length)
            .Any(hit => hit.Collider is not CharacterController);
    }

    private void UseItems(LootopiaPawn pawn, uint tick)
    {
        PlayerCommand command = pawn.LastCommand;
        if (command.Has(PlayerButtons.Fire) && pawn.State.Arsenal.Weapon == 2) pawn.DrinkPotion();
        if (!command.Has(PlayerButtons.Use)) return;

        for (int i = 0; i < Pickups.Length; i++)
        {
            if (tick < _pickupReturns[i]
                || Vector3.Distance(pawn.State.Position, Pickups[i].Position) >= LootopiaMatch.PickupRadius
                || !pawn.TryCollect(Pickups[i].Kind))
            {
                continue;
            }

            _pickupReturns[i] = tick + PickupReturnTicks;
            return;
        }
    }
}
