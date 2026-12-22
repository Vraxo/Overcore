using AwesomeAssertions;
using Overcore.AI;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AI;

/// <summary>
/// `AIAimTarget` (docs/ai.md §5, docs/rigging.md §5): the blackboard's world aim angles park the
/// marker a `MultiAimConstraint` rig reads — yaw π/2 aims down +X, pitch lifts the marker, and
/// dropping the aiming flag parks it ahead of the owner's facing (identity faces −Z).
/// </summary>
public sealed class AIAimTargetTests
{
    [Fact]
    public void AimMarker_ParksFromBlackboardAngles_AndRestsAheadOfFacingWhenNotAiming()
    {
        using PhysicsSystem physics = new();
        using AudioSystem audio = new();

        GameObject owner = new("Shooter");
        owner.Transform.WorldPosition = new Vector3(1f, 0f, 2f);

        AIController controller = owner.AddComponent<AIController>();
        controller.Tree = new BehaviorTree("Aim", BT.Wait(10f))
            .WithBlackboardEntry(BlackboardEntryDefinition.Float("AimYaw"))
            .WithBlackboardEntry(BlackboardEntryDefinition.Float("AimPitch"))
            .WithBlackboardEntry(BlackboardEntryDefinition.Bool("Aiming"));

        AIAimTarget aim = owner.AddComponent<AIAimTarget>();
        aim.Smoothing = 0f;
        aim.AimHeight = 1.3f;
        aim.AimDistance = 8f;

        Scene scene = new(string.Empty, [owner]);
        scene.Start(physics, audio);

        aim.AimTarget.Should().NotBeNull("the marker is auto-created when none is assigned");
        GameObject marker = aim.AimTarget!;

        Blackboard blackboard = controller.Blackboard;
        blackboard.SetFloat("AimYaw", MathF.PI / 2f);
        blackboard.SetFloat("AimPitch", 0f);
        blackboard.SetBool("Aiming", true);
        scene.Update(0.016f);

        aim.IsAiming.Should().BeTrue();
        aim.AimDirection.X.Should().BeApproximately(1f, 0.001f);
        aim.AimDirection.Y.Should().BeApproximately(0f, 0.001f);
        Vector3 parked = marker.Transform.WorldPosition;
        parked.X.Should().BeApproximately(9f, 0.05f, "1 + 8 m along +X");
        parked.Y.Should().BeApproximately(1.3f, 0.05f);
        parked.Z.Should().BeApproximately(2f, 0.05f);

        blackboard.SetFloat("AimPitch", 0.5f);
        scene.Update(0.016f);

        Vector3 pitched = marker.Transform.WorldPosition;
        pitched.X.Should().BeApproximately(8.02f, 0.05f, "1 + 8·cos(0.5)");
        pitched.Y.Should().BeApproximately(5.14f, 0.05f, "1.3 + 8·sin(0.5)");

        blackboard.SetBool("Aiming", false);
        scene.Update(0.016f);

        aim.IsAiming.Should().BeFalse();
        Vector3 resting = marker.Transform.WorldPosition;
        resting.X.Should().BeApproximately(1f, 0.05f);
        resting.Y.Should().BeApproximately(1.3f, 0.05f);
        resting.Z.Should().BeApproximately(-6f, 0.05f, "parked ahead of the −Z facing, level");
    }
}
