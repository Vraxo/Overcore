using Overcore.Netcode;
using Overcore.Components;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>A Lootopia player as the server sees one: movement state steered by commands, no camera or input.</summary>
public class LootopiaPawn : Script, ICommandDriven
{
    private LootopiaMovementState _state;
    private bool _placed;
    private float _yaw;

    public LootopiaMovementState State => _state;

    public void Simulate(in PlayerCommand command, float deltaTime)
    {
        if (!_placed)
        {
            _placed = true;
            _state = LootopiaMovementState.At(Transform.WorldPosition);
        }

        _yaw = command.Yaw;
        _state = LootopiaMovement.Step(_state, command, deltaTime, LootopiaMovement.Body(GameObject!));
        Transform.WorldPosition = _state.Position;
        Transform.WorldRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, command.Yaw + MathF.PI);
    }

    public int WriteState(Span<byte> destination) =>
        // Before the first tick the object's transform is all there is.
        LootopiaStateCodec.Write(
            _placed ? _state : LootopiaMovementState.At(Transform.WorldPosition), _yaw, destination);

    public void HashState(ref StateHash hash)
    {
        hash.Add(_state.Position);
        hash.Add(_state.Velocity);
        hash.Add(_state.VerticalVelocity);
        hash.Add(_state.Grounded);
        hash.Add(_state.CrouchToggled);
        hash.Add(_state.SlideTimer);
        hash.Add(_state.SlideDirection);
    }
}
