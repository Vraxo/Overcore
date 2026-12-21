using Overcore.AI;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// One offline Lootopia bot — <c>updateBots</c> (<c>src/game/bots.ts</c>) as data on the AI layer:
/// a code-built behavior tree (<see cref="CreateBehavior"/>) ticked by an <see cref="AIController"/>,
/// sight from an <see cref="AIPerception"/>, legs from a <see cref="NavMeshAgent"/>. The numbers are
/// Lootopia's: it aims inside 31 m, approaches between 7–43 m at 3.1 m/s with a sine strafe, fires
/// every 1.4–3.3 s when cover allows with accuracy <c>clamp((32−d)/36, .12, .56)</c> for 8–15
/// shield-first damage. Two deliberate upgrades over the original: the navmesh routes around
/// buildings instead of grinding into them until the stuck-sidestep fires, and every dice roll is a
/// seeded LCG on the blackboard, so a bot's sequence is reproducible (and clone-safe — the tree's
/// delegates carry no per-bot state).
/// </summary>
/// <remarks>
/// Wiring: put this script, an <see cref="AIController"/>, an <see cref="AIPerception"/> and a
/// <see cref="NavMeshAgent"/> on the bot object (agent speed is set to 3.1 for you), set
/// <see cref="PlayerTarget"/> and <see cref="Match"/>, and bake a navmesh over the island. With a
/// <see cref="CharacterController"/> on the object too, the agent stops driving the transform
/// (<c>UpdatePosition=false</c>) and this script feeds its velocity through the controller instead —
/// capsule collision and step-up included, the same deal Rapier's <c>moveBody</c> struck. Per frame
/// it publishes <c>MoveSpeed</c>/<c>MoveSector</c>/<c>Aiming</c> to the blackboard and, when an
/// <see cref="Animator"/> is present, the <c>MoveX</c>/<c>MoveY</c>/<c>Aiming</c> parameters a
/// locomotion rig consumes (the same ring <see cref="LootopiaRemoteAvatar"/> drives for peers).
/// Aim angles ride the blackboard (<c>AimYaw</c>/<c>AimPitch</c>); add an <see cref="AIAimTarget"/>
/// when the bot wears a rig, and it parks the marker the aim constraints read (docs/rigging.md §5).
/// </remarks>
public sealed class LootopiaBotController : Script
{
    /// <summary>The object perception hunts. Set by the spawner; registered in <see cref="Start"/>.</summary>
    public GameObject? PlayerTarget { get; set; }

    /// <summary>The match whose local player this bot shoots. Falls back to a same-object <see cref="LootopiaMatch"/>.</summary>
    public LootopiaMatch? Match { get; set; }

    /// <summary>Bot locomotion speed (Lootopia's bots run at 3.1 m/s).</summary>
    public float BotSpeed { get; set; } = 3.1f;

    /// <summary>Seed for the bot's dice (first-shot delay, shot cadence, accuracy, damage). 0 derives one from the object's name.</summary>
    public int RandomSeed { get; set; }

    /// <summary>
    /// Replaces the cover raycast: given the bot's eye, the player's chest, the bot and the player,
    /// true when something blocks the shot. Null casts a real ray. Tests inject <c>false</c>.
    /// </summary>
    [HideInInspector]
    public Func<Vector3, Vector3, GameObject, GameObject, bool>? CoverBlockedOverride { get; set; }

    private AIController? _controller;
    private AIPerception? _perception;
    private NavMeshAgent? _agent;
    private CharacterController? _motor;
    private Animator? _animator;

    /// <summary>Horizontal speed the agent is currently steering at, m/s.</summary>
    [HideInInspector]
    public float CurrentSpeed { get; private set; }

    /// <summary>Lootopia's 8-way movement sector of the last tick's velocity (0 forward).</summary>
    [HideInInspector]
    public int MoveSector { get; private set; }

    /// <summary>True while the bot's driver considers the player in aim range.</summary>
    [HideInInspector]
    public bool IsAiming { get; private set; }

    /// <summary>Shots the driver has attempted (whether or not cover/accuracy let them land).</summary>
    [HideInInspector]
    public int ShotsFired { get; private set; }

    public override void Start()
    {
        base.Start();
        _controller = GameObject?.GetComponent<AIController>();
        _perception = GameObject?.GetComponent<AIPerception>();
        _agent = GameObject?.GetComponent<NavMeshAgent>();
        _motor = GameObject?.GetComponent<CharacterController>();
        _animator = GameObject?.GetComponent<Animator>();
        Match ??= GameObject?.GetComponent<LootopiaMatch>();

        if (_controller is null)
        {
            return;
        }

        if (_agent is not null)
        {
            _agent.Speed = BotSpeed;
            if (_motor is not null)
            {
                _agent.UpdatePosition = false;
            }
        }

        if (_controller.Tree is null)
        {
            _controller.RunBehaviorTree(CreateBehavior(Match, CoverBlockedOverride));
        }

        // Per-bot seeds (the original: cooldown 0.6+rand at spawn, strafe phase from the actor id).
        Blackboard blackboard = _controller.Blackboard;
        int seed = RandomSeed != 0 ? RandomSeed : DeriveSeed(GameObject?.Name ?? "BOT");
        var initRandom = new Random(seed);
        blackboard.SetInt("BotSeed", initRandom.Next());
        blackboard.SetFloat("NextAttackAt", 0.6f + initRandom.NextSingle());
        string botName = GameObject?.Name ?? string.Empty;
        blackboard.SetFloat("StrafePhase", botName.Length > 0 ? botName[0] : 0);

        if (PlayerTarget is not null)
        {
            _perception?.RegisterTarget(PlayerTarget);
            _controller.SetTarget(PlayerTarget);
        }
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (_controller is null || GameObject is null)
        {
            return;
        }

        Vector3 velocity = _agent?.Velocity ?? Vector3.Zero;
        CurrentSpeed = MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);

        if (CurrentSpeed > 0.35f)
        {
            Vector3 forward = Transform.Forward;
            float yaw = MathF.Atan2(forward.X, forward.Z);
            MoveSector = LootopiaAngles.SectorFromVelocity(velocity.X, velocity.Z, yaw);
        }

        if (_controller.IsRunningTree)
        {
            Blackboard blackboard = _controller.Blackboard;
            blackboard.SetFloat("MoveSpeed", CurrentSpeed);
            blackboard.SetInt("MoveSector", MoveSector);
            IsAiming = blackboard.GetBool("Aiming");
            ShotsFired = blackboard.GetInt("ShotsFired");
        }

        if (_animator is not null)
        {
            float magnitude = CurrentSpeed > 0.3f ? Math.Clamp(CurrentSpeed / 8f, 0f, 1f) : 0f;
            (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(MoveSector);
            _animator.SetFloat("MoveX", directionX * magnitude, 0.12f, deltaTime);
            _animator.SetFloat("MoveY", directionY * magnitude, 0.12f, deltaTime);
            _animator.SetBool("Aiming", IsAiming);
            _animator.SetBool("Crouched", false);
            _animator.SetBool("Sliding", false);
            _animator.SetBool("Airborne", false);
        }
    }

    public override void LateUpdate()
    {
        base.LateUpdate();
        if (_motor is null || _agent is null)
        {
            return;
        }

        // The Unity-standard split: the agent plans and steers, the character controller collides.
        Vector3 velocity = _agent.Velocity;
        _motor.SimpleMove(new Vector3(velocity.X, 0f, velocity.Z));
    }

    /// <summary>
    /// Lootopia's bot behavior as a tree: while the player is known, a service drives aim, the
    /// strafe destination and fire, and a MoveTo chases that destination; otherwise the bot stands
    /// down. Built in code because the driver service is a delegate — the tree is stateless apart
    /// from the blackboard, so one asset instance per bot is just clones with fresh memory.
    /// </summary>
    public static BehaviorTree CreateBehavior(
        LootopiaMatch? match = null,
        Func<Vector3, Vector3, GameObject, GameObject, bool>? coverBlocked = null)
    {
        var driver = new CustomService("BotDriver", (context, _) => TickBot(context, match, coverBlocked));

        var chase = new BTSequence(new MoveToTask(vectorKey: "MoveDestination", acceptRadius: 0.5f));
        chase.WithService(driver);
        chase.WithDecorator(new BlackboardBoolDecorator("TargetKnown", expected: true) { AbortRunning = true });

        var standDown = BT.Custom("StandDown", (context, _) =>
        {
            if (context.Agent is { } agent)
            {
                agent.IsStopped = true;
            }

            context.Blackboard.SetBool("Aiming", false);
            return BTStatus.Success;
        });

        BehaviorTree tree = new("LootopiaBot", new BTSelector(chase, standDown));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Object("Target"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Bool("TargetKnown"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Vector("MoveDestination"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Bool("Aiming"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Float("AimYaw"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Float("AimPitch"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Float("NextAttackAt"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Float("MoveSpeed"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Int("MoveSector"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Int("BotSeed"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Int("ShotsFired"));
        tree.WithBlackboardEntry(BlackboardEntryDefinition.Float("StrafePhase"));
        return tree;
    }

    /// <summary>One bot-driver service tick: Lootopia's per-bot block in <c>updateBots</c>, minus the host plumbing.</summary>
    private static void TickBot(
        BTContext context,
        LootopiaMatch? match,
        Func<Vector3, Vector3, GameObject, GameObject, bool>? coverBlocked)
    {
        Blackboard blackboard = context.Blackboard;
        GameObject? bot = context.Owner;
        GameObject? target = blackboard.GetObject("Target");
        Vector3 botPosition = context.OwnerPosition;

        if (bot is null || target is null)
        {
            blackboard.SetBool("Aiming", false);
            blackboard.SetVector("MoveDestination", botPosition);
            return;
        }

        Vector3 targetPosition = target.Transform.WorldPosition;
        Vector3 toPlayer = targetPosition - botPosition;
        float distance = toPlayer.Length();

        bool aiming = distance < 31f;
        blackboard.SetBool("Aiming", aiming);
        if (aiming && distance > 1e-4f)
        {
            blackboard.SetFloat("AimYaw", MathF.Atan2(toPlayer.X, toPlayer.Z));
            float pitch = MathF.Atan2((targetPosition.Y + 1.02f) - (botPosition.Y + 1.3f), distance);
            blackboard.SetFloat("AimPitch", Math.Clamp(pitch, -0.5f, 0.5f));
        }

        // Approach band 7–43 m: toward the player at 0.76 weight plus the sine strafe; stand otherwise.
        Vector3 destination = botPosition;
        if (distance < 43f && distance > 7f)
        {
            Vector3 direction = toPlayer / distance;
            float strafe = MathF.Sin(context.Elapsed * 1.4f + blackboard.GetFloat("StrafePhase")) * 0.4f;
            var perpendicular = new Vector3(-direction.Z, 0f, direction.X);
            Vector3 desired = (direction * 0.76f) + (perpendicular * strafe);
            if (desired.LengthSquared() > 1e-8f)
            {
                destination = botPosition + (Vector3.Normalize(desired) * 10f);
            }
        }

        blackboard.SetVector("MoveDestination", destination);

        if (aiming && match is not null && context.Elapsed >= blackboard.GetFloat("NextAttackAt"))
        {
            blackboard.SetFloat("NextAttackAt", context.Elapsed + 1.4f + (NextRandom01(blackboard) * 1.9f));
            blackboard.SetInt("ShotsFired", blackboard.GetInt("ShotsFired") + 1);

            Vector3 eye = botPosition + new Vector3(0f, 1.3f, 0f);
            Vector3 chest = targetPosition + new Vector3(0f, 1.02f, 0f);
            bool blocked = coverBlocked is not null
                ? coverBlocked(eye, chest, bot, target)
                : DefaultCoverBlocked(eye, chest, bot, target);
            float accuracy = Math.Clamp((32f - distance) / 36f, 0.12f, 0.56f);
            if (!blocked && NextRandom01(blackboard) < accuracy)
            {
                float damage = 8f + MathF.Floor(NextRandom01(blackboard) * 8f);
                match.DamageLocalPlayer(damage, "UNDER FIRE");
            }
        }
    }

    /// <summary>Cover raycast: blocked when world geometry (not bot, not player) stands between eye and chest.</summary>
    private static bool DefaultCoverBlocked(Vector3 eye, Vector3 targetChest, GameObject bot, GameObject target)
    {
        Vector3 delta = targetChest - eye;
        float distance = delta.Length();
        if (distance <= 1e-3f)
        {
            return false;
        }

        RaycastHit[] hits = Physics.RaycastAll(
            eye, delta / distance, distance, ~0, QueryTriggerInteraction.Ignore);
        foreach (RaycastHit hit in hits)
        {
            GameObject? hitObject = hit.Collider?.GameObject;
            if (hitObject is null || ReferenceEquals(hitObject, bot) || ReferenceEquals(hitObject, target))
            {
                continue;
            }

            if (hit.Distance < distance - 0.05f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Seeded LCG step on the blackboard (Numerical Recipes constants) — the bot's only dice.</summary>
    private static float NextRandom01(Blackboard blackboard)
    {
        uint state = unchecked((uint)blackboard.GetInt("BotSeed"));
        state = (state * 1664525u) + 1013904223u;
        blackboard.SetInt("BotSeed", unchecked((int)state));
        return (state >> 8) * (1f / 16777216f);
    }

    private static int DeriveSeed(string name)
    {
        int hash = 17;
        foreach (char c in name)
        {
            hash = (hash * 31) + c;
        }

        return hash == 0 ? 1 : hash;
    }
}
