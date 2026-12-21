using AwesomeAssertions;
using Overcore.AI;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Navigation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AI;

/// <summary>
/// `AIController` + `AIPerception` on a real scene (docs/ai.md §4–5): perception publishes the
/// sensed target onto the controller's blackboard (and clears it after the memory expires),
/// the controller walks its `NavMeshAgent` to the blackboard destination end to end, and the
/// hearing sense senses sounds through walls inside its loudness-scaled range. Note the engine
/// convention used throughout: identity rotation faces −Z (`Transform.Forward` is −Z rotated),
/// so "ahead" in these tests is −Z.
/// </summary>
public sealed class AIControllerTests : IDisposable
{
    public AIControllerTests() => NavMesh.RemoveAllNavMeshData();

    public void Dispose() => NavMesh.RemoveAllNavMeshData();

    private static GameObject CreateGroundPlane(float size = 40f)
    {
        GameObject ground = new("Ground");
        ground.Transform.WorldPosition = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent(new BoxCollider { Size = new Vector3(size, 1f, size) });
        return ground;
    }

    private static GameObject CreateNpcWithAgent(string name, Vector3 position)
    {
        GameObject npc = new(name);
        npc.Transform.WorldPosition = position;
        NavMeshAgent agent = npc.AddComponent<NavMeshAgent>();
        agent.Speed = 5f;
        agent.StoppingDistance = 0.4f;
        return npc;
    }

    [Fact]
    public void Controller_WalksTheAgentToItsBlackboardDestination()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject ground = CreateGroundPlane();
        NavMeshSurface surface = ground.AddComponent<NavMeshSurface>();
        surface.AgentRadius = 0.4f;
        surface.CellSize = 0.25f;
        surface.BuildNavMesh([ground]);

        GameObject npc = CreateNpcWithAgent("Walker", new Vector3(0f, 0f, 0f));
        AIController controller = npc.AddComponent<AIController>();
        controller.Tree = new BehaviorTree("WalkThere", BT.MoveToVector("Goal", 0.5f))
            .WithBlackboardEntry(BlackboardEntryDefinition.Vector("Goal", new Vector3(6f, 0f, 0f)));

        Scene scene = new(string.Empty, [ground, npc]);
        scene.Start(physics, audio);

        for (int i = 0; i < 200 && controller.LastStatus != BTStatus.Success; i++)
        {
            scene.Update(0.05f);
        }

        controller.LastStatus.Should().Be(BTStatus.Success, "MoveTo reports arrival inside its accept radius");
        npc.Transform.WorldPosition.X.Should().BeGreaterThan(5f, "the agent walked to the goal");
        npc.Transform.Forward.X.Should().BeGreaterThan(0.7f,
            "the agent's UpdateRotation faces it along its travel (+X) under the engine's −Z-forward convention");
    }

    [Fact]
    public void Perception_PublishesTheSensedTarget_AndClearsItAfterMemoryExpires()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject ground = CreateGroundPlane();
        GameObject npc = CreateNpcWithAgent("Watcher", new Vector3(0f, 0f, 0f));
        GameObject prey = new("Prey");
        prey.Transform.WorldPosition = new Vector3(0f, 0f, -5f);

        AIController controller = npc.AddComponent<AIController>();
        controller.Tree = new BehaviorTree("Idle", BT.Wait(1f));
        AIPerception perception = npc.AddComponent<AIPerception>();
        perception.SightRange = 10f;
        perception.PerceptionInterval = 0f;
        perception.LineOfSightOverride = (_, _) => true;
        perception.RegisterTarget(prey);

        Scene scene = new(string.Empty, [ground, npc, prey]);
        scene.Start(physics, audio);

        scene.Update(0.016f);

        controller.Blackboard.GetObject("Target").Should().BeSameAs(prey);
        controller.Blackboard.GetBool("TargetKnown").Should().BeTrue();
        controller.Blackboard.GetVector("LastKnownTargetPosition").Z.Should().BeApproximately(-5f, 0.01f);

        // Out of range: the target stays known through the memory window, then clears — while
        // LastKnownTargetPosition keeps the final sighting for whoever investigates it.
        prey.Transform.WorldPosition = new Vector3(0f, 0f, -40f);
        scene.Update(0.25f);
        controller.Blackboard.GetBool("TargetKnown").Should().BeTrue("memory holds the last sighting");

        for (int i = 0; i < 20 && controller.Blackboard.GetBool("TargetKnown"); i++)
        {
            scene.Update(0.25f);
        }

        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse();
        controller.Blackboard.GetObject("Target").Should().BeNull();
        controller.Blackboard.GetVector("LastKnownTargetPosition").Z.Should().BeApproximately(-5f, 0.01f);
    }

    [Fact]
    public void Perception_ConeRejectsTargetsBehindTheObserver()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject ground = CreateGroundPlane();
        GameObject npc = CreateNpcWithAgent("Watcher", new Vector3(0f, 0f, 0f));
        // The observer faces −Z (identity rotation); the prey is behind at +Z.
        GameObject prey = new("Prey");
        prey.Transform.WorldPosition = new Vector3(0f, 0f, 5f);

        AIController controller = npc.AddComponent<AIController>();
        controller.Tree = new BehaviorTree("Idle", BT.Wait(1f));
        AIPerception perception = npc.AddComponent<AIPerception>();
        perception.SightRange = 10f;
        perception.PerceptionInterval = 0f;
        perception.LineOfSightOverride = (_, _) => true;
        perception.RegisterTarget(prey);

        Scene scene = new(string.Empty, [ground, npc, prey]);
        scene.Start(physics, audio);
        scene.Update(0.016f);

        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse();
    }

    [Fact]
    public void Hearing_SensesASoundBehindTheObserver_AndPublishesIt()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject npc = CreateNpcWithAgent("Listener", new Vector3(0f, 0f, 0f));
        GameObject prey = new("Noisy");
        prey.Transform.WorldPosition = new Vector3(0f, 0f, 8f);

        AIController controller = npc.AddComponent<AIController>();
        controller.Tree = new BehaviorTree("Idle", BT.Wait(1f));
        AIPerception perception = npc.AddComponent<AIPerception>();
        perception.PerceptionInterval = 0f;
        perception.HearingRange = 15f;
        perception.LineOfSightOverride = (_, _) => false;

        Scene scene = new(string.Empty, [npc, prey]);
        scene.Start(physics, audio);

        // The prey is behind the cone (−Z facing) with no line of sight: sight never senses it.
        scene.Update(0.016f);
        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse();

        perception.ReportSound(prey, prey.Transform.WorldPosition).Should().BeTrue();
        scene.Update(0.016f);

        perception.IsHeard(prey).Should().BeTrue();
        controller.Blackboard.GetObject("HeardTarget").Should().BeSameAs(prey);
        controller.Blackboard.GetBool("TargetHeard").Should().BeTrue();
        controller.Blackboard.GetVector("LastHeardPosition").Z.Should().BeApproximately(8f, 0.01f);
        controller.Blackboard.GetBool("TargetKnown").Should().BeTrue("a heard source is a perceived stimulus");
    }

    [Fact]
    public void Hearing_LoudnessScalesRange_AndMemoryExpires()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject npc = CreateNpcWithAgent("Listener", new Vector3(0f, 0f, 0f));
        GameObject far = new("Far");
        far.Transform.WorldPosition = new Vector3(0f, 0f, 8f);
        GameObject near = new("Near");
        near.Transform.WorldPosition = new Vector3(0f, 0f, 4f);

        AIController controller = npc.AddComponent<AIController>();
        controller.Tree = new BehaviorTree("Idle", BT.Wait(1f));
        AIPerception perception = npc.AddComponent<AIPerception>();
        perception.PerceptionInterval = 0f;
        perception.HearingRange = 20f;
        perception.HearingMemoryTime = 0.5f;
        perception.LoseSightTime = 0.5f;
        perception.LineOfSightOverride = (_, _) => false;

        Scene scene = new(string.Empty, [npc, far, near]);
        scene.Start(physics, audio);
        scene.Update(0.016f);

        // A quarter-loudness sound at 20 m range reaches 5 m: 8 m is out of earshot, 4 m is not.
        perception.ReportSound(far, far.Transform.WorldPosition, loudness: 0.25f).Should().BeFalse();
        perception.ReportSound(near, near.Transform.WorldPosition, loudness: 0.25f).Should().BeTrue();
        perception.IsHeard(far).Should().BeFalse();
        perception.IsHeard(near).Should().BeTrue();

        for (int i = 0; i < 40; i++)
        {
            scene.Update(0.05f);
        }

        perception.IsHeard(near).Should().BeFalse("hearing memory (0.5 s) plus sight memory (0.5 s) have both lapsed");
        controller.Blackboard.GetBool("TargetHeard").Should().BeFalse();
        controller.Blackboard.GetObject("HeardTarget").Should().BeNull();
    }
}
