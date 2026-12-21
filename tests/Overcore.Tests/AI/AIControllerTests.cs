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
/// sensed target onto the controller's blackboard (and clears it after the memory expires), and
/// the controller walks its `NavMeshAgent` to the blackboard destination end to end.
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
        controller.Behavior = new BehaviorTree("WalkThere", BT.MoveTo("Goal"))
        {
            BlackboardSchema = [BlackboardEntryDefinition.Vector("Goal", new Vector3(6f, 0f, 0f))],
        };

        Scene scene = new(string.Empty, [ground, npc]);
        scene.Start(physics, audio);

        for (int i = 0; i < 200; i++)
        {
            scene.Update(0.05f);
            if (controller.Blackboard.GetFloat(MoveToTask.ReachedKey) > 0.5f)
            {
                break;
            }
        }

        controller.Blackboard.GetFloat(MoveToTask.ReachedKey).Should().Be(1f);
        npc.Transform.WorldPosition.X.Should().BeGreaterThan(5f, "the agent walked to the goal");
    }

    [Fact]
    public void Perception_PublishesTheSensedTarget_AndClearsItAfterMemoryExpires()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject ground = CreateGroundPlane();
        GameObject npc = CreateNpcWithAgent("Watcher", new Vector3(0f, 0f, 0f));
        GameObject prey = new("Prey");
        prey.Transform.WorldPosition = new Vector3(0f, 0f, 5f);

        AIController controller = npc.AddComponent<AIController>();
        controller.Behavior = new BehaviorTree("Idle", BT.Wait(1f));
        AIPerception perception = npc.AddComponent<AIPerception>();
        perception.SightRange = 10f;
        perception.ScanInterval = 0f;
        perception.LineOfSightOverride = (_, _) => true;

        Scene scene = new(string.Empty, [ground, npc, prey]);
        scene.Start(physics, audio);

        scene.Update(0.016f);

        controller.Blackboard.GetObject("Target").Should().BeSameAs(prey);
        controller.Blackboard.GetBool("TargetKnown").Should().BeTrue();
        controller.Blackboard.GetVector("LastKnownTargetPosition").Z.Should().BeApproximately(5f, 0.01f);

        // Out of range: the target stays known through the memory window, then clears.
        prey.Transform.WorldPosition = new Vector3(0f, 0f, 40f);
        scene.Update(0.25f);
        controller.Blackboard.GetBool("TargetKnown").Should().BeTrue("memory holds the last sighting");

        for (int i = 0; i < 20 && controller.Blackboard.GetBool("TargetKnown"); i++)
        {
            scene.Update(0.25f);
        }

        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse();
        controller.Blackboard.GetObject("Target").Should().BeNull();
    }

    [Fact]
    public void Perception_ConeRejectsTargetsBehindTheObserver()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject ground = CreateGroundPlane();
        GameObject npc = CreateNpcWithAgent("Watcher", new Vector3(0f, 0f, 0f));
        // The observer faces +Z (identity rotation); the prey is behind at -Z.
        GameObject prey = new("Prey");
        prey.Transform.WorldPosition = new Vector3(0f, 0f, -5f);

        AIController controller = npc.AddComponent<AIController>();
        controller.Behavior = new BehaviorTree("Idle", BT.Wait(1f));
        AIPerception perception = npc.AddComponent<AIPerception>();
        perception.SightRange = 10f;
        perception.ScanInterval = 0f;
        perception.LineOfSightOverride = (_, _) => true;

        Scene scene = new(string.Empty, [ground, npc, prey]);
        scene.Start(physics, audio);
        scene.Update(0.016f);

        controller.Blackboard.GetBool("TargetKnown").Should().BeFalse();
    }
}
