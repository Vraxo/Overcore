using AwesomeAssertions;
using Overcore.AI;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Navigation;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AI;

/// <summary>
/// The Lootopia offline bot on the AI layer (docs/ai.md §5): a seeded bot with clear aim and line
/// of sight rolls hits on the original cadence and damages the local player through the match
/// rules (shield first); with its perception cone turned away, or with cover in between, it never
/// fires. Seed 18's first attack lands at ~0.7 s (nothing damages the player before the first
/// cadence slot); the bot strafes and closes distance while it fires, so later accuracy rolls
/// vary with live range. The engine faces −Z at identity rotation, so
/// "ahead" here is −Z: the player waits at (0, 0, −10).
/// </summary>
public sealed class LootopiaBotTests : IDisposable
{
    public LootopiaBotTests() => NavMesh.RemoveAllNavMeshData();

    public void Dispose() => NavMesh.RemoveAllNavMeshData();

    private static (Scene Scene, AIController Controller) CreateBotScenario(
        PhysicsSystem physics,
        AudioSystem audio,
        LootopiaMatch match,
        Vector3 botPosition,
        Quaternion botRotation,
        bool withCoverWall)
    {
        // DamageLocalPlayer is gated on the match being Active (and alive): a bare match
        // instance never damages anyone, so start the match the way the game does.
        match.StartMatch();

        GameObject ground = new("Ground");
        ground.Transform.WorldPosition = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent(new BoxCollider { Size = new Vector3(60f, 1f, 60f) });
        NavMeshSurface surface = ground.AddComponent<NavMeshSurface>();
        surface.AgentRadius = 0.5f;
        surface.CellSize = 0.5f;
        surface.BuildNavMesh([ground]);

        GameObject player = new("Player");
        player.Transform.WorldPosition = new Vector3(0f, 0f, -10f);

        GameObject botObject = new("Bot");
        botObject.Transform.WorldPosition = botPosition;
        botObject.Transform.WorldRotation = botRotation;
        NavMeshAgent agent = botObject.AddComponent<NavMeshAgent>();
        agent.Speed = 3.1f;
        agent.StoppingDistance = 0.5f;

        AIController controller = botObject.AddComponent<AIController>();
        AIPerception perception = botObject.AddComponent<AIPerception>();
        perception.PerceptionInterval = 0f;

        LootopiaBotController bot = botObject.AddComponent<LootopiaBotController>();
        bot.RandomSeed = 18;
        bot.PlayerTarget = player;
        bot.Match = match;

        List<GameObject> objects = [ground, player, botObject];
        if (withCoverWall)
        {
            GameObject wall = new("CoverWall");
            wall.Transform.WorldPosition = new Vector3(0f, 1.5f, -5f);
            wall.AddComponent(new BoxCollider { Size = new Vector3(10f, 3f, 0.5f) });
            objects.Add(wall);
        }

        Scene scene = new(string.Empty, objects);
        scene.Start(physics, audio);
        return (scene, controller);
    }

    [Fact]
    public void Bot_WithAimAndCoverClear_FiresOnCadenceAndBreaksTheShield()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        LootopiaMatch match = new();

        (Scene scene, AIController controller) =
            CreateBotScenario(physics, audio, match, new Vector3(0f, 0f, 0f), Quaternion.Identity, withCoverWall: false);

        // Before the first cadence slot (~0.7 s for seed 18) the player is untouched.
        for (int i = 0; i < 20; i++)
        {
            scene.Update(0.016f);
        }

        match.Shield.Should().Be(50f);
        MathF.Abs(controller.Blackboard.GetFloat("AimYaw")).Should().BeGreaterThan(3.0f, "the player is dead ahead (−Z is yaw ±π)");
        controller.Blackboard.GetBool("TargetKnown").Should().BeTrue();

        // The bot keeps firing on its seeded cadence (1.4–3.3 s) and eventually breaks the
        // 50-point shield. The exact hit sequence depends on live movement (accuracy varies
        // with distance, and a blocked attempt does not consume an accuracy roll), so this
        // asserts the eventual outcome inside a generous bound (~96 s of sim time; the
        // expected break is well inside 30 s) rather than a fixed frame count.
        for (int i = 0; i < 6000 && match.Shield > 0f; i++)
        {
            scene.Update(0.016f);
        }

        int shots = controller.Blackboard.GetInt("ShotsFired");
        bool aiming = controller.Blackboard.GetBool("Aiming");
        bool known = controller.Blackboard.GetBool("TargetKnown");
        float nextAttackAt = controller.Blackboard.GetFloat("NextAttackAt");
        Vector3 botPos = controller.GameObject!.Transform.WorldPosition;
        Vector3 fwd = controller.GameObject!.Transform.Forward;
        float distToPlayer = Vector3.Distance(botPos, new Vector3(0f, 0f, -10f));
        match.Shield.Should().Be(0f,
            $"diagnostics: shots={shots}, aiming={aiming}, targetKnown={known}, " +
            $"nextAttackAt={nextAttackAt:F2}, botPos=({botPos.X:F2},{botPos.Y:F2},{botPos.Z:F2}), " +
            $"fwd=({fwd.X:F2},{fwd.Y:F2},{fwd.Z:F2}), dist={distToPlayer:F2}, " +
            $"aimYaw={controller.Blackboard.GetFloat("AimYaw"):F2}");
        match.Health.Should().BeLessThan(100f);
    }

    [Fact]
    public void Bot_FacingAway_NeverFires()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        LootopiaMatch match = new();

        // Facing +Z (180° yaw from identity): the player at −Z is behind the 60° perception cone.
        Quaternion away = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        (Scene scene, AIController controller) =
            CreateBotScenario(physics, audio, match, new Vector3(0f, 0f, 0f), away, withCoverWall: false);

        for (int i = 0; i < 200; i++)
        {
            scene.Update(0.016f);
        }

        match.Shield.Should().Be(50f);
        match.Health.Should().Be(100f);
        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse();
    }

    [Fact]
    public void Bot_BehindCover_NeverFires()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        LootopiaMatch match = new();

        (Scene scene, AIController controller) =
            CreateBotScenario(physics, audio, match, new Vector3(0f, 0f, 0f), Quaternion.Identity, withCoverWall: true);

        for (int i = 0; i < 200; i++)
        {
            scene.Update(0.016f);
        }

        match.Shield.Should().Be(50f);
        match.Health.Should().Be(100f);
        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse("the wall blocks the sight raycast before it can block a shot");
    }
}
