using Overcore.Netcode;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// One other player, as a server-side bot sees them: the id, where they stand, and whether they are still in the
/// match.
/// </summary>
/// <param name="Id">The server's id for the player.</param>
/// <param name="Position">Where their feet are.</param>
/// <param name="Alive">Whether they are still standing; the eliminated are not worth a shot.</param>
public readonly record struct LootopiaBotSighting(int Id, Vector3 Position, bool Alive);

/// <summary>
/// A bot that lives on the server: it looks at the players the simulation holds and hands back the
/// <see cref="PlayerCommand"/> a client would have sent, so the same rules that judge a person judge it.
/// </summary>
/// <remarks>
/// <para>
/// The offline bots (<see cref="LootopiaBotController"/>) run in a client's scene with leases on perception, navigation
/// and a target dummy. A server bot cannot: there is no navmesh bake, no <c>LootopiaMatch</c> and no hit test on a
/// dedicated server — the server judges hits itself. So this one is the smaller animal that fits: it picks the nearest
/// player who is not on its side, aims at their middle, closes to fighting range, strafes inside it, and fires when
/// they are within Lootopia's 31 m. Its aims are jittered on a timer so that it is a nuisance rather than an
/// executioner, and it tops its magazine up when it runs dry.
/// </para>
/// <para>
/// Its commands carry <c>ViewTick</c> as the tick they were made for, because unlike a client it is looking at the
/// present — the server's lag compensation then has nothing to rewind.
/// </para>
/// </remarks>
public sealed class LootopiaServerBot
{
    /// <summary>The distance inside which Lootopia's bots aim and shoot, in metres.</summary>
    public const float FireRange = 31f;

    /// <summary>Beyond this a bot picks no target and wanders. Lootopia's bots approach from up to 43 m.</summary>
    public const float SightRange = 60f;

    /// <summary>Inside this a bot stops closing and strafes instead.</summary>
    public const float CloseRange = 7f;

    /// <summary>Where on a body the shots are aimed: a metre above the feet, as the offline hit test does.</summary>
    public const float AimHeight = 1.02f;

    // How long a wander direction lasts, and how often the aim is jittered.
    private const int WanderTicks = 90;
    private const int JitterTicks = 15;

    private readonly Random _random;
    private uint _sequence;
    private float _wanderYaw;
    private sbyte _wanderX;
    private sbyte _wanderY;
    private float _jitterYaw;
    private float _jitterPitch;
    private PlayerButtons _wanderHeld;

    /// <param name="playerId">The server's id for this bot, which also seeds it.</param>
    /// <param name="playlist">The match's playlist, which decides who is on the bot's side.</param>
    /// <param name="seed">Overrides the id as the seed, for a bot that should not be a copy of the one on its left.</param>
    public LootopiaServerBot(int playerId, LootopiaPlaylist playlist = LootopiaPlaylist.Solo, int? seed = null)
    {
        PlayerId = playerId;
        Playlist = playlist;
        _random = new Random(seed ?? playerId);
    }

    /// <summary>The server's id for this bot.</summary>
    public int PlayerId { get; }

    /// <summary>The match's playlist: a bot never shoots a team-mate.</summary>
    public LootopiaPlaylist Playlist { get; }

    /// <summary>How far an aim can wander from dead centre, in radians.</summary>
    public float Spread { get; set; } = 0.02f;

    /// <summary>The command this bot wants for the next tick.</summary>
    /// <param name="self">The bot's own simulated state, as the server last stepped it.</param>
    /// <param name="others">Every other player in the world, team-mates included.</param>
    public PlayerCommand Next(in LootopiaMovementState self, IReadOnlyList<LootopiaBotSighting> others)
    {
        _sequence++;

        if (self.Dead)
        {
            // Nothing it could ask for would be simulated; it comes back when the match puts it back.
            return new PlayerCommand(_sequence, 0, 0, 0f, 0f, PlayerButtons.None, ViewTick: _sequence);
        }

        PlayerButtons presses = self.Arsenal.Weapon == 2 ? PlayerButtons.Weapon1 : PlayerButtons.None;
        if (NeedsReload(self.Arsenal))
        {
            presses |= PlayerButtons.Reload;
        }

        if (Target(self, others) is not { } target)
        {
            return Wander(presses);
        }

        Vector3 delta = target.Position - self.Position;
        float flat = new Vector2(delta.X, delta.Z).Length();
        float rise = (target.Position.Y + AimHeight) - (self.Position.Y + LootopiaPlayerController.EyeHeight);

        if (_sequence % JitterTicks == 0)
        {
            _jitterYaw = (_random.NextSingle() * 2f - 1f) * Spread;
            _jitterPitch = (_random.NextSingle() * 2f - 1f) * Spread;
        }

        float yaw = MathF.Atan2(delta.X, delta.Z) + _jitterYaw;
        float pitch = Math.Clamp(MathF.Atan2(rise, MathF.Max(flat, 0.001f)) + _jitterPitch,
            -PlayerCommand.MaxPitch, PlayerCommand.MaxPitch);

        PlayerButtons held = PlayerButtons.None;
        sbyte moveX = 0;
        sbyte moveY = 0;

        if (flat <= FireRange)
        {
            held |= PlayerButtons.Fire;
        }

        if (flat > CloseRange)
        {
            // Close the distance; a long way off, at a run.
            moveY = PlayerCommand.Axis(1f);
            if (flat > FireRange)
            {
                held |= PlayerButtons.Sprint;
            }
        }
        else
        {
            // Inside fighting range: strafe across the target rather than stand still.
            moveX = PlayerCommand.Axis(MathF.Sin(_sequence * 0.05f));
        }

        return new PlayerCommand(_sequence, moveX, moveY, yaw, pitch, held | presses, ViewTick: _sequence);
    }

    // The nearest living player who is not on this bot's side and is close enough to be worth noticing.
    private LootopiaBotSighting? Target(in LootopiaMovementState self, IReadOnlyList<LootopiaBotSighting> others)
    {
        LootopiaBotSighting? nearest = null;
        float best = SightRange;

        foreach (LootopiaBotSighting other in others)
        {
            if (!other.Alive || other.Id == PlayerId) continue;
            if (LootopiaTeams.Together(Playlist, PlayerId, other.Id)) continue;

            float distance = Vector3.Distance(self.Position, other.Position);
            if (distance > best) continue;

            (nearest, best) = (other, distance);
        }

        return nearest;
    }

    private PlayerCommand Wander(PlayerButtons presses)
    {
        if (_sequence % WanderTicks == 1)
        {
            _wanderYaw = (_random.NextSingle() * MathF.Tau) - MathF.PI;
            _wanderX = PlayerCommand.Axis(_random.Next(-1, 2));
            _wanderY = PlayerCommand.Axis(_random.Next(0, 2));
            // Never a shot: a bot fires at what it sees, and this is what it does when it sees nobody.
            _wanderHeld = _random.Next(3) == 0 ? PlayerButtons.Sprint : PlayerButtons.None;
        }

        return new PlayerCommand(_sequence, _wanderX, _wanderY, _wanderYaw, 0f, _wanderHeld | presses,
            ViewTick: _sequence);
    }

    private static bool NeedsReload(in LootopiaArsenal arsenal) => arsenal.Weapon switch
    {
        0 => arsenal.Ammo == 0 && arsenal.Reserve > 0,
        1 => arsenal.ShotgunAmmo == 0 && arsenal.ShotgunReserve > 0,
        _ => false,
    };
}
