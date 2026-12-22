using AwesomeAssertions;
using Overcore.AI;
using Overcore.Core;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AI;

/// <summary>
/// The behavior-tree runtime (docs/ai.md §2): sequence/selector cursor semantics, wait timing on
/// the instance clock, decorator gating and abort-running, cooldown windows, services ticking
/// alongside a running child, and per-instance cloning (one asset, independent runs).
/// </summary>
public sealed class BehaviorTreeTests
{
    private static (BehaviorTreeInstance Instance, BTContext Context) MakeRunner(
        BTNode root,
        params BlackboardEntryDefinition[] schema)
    {
        BehaviorTree tree = new("Test", root);
        foreach (BlackboardEntryDefinition entry in schema)
        {
            tree.BlackboardSchema.Add(entry);
        }

        BehaviorTreeInstance instance = tree.CreateInstance();
        return (instance, new BTContext(instance.Blackboard));
    }

    [Fact]
    public void Sequence_RunsChildrenInOrderAcrossTicks_ThenSucceeds()
    {
        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            BT.Sequence(BT.Wait(0.05f), new SetBoolTask("Done", true)),
            BlackboardEntryDefinition.Bool("Done"));

        instance.Tick(context, 0.02f).Should().Be(BTStatus.Running);
        instance.Tick(context, 0.02f).Should().Be(BTStatus.Running);
        instance.Tick(context, 0.02f).Should().Be(BTStatus.Success);
        instance.Blackboard.GetBool("Done").Should().BeTrue();
    }

    [Fact]
    public void Selector_FallsThroughFailure_ToFirstSuccess()
    {
        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            BT.Selector(
                BT.Custom("AlwaysFail", (_, _) => BTStatus.Failure),
                new SetBoolTask("Chosen", true)),
            BlackboardEntryDefinition.Bool("Chosen"));

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Success);
        instance.Blackboard.GetBool("Chosen").Should().BeTrue();
    }

    [Fact]
    public void Sequence_FirstFailureFailsTheSequence_AndSkipsTheRest()
    {
        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            BT.Sequence(
                BT.Custom("AlwaysFail", (_, _) => BTStatus.Failure),
                new SetBoolTask("Reached", true)),
            BlackboardEntryDefinition.Bool("Reached"));

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Failure);
        instance.Blackboard.GetBool("Reached").Should().BeFalse();
    }

    [Fact]
    public void DecoratorGate_FailureSkipsTheInnerNodeEntirely()
    {
        int ticks = 0;
        CustomTask inner = new("Inner", (_, _) =>
        {
            ticks++;
            return BTStatus.Success;
        });
        inner.WithDecorator(new BlackboardBoolDecorator("Allowed", expected: true));

        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            inner,
            BlackboardEntryDefinition.Bool("Allowed"));

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Failure);
        ticks.Should().Be(0);

        instance.Blackboard.SetBool("Allowed", true);
        instance.Tick(context, 0.016f).Should().Be(BTStatus.Success);
        ticks.Should().Be(1);
    }

    [Fact]
    public void AbortRunningDecorator_AbortsTheRunningNodeWhenItsConditionGoesFalse()
    {
        int ticks = 0;
        int aborts = 0;
        CustomTask inner = new("Runner", (_, _) =>
        {
            ticks++;
            return BTStatus.Running;
        }, _ => aborts++);
        inner.WithDecorator(new BlackboardBoolDecorator("Allowed", expected: true) { AbortRunning = true });

        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            inner,
            BlackboardEntryDefinition.Bool("Allowed", true));

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Running);
        ticks.Should().Be(1);

        instance.Blackboard.SetBool("Allowed", false);
        instance.Tick(context, 0.016f).Should().Be(BTStatus.Failure);
        ticks.Should().Be(1, "an aborted node is not ticked again that frame");
        aborts.Should().Be(1);
        inner.IsRunning.Should().BeFalse();
    }

    [Fact]
    public void CooldownDecorator_BlocksReentryUntilTheWindowPasses()
    {
        CustomTask inner = new("Instant", (_, _) => BTStatus.Success);
        inner.WithDecorator(new CooldownDecorator(0.5f));

        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(inner);

        instance.Tick(context, 0.1f).Should().Be(BTStatus.Success, "the first entry always passes");
        instance.Tick(context, 0.1f).Should().Be(BTStatus.Failure, "inside the cooldown window");
        instance.Tick(context, 0.3f).Should().Be(BTStatus.Failure);
        instance.Tick(context, 0.1f).Should().Be(BTStatus.Success, "the window has passed (0.6 >= 0.1 + 0.5)");
    }

    [Fact]
    public void CompareAndInRangeDecorators_ReadTheBlackboardAndTheWorld()
    {
        GameObject owner = new("Owner");
        GameObject near = new("Near");
        near.Transform.WorldPosition = new Vector3(3f, 0f, 0f);

        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            BT.Selector(
                new SetBoolTask("Wrong", true).WithDecorator(new BlackboardCompareDecorator("Hp", BTCompareOp.Greater, 50f)),
                new SetBoolTask("Right", true).WithDecorator(
                    new InRangeDecorator("Target", maxDistance: 10f))),
            BlackboardEntryDefinition.Float("Hp", 10f),
            BlackboardEntryDefinition.Bool("Wrong"),
            BlackboardEntryDefinition.Bool("Right"),
            BlackboardEntryDefinition.Object("Target"));
        context = new BTContext(instance.Blackboard, owner);
        instance.Blackboard.SetObject("Target", near);

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Success);
        instance.Blackboard.GetBool("Wrong").Should().BeFalse();
        instance.Blackboard.GetBool("Right").Should().BeTrue();
    }

    [Fact]
    public void Services_TickAlongsideARunningChild()
    {
        int serviceTicks = 0;
        BTSequence sequence = new(new CustomTask("Hang", (_, _) => BTStatus.Running));
        sequence.WithService(BT.Service("Counter", (_, _) => serviceTicks++));

        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(sequence);

        instance.Tick(context, 0.016f).Should().Be(BTStatus.Running);
        instance.Tick(context, 0.016f).Should().Be(BTStatus.Running);
        instance.Tick(context, 0.016f).Should().Be(BTStatus.Running);
        serviceTicks.Should().Be(3);
    }

    [Fact]
    public void MoveTargetService_CopiesTheObjectPositionIntoTheVectorKey()
    {
        GameObject target = new("Target");
        target.Transform.WorldPosition = new Vector3(4f, 1f, -2f);

        BTSequence sequence = new(BT.Custom("Hang", (_, _) => BTStatus.Running));
        sequence.WithService(new MoveTargetService("Target", "Destination"));

        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            sequence,
            BlackboardEntryDefinition.Object("Target"),
            BlackboardEntryDefinition.Vector("Destination"));
        instance.Blackboard.SetObject("Target", target);

        instance.Tick(context, 0.016f);
        instance.Blackboard.GetVector("Destination").Should().Be(new Vector3(4f, 1f, -2f));
    }

    [Fact]
    public void InstancesOfOneAsset_RunIndependently()
    {
        BehaviorTree tree = new("Shared", BT.Sequence(BT.Wait(0.1f), new SetFloatTask("Speed", 5f)));
        tree.BlackboardSchema.Add(BlackboardEntryDefinition.Float("Speed", 1f));

        BehaviorTreeInstance first = tree.CreateInstance();
        BehaviorTreeInstance second = tree.CreateInstance();
        BTContext firstContext = new(first.Blackboard);
        BTContext secondContext = new(second.Blackboard);

        first.Tick(firstContext, 0.06f).Should().Be(BTStatus.Running);
        first.Tick(firstContext, 0.06f).Should().Be(BTStatus.Success);
        first.Blackboard.GetFloat("Speed").Should().Be(5f);

        second.Tick(secondContext, 0.06f).Should().Be(BTStatus.Running, "the sibling run has its own wait cursor");
        second.Blackboard.GetFloat("Speed").Should().Be(1f, "and its own blackboard");
        second.Tick(secondContext, 0.06f).Should().Be(BTStatus.Success);
    }

    [Fact]
    public void FinishedNodes_ResetForTheirNextEntry()
    {
        (BehaviorTreeInstance instance, BTContext context) = MakeRunner(
            BT.Sequence(BT.Wait(0.05f), new SetIntTask("Runs", 1)),
            BlackboardEntryDefinition.Int("Runs"));

        instance.Tick(context, 0.06f).Should().Be(BTStatus.Success);

        // A fresh pass through the same sequence waits again rather than sailing through.
        instance.Tick(context, 0.02f).Should().Be(BTStatus.Running);
        instance.Tick(context, 0.04f).Should().Be(BTStatus.Success);
    }
}
