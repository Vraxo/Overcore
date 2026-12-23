using Overcore.Netcode;

namespace OvercoreServer;

/// <summary>
/// Stands in for a connected client until there is a transport: wanders, sprints, jumps and shoots from a seed.
/// </summary>
internal sealed class ScriptedBot(int playerId)
{
    private readonly Random _random = new(playerId);
    private uint _tick;
    private float _yaw;
    private sbyte _moveX;
    private sbyte _moveY;
    private PlayerButtons _held;

    public PlayerCommand Next()
    {
        if (_tick++ % 90 == 0)
        {
            _yaw = (_random.NextSingle() * MathF.Tau) - MathF.PI;
            _moveX = PlayerCommand.Axis(_random.Next(-1, 2));
            _moveY = PlayerCommand.Axis(_random.Next(0, 2));
            _held = _random.Next(3) == 0 ? PlayerButtons.Sprint : PlayerButtons.None;
            if (_random.Next(3) == 0) _held |= PlayerButtons.Fire;
        }

        PlayerButtons presses = _random.Next(120) == 0 ? PlayerButtons.Jump : PlayerButtons.None;
        if (_tick % 300 == 0) presses |= PlayerButtons.Reload;
        return new PlayerCommand(_tick, _moveX, _moveY, _yaw, 0f, _held | presses);
    }
}
