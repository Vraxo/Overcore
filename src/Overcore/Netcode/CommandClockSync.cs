namespace Overcore.Netcode;

/// <summary>
/// Keeps a client sending commands just ahead of when the server needs them. The server reports how many it has
/// waiting; the client runs its tick clock slightly slower when there are too many (they are only adding lag) and
/// slightly faster when there are too few (the server is having to guess).
/// </summary>
/// <param name="target">The number of commands to keep waiting, which is the cushion against jitter.</param>
public sealed class CommandClockSync(float target = 2f)
{
    // Critically damped: the second term settles in a few seconds and learns a steady difference between the two
    // clocks, which the first alone could only make up for by leaving the buffer off target.
    private const float Gain = 0.01f;
    private const float LearningRate = 0.00005f;
    private const float Limit = 0.05f;

    private float? _average;
    private float _drift;

    /// <summary>What to multiply elapsed time by before feeding the tick clock.</summary>
    public float Scale => _average is { } average
        ? 1f - Math.Clamp(((average - target) * Gain) + _drift, -Limit, Limit)
        : 1f;

    /// <summary>Takes in the number of commands the last snapshot said were waiting.</summary>
    public void Observe(int buffered)
    {
        // Averaged, so that one late packet does not change the pace.
        float average = _average is { } previous ? previous + ((buffered - previous) * 0.1f) : buffered;
        _average = average;
        _drift = Math.Clamp(_drift + ((average - target) * LearningRate), -Limit, Limit);
    }

    public void Reset()
    {
        _average = null;
        _drift = 0f;
    }
}
