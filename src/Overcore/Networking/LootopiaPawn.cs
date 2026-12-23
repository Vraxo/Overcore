using Overcore.Netcode;
using Overcore.Components;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>A Lootopia player as the server sees one: state steered by commands, no camera or input.</summary>
public class LootopiaPawn : Script, ICommandDriven
{
    private LootopiaMovementState _state;
    private LootopiaVitals _vitals = LootopiaVitals.Full;
    private Vector3 _spawn;
    private bool _placed;
    private byte _shots;

    public LootopiaMovementState State => _state;

    public ref LootopiaVitals Vitals => ref _vitals;

    /// <summary>The match as this player is told of it.</summary>
    public LootopiaRound Round { get; set; }

    public PlayerCommand LastCommand { get; private set; }

    public bool FiredThisTick { get; private set; }

    /// <summary>The tick on which an eliminated player comes back.</summary>
    public uint RespawnAt { get; private set; }

    public void Simulate(in PlayerCommand command, float deltaTime)
    {
        if (!_placed)
        {
            _placed = true;
            _spawn = Transform.WorldPosition;
            _state = LootopiaMovementState.At(_spawn);
        }

        LastCommand = command;
        _state = LootopiaSimulation.Step(
            _state, command, deltaTime, LootopiaMovement.Body(GameObject!), out bool fired);
        FiredThisTick = fired;
        if (fired) _shots++;
        Transform.WorldPosition = _state.Position;
        Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, command.Yaw + MathF.PI);
    }

    /// <summary>Hurts the player, shield first. True when this eliminates them.</summary>
    public bool Damage(int amount, uint respawnAt)
    {
        if (_state.Dead || amount <= 0) return false;

        int absorbed = Math.Min(_vitals.Shield, amount);
        _vitals.Shield -= absorbed;
        _vitals.Health = Math.Max(0, _vitals.Health - (amount - absorbed));
        if (_vitals.Health > 0) return false;

        _state.Dead = true;
        RespawnAt = respawnAt;
        return true;
    }

    /// <summary>Puts an eliminated player back where they started, re-equipped. Their score stays.</summary>
    public void Respawn()
    {
        _state = LootopiaMovementState.At(_spawn);
        _vitals = LootopiaVitals.Full with { Elims = _vitals.Elims, Hits = _vitals.Hits };
        Transform.WorldPosition = _spawn;
    }

    /// <summary>Puts the player out without a fight, as for one who arrives late.</summary>
    public void Eliminate()
    {
        _state.Dead = true;
        _vitals.Health = 0;
        _vitals.Shield = 0;
        RespawnAt = 0;
    }

    /// <summary>Starts a new match from a place: whole, re-equipped and with no score.</summary>
    public void Restart(Vector3 spawn)
    {
        _spawn = spawn;
        Respawn();
        _vitals.Elims = 0;
    }

    /// <summary>+50 shield from a potion, when there is one and it would help.</summary>
    public void DrinkPotion()
    {
        if (_vitals.Potions <= 0 || _vitals.Shield >= 100) return;

        _vitals.Potions--;
        _vitals.Shield = Math.Min(100, _vitals.Shield + 50);
        _state.Arsenal.Weapon = 0;
    }

    /// <summary>Takes what a pickup holds. False when there is no room for it.</summary>
    public bool TryCollect(PickupKind kind)
    {
        if (kind == PickupKind.Ammo)
        {
            if (_state.Arsenal.ShotgunReserve >= LootopiaMatch.ShotgunReserveCap) return false;

            _state.Arsenal.ShotgunReserve =
                Math.Min(LootopiaMatch.ShotgunReserveCap, _state.Arsenal.ShotgunReserve + 12);
            return true;
        }

        if (_vitals.Potions >= LootopiaMatch.PotionCap) return false;

        _vitals.Potions++;
        return true;
    }

    public int WriteState(Span<byte> destination) =>
        // Before the first tick the object's transform is all there is.
        LootopiaStateCodec.Write(
            _placed ? _state : LootopiaMovementState.At(Transform.WorldPosition), LastCommand.Yaw, destination,
            LastCommand.Pitch, _shots);

    public int WriteOwnerState(Span<byte> destination) => LootopiaStateCodec.WriteOwner(
        _placed ? _state : LootopiaMovementState.At(Transform.WorldPosition), _vitals, destination, Round);

    public void HashState(ref StateHash hash)
    {
        hash.Add(_state.Position);
        hash.Add(_state.Velocity);
        hash.Add(_state.VerticalVelocity);
        hash.Add(_state.Grounded);
        hash.Add(_state.CrouchToggled);
        hash.Add(_state.SlideTimer);
        hash.Add(_state.SlideDirection);
        hash.Add(_state.Dead);
        hash.Add(_state.Arsenal.Weapon);
        hash.Add(_state.Arsenal.Ammo);
        hash.Add(_state.Arsenal.ShotgunAmmo);
        hash.Add(_state.Arsenal.Cooldown);
        hash.Add(_vitals.Health);
        hash.Add(_vitals.Shield);
        hash.Add(_vitals.Elims);
    }
}
