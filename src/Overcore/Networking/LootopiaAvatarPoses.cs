namespace Overcore.Networking;

/// <summary>
/// What the character is doing, as far as choosing a clip is concerned — one value per thing the armed model
/// carries an animation for.
/// </summary>
/// <remarks>
/// This is Lootopia's <c>CharacterClipName</c> with the poses the template cannot reach removed: the browser build
/// also has <c>Dance</c> (an emote there is a key press) and <c>IdleUnarmed</c> (its lobby presents the hero with
/// empty hands), and this template has neither an emote nor a lobby screen to show them in, so selecting them would
/// be code that no situation produces.
/// </remarks>
public enum LootopiaAvatarPose
{
    /// <summary>Standing still, weapon held.</summary>
    Idle,

    /// <summary>The eight-way directional walk ring — one state, eight clips, blended by the blend tree.</summary>
    Locomotion,

    /// <summary>Forward or diagonal-forward at jog speed.</summary>
    Run,

    /// <summary>Sprinting, and not firing.</summary>
    Sprint,

    /// <summary>Crouched and still.</summary>
    CrouchIdle,

    /// <summary>Crouched and moving.</summary>
    CrouchWalk,

    /// <summary>Sliding.</summary>
    Slide,

    /// <summary>In the air, for less than <see cref="LootopiaAvatarClips.FallAirTime"/> seconds.</summary>
    Jump,

    /// <summary>In the air, falling.</summary>
    Fall,
}

/// <summary>One frame of the character's situation, as clip selection reads it.</summary>
/// <param name="Airborne">Whether neither foot is on the ground.</param>
/// <param name="AirTime">Seconds spent airborne so far this jump.</param>
/// <param name="Sliding">Whether the character is in a slide.</param>
/// <param name="Crouched">Whether the character is crouched.</param>
/// <param name="Moving">Whether the character has horizontal input, not merely speed.</param>
/// <param name="Speed">Horizontal speed in metres per second.</param>
/// <param name="Sprinting">Whether the character is sprinting.</param>
/// <param name="Firing">Whether the character fired on this frame.</param>
/// <param name="Sector">The eight-way movement sector, 0 forward and clockwise in 45° steps.</param>
/// <param name="TurningInPlace">Whether the character is turning to face the camera without moving.</param>
public readonly record struct LootopiaAvatarSituation(
    bool Airborne = false,
    float AirTime = 0f,
    bool Sliding = false,
    bool Crouched = false,
    bool Moving = false,
    float Speed = 0f,
    bool Sprinting = false,
    bool Firing = false,
    int Sector = 0,
    bool TurningInPlace = false);

/// <summary>
/// Lootopia's <c>clips.ts</c> as data: which clip a situation plays, how long the crossfade into it takes, and the
/// ground speed each cycle was authored for.
/// </summary>
/// <remarks>
/// The browser build's selection rules are cargo-cult-resistant on purpose — they were tuned against a mocap set, and
/// most of the numbers here are load-bearing in a way that is easy to lose in a rewrite. <see cref="Select"/> is that
/// function verbatim, in its order, because the order *is* the rule: a slide outranks a crouch, being airborne
/// outranks a slide, and the sprint cycle only plays when the hands are not firing. Two of its inputs have no
/// counterpart here and are documented at the branches they would have taken (emote, lobby) or at the constant they
/// are approximated by (<see cref="SprintSpeedThreshold"/>).
/// </remarks>
public static class LootopiaAvatarClips
{
    /// <summary>Airborne this long means falling rather than jumping.</summary>
    /// <remarks>0.3 s is <c>clips.ts</c>'s threshold. Below it a step off a rock is a hop; above it the fall cycle is
    /// the honest answer, because the character is coming down rather than going up.</remarks>
    public const float FallAirTime = 0.3f;

    /// <summary>
    /// Below this speed the directional walk ring plays instead of the run cycle, and sideways or backward sectors
    /// stay on the ring at any speed.
    /// </summary>
    /// <remarks>6.5 m/s is <c>clips.ts</c>'s number; the template's tiers put jog at 8.0 and ADS-walk at 4.2, so this
    /// is what keeps a strafe from playing a forward run cycle — moonwalking, which is what the ring exists to
    /// avoid.</remarks>
    public const float RunSpeedThreshold = 6.5f;

    /// <summary>
    /// The speed at which the character counts as sprinting when nobody says so.
    /// </summary>
    /// <remarks>
    /// <c>clips.ts</c> reads a sprint *flag* off the input, which the template's movement rules already turn into a
    /// distinct speed tier: 8.0 walking and jogging, 12.5 sprinting, with nothing in between. This is that gap's
    /// midpoint, so reading the flag and reading the speed give the same answer — and a bot, which has no input
    /// flags at all, gets the same one.
    /// </remarks>
    public const float SprintSpeedThreshold = 10f;

    /// <summary>
    /// The directional walk clips by sector: 0 forward, then clockwise in 45° steps.
    /// </summary>
    /// <remarks>
    /// The index *is* the sector, so this table is also the ring's placement order — <see cref="LootopiaAngles.DirectionFromSector"/>
    /// turns the index into the position the clip sits at in the blend tree.
    /// </remarks>
    public static readonly IReadOnlyList<string> DirectionalWalk =
    [
        "Walk",
        "WalkFwdRight",
        "WalkRight",
        "WalkBackRight",
        "WalkBack",
        "WalkBackLeft",
        "WalkLeft",
        "WalkFwdLeft",
    ];

    /// <summary>
    /// The same ring for a clip set that predates the armed build — <c>Assets/ual-mannequin.glb</c>, whose clips are
    /// the pre-IK set the armed character is generated from.
    /// </summary>
    /// <remarks>
    /// Sector for sector in the same order, so a rig can walk its sectors once and ask for candidates. The two tables
    /// differ only in naming: the armed build renamed the gait set when it baked the rifle hold in.
    /// </remarks>
    public static readonly IReadOnlyList<string> DirectionalWalkFallbacks =
    [
        "Walk_Loop",
        "Walk_Fwd_R_Loop",
        "Walk_R_Loop",
        "Walk_Bwd_R_Loop",
        "Walk_Bwd_Loop",
        "Walk_Bwd_L_Loop",
        "Walk_L_Loop",
        "Walk_Fwd_L_Loop",
    ];

    /// <summary>Every clip that could play a sector's direction, most preferred first.</summary>
    /// <param name="sector">The eight-way sector, 0 forward and clockwise in 45° steps.</param>
    public static IReadOnlyList<string> SectorClipNames(int sector)
    {
        int index = ((sector % 8) + 8) % 8;

        return [DirectionalWalk[index], DirectionalWalkFallbacks[index]];
    }

    /// <summary>The clips that can stand in for a pose, most preferred first.</summary>
    /// <remarks>
    /// A list rather than a name because the clip set is a file and the file can be older than the code: an import
    /// that predates a rename degrades to its previous name instead of to a T-pose, and a pose with nothing to play
    /// is skipped by the rig rather than built empty.
    /// </remarks>
    public static IReadOnlyList<string> ClipNames(LootopiaAvatarPose pose) => pose switch
    {
        LootopiaAvatarPose.Idle => ["Idle", "Idle_Loop"],
        LootopiaAvatarPose.Locomotion => DirectionalWalk,
        LootopiaAvatarPose.Run => ["Run", "Jog_Fwd_Loop"],
        LootopiaAvatarPose.Sprint => ["Sprint", "Sprint_Loop"],
        LootopiaAvatarPose.CrouchIdle => ["CrouchIdle", "Crouch_Idle_Loop"],
        LootopiaAvatarPose.CrouchWalk => ["CrouchWalk", "Crouch_Fwd_Loop"],
        LootopiaAvatarPose.Slide => ["Slide", "Slide_Loop"],

        // The un-armed set has no fall cycle; a jump loop held at its last frame is the closest thing it has to
        // one, and a character that keeps hopping in mid-air is worse than a character that hangs.
        LootopiaAvatarPose.Jump => ["Jump", "Jump_Loop"],
        LootopiaAvatarPose.Fall => ["Fall", "Jump_Loop"],
        _ => [],
    };

    /// <summary>Whether the pose's clip repeats, or plays once and holds its last frame.</summary>
    /// <remarks>
    /// Only the jump is a one-shot: it is the launch, and the fall cycle that follows is the rest of the arc. A
    /// looping jump would restart the launch in mid-air every time the arc outlived the clip.
    /// </remarks>
    public static bool Loops(LootopiaAvatarPose pose) => pose != LootopiaAvatarPose.Jump;

    /// <summary>The ground speed a locomotion cycle was authored for, in metres per second.</summary>
    /// <remarks>
    /// Cadence references, not game speeds: the mocap was recorded at a natural pace, so
    /// <c>speed / ReferenceSpeed</c> is the playback rate that keeps the feet planted. A pose that is not a
    /// locomotion cycle returns zero — there is no cadence to match, and nothing should scale it.
    /// </remarks>
    public static float ReferenceSpeed(LootopiaAvatarPose pose) => pose switch
    {
        LootopiaAvatarPose.Locomotion => 4.0f,
        LootopiaAvatarPose.Run => 7.3f,
        LootopiaAvatarPose.Sprint => 9.3f,
        LootopiaAvatarPose.CrouchWalk => 2.7f,
        _ => 0f,
    };

    /// <summary>
    /// Which pose a situation plays — <c>selectClip</c> reordered into a table, in its order.
    /// </summary>
    /// <remarks>
    /// The order is the rule, not an implementation detail: a fall outranks a jump, both outrank a slide, a slide
    /// outranks a crouch, and sprinting only wins once nothing above it applies and the hands are empty. Reordering
    /// these branches silently changes which clip a character plays in the overlap — being pushed off a ledge while
    /// sliding is not hypothetical in a storm.
    /// </remarks>
    public static LootopiaAvatarPose Select(in LootopiaAvatarSituation situation)
    {
        if (situation.Airborne)
        {
            return situation.AirTime > FallAirTime ? LootopiaAvatarPose.Fall : LootopiaAvatarPose.Jump;
        }

        if (situation.Sliding)
        {
            return LootopiaAvatarPose.Slide;
        }

        if (situation.Crouched)
        {
            return situation.Moving ? LootopiaAvatarPose.CrouchWalk : LootopiaAvatarPose.CrouchIdle;
        }

        if (!situation.Moving)
        {
            // Turning on the spot shuffles rather than pivoting planted feet — the walk cycle is the honest clip
            // for a character whose feet move and whose position does not.
            return situation.TurningInPlace ? LootopiaAvatarPose.Locomotion : LootopiaAvatarPose.Idle;
        }

        if (situation.Sprinting && !situation.Firing)
        {
            // The sprint cycle drops the weapon out of the aim line, so it is not what a sprinting character who is
            // firing should play.
            return LootopiaAvatarPose.Sprint;
        }

        int sector = situation.Sector & 7;
        if (situation.Speed < RunSpeedThreshold || (sector >= 2 && sector <= 6))
        {
            // Slow, or moving sideways or backwards: the ring steps properly in every direction, where the forward
            // run cycle would moonwalk.
            return LootopiaAvatarPose.Locomotion;
        }

        return LootopiaAvatarPose.Run;
    }

    /// <summary>Seconds the crossfade from one pose to another takes.</summary>
    /// <remarks>
    /// A slide gets the fastest blend there is, because its whole job is to be a departure: easing into it reads as
    /// stumbling. Crouching gets the slowest, because the pose changes what the legs are doing without any momentum
    /// to justify a fast cut. Everything else gets <c>clips.ts</c>'s default.
    /// </remarks>
    public static float FadeDuration(LootopiaAvatarPose from, LootopiaAvatarPose to)
    {
        if (to == LootopiaAvatarPose.Slide)
        {
            return 0.07f;
        }

        return IsCrouch(from) || IsCrouch(to) ? 0.17f : 0.14f;
    }

    /// <summary>Whether a pose is one of the two crouched cycles.</summary>
    public static bool IsCrouch(LootopiaAvatarPose pose) =>
        pose is LootopiaAvatarPose.CrouchIdle or LootopiaAvatarPose.CrouchWalk;
}
