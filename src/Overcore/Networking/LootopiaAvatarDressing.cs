namespace Overcore.Networking;

/// <summary>
/// How many avatars may import their character model in one frame.
/// </summary>
/// <remarks>
/// <para>
/// A Lootopia avatar imports its own copy of the character — four megabytes of skinned mesh, bones and clips — and that
/// import costs a hitch. One is fine on a join; an island that starts with ten bots would pay for ten of them in the
/// first frame, which is a second of frozen input rather than a hitch. So a bot's avatar is <em>dressed</em> the first
/// time it comes near enough to be looked at, and the imports are spread one per frame.
/// </para>
/// <para>
/// The budget spans every avatar on purpose: it is a limit on the work the frame can absorb, not a property of one
/// character. A budget with <see cref="PerFrame"/> of one is the default, and the two-argument form exists for tests
/// and for a build that would rather spend more of a frame on avatars than on its first impression.
/// </para>
/// </remarks>
public sealed class AvatarDressBudget
{
    private int _frame = -1;
    private int _taken;

    /// <summary>A budget that lets <paramref name="perFrame"/> avatars dress in one frame; at least one.</summary>
    /// <param name="perFrame">Avatars per frame.</param>
    public AvatarDressBudget(int perFrame = 1)
    {
        PerFrame = Math.Max(1, perFrame);
    }

    /// <summary>Avatars allowed to dress in one frame.</summary>
    public int PerFrame { get; }

    /// <summary>Avatars the budget has let through in the frame it is currently counting.</summary>
    public int Taken => _taken;

    /// <summary>Whether an avatar may import in <paramref name="frame"/>, and claims the place if so.</summary>
    /// <param name="frame">The frame asking, as <c>Time.FrameCount</c> numbers them.</param>
    /// <remarks>
    /// Frames arrive out of order only in a scene that advances more than one clock; a lower number than the last one
    /// counts as a new frame rather than as a step backwards, because the cost of being wrong that way is one extra
    /// import rather than a stuck avatar.
    /// </remarks>
    public bool TryTake(int frame)
    {
        if (frame != _frame)
        {
            _frame = frame;
            _taken = 0;
        }

        if (_taken >= PerFrame)
        {
            return false;
        }

        _taken++;

        return true;
    }

    /// <summary>Forgets the current frame, so the next caller is counted as the first of a new one.</summary>
    public void Reset()
    {
        _frame = -1;
        _taken = 0;
    }
}

/// <summary>
/// When a <see cref="LootopiaRiggedAvatar"/> has earned the right to import its model.
/// </summary>
public static class LootopiaAvatarDressing
{
    /// <summary>The budget every avatar on the island shares.</summary>
    public static AvatarDressBudget Budget { get; } = new();

    /// <summary>Metres within which an avatar is worth dressing — the default <see cref="LootopiaRiggedAvatar.DressWithin"/>.</summary>
    /// <remarks>
    /// Far enough that a character is dressed well before it is more than a few pixels tall, near enough that the ten
    /// bots on a solo island do not all dress at once at match start. A capsule at 90 m reads as a person; the same
    /// capsule at 15 m reads as a placeholder.
    /// </remarks>
    public const float DefaultDressWithin = 90f;

    /// <summary>Whether a viewer <paramref name="distance"/> metres away is close enough to dress for.</summary>
    /// <param name="distance">Metres from the viewer to the avatar.</param>
    /// <param name="dressWithin">
    /// The avatar's threshold; zero or less means "dress at once", which is what a character with no distance to keep
    /// (the player's own body) asks for.
    /// </param>
    public static bool IsNearEnough(float distance, float dressWithin) =>
        dressWithin <= 0f || distance <= dressWithin;
}
