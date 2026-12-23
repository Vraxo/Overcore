namespace Overcore.Netcode;

/// <summary>
/// One player's commands waiting on the server. Exactly one is consumed per tick however fast they arrive, so
/// sending more commands cannot move a player faster.
/// </summary>
public sealed class CommandBuffer
{
    private readonly SortedList<uint, PlayerCommand> _pending = [];
    private readonly int _capacity;
    private readonly int _holdTicks;
    private PlayerCommand _last;
    private bool _consumedAny;
    private int _starved;

    /// <param name="capacity">The most commands held; the oldest go first beyond it.</param>
    /// <param name="holdTicks">
    /// How many ticks without input the last held input keeps applying before the player goes idle.
    /// </param>
    public CommandBuffer(int capacity = 16, int holdTicks = 15)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(holdTicks);
        _capacity = capacity;
        _holdTicks = holdTicks;
    }

    public int Count => _pending.Count;

    /// <summary>The tick of the newest command consumed, or 0 before the first.</summary>
    public uint LastConsumedTick => _consumedAny ? _last.Tick : 0;

    /// <summary>Commands refused as late or duplicate, or pushed out by newer ones.</summary>
    public long Rejected { get; private set; }

    /// <summary>Accepts a command in any arrival order. False when it is a duplicate or its turn has passed.</summary>
    public bool Add(in PlayerCommand command)
    {
        if ((_consumedAny && command.Tick <= _last.Tick) || !_pending.TryAdd(command.Tick, command))
        {
            Rejected++;
            return false;
        }

        if (_pending.Count > _capacity)
        {
            _pending.RemoveAt(0);
            Rejected++;
        }

        return true;
    }

    /// <summary>The command to simulate this tick.</summary>
    public PlayerCommand Consume()
    {
        if (_pending.Count > 0)
        {
            _last = _pending.GetValueAtIndex(0);
            _pending.RemoveAt(0);
            _consumedAny = true;
            _starved = 0;
            return _last;
        }

        if (_consumedAny && _starved < _holdTicks)
        {
            _starved++;
            return _last.WithoutPresses();
        }

        // Idle, but still looking where the player last looked.
        return new PlayerCommand(_last.Tick, 0, 0, _last.Yaw, _last.Pitch, PlayerButtons.None);
    }
}
