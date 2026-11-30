using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The two-bone solver (docs/avatar.md §8): where the elbow or knee lands so the hand or foot meets its goal,
/// the bones staying intact — and growing only when the target lies past the reach.
/// </summary>
public class TwoBoneIKTests
{
    /// <summary>A textbook chain: a 0.4 bone and a 0.4 bone hanging straight down.</summary>
    private static readonly Vector3 Root = new(0f, 0f, 0f);

    private static readonly Vector3 Mid = new(0f, -0.4f, 0f);
    private static readonly Vector3 End = new(0f, -0.8f, 0f);

    [Fact]
    public void Solve_LandsTheEndOnTheTargetWithTheBonesIntact()
    {
        Vector3 target = new(0f, -0.7f, 0.2f);

        TwoBoneIKSolution solution = TwoBoneIK.Solve(Root, Mid, End, target, null, 0f);

        solution.Scale.Should().Be(1f);
        Vector3.Distance(Root, solution.MidPosition).Should().BeApproximately(0.4f, 1e-4f);
        Vector3.Distance(solution.MidPosition, target).Should().BeApproximately(0.4f, 1e-4f);
    }

    [Fact]
    public void Solve_AtExactReach_StraightensTheChain()
    {
        Vector3 target = new(0f, -0.8f, 0f);

        TwoBoneIKSolution solution = TwoBoneIK.Solve(Root, Mid, End, target, null, 0f);

        solution.Scale.Should().Be(1f);

        // The fold at exact extension is ambiguous; the solver keeps a micro-fold to stay defined.
        solution.MidPosition.X.Should().BeApproximately(0f, 5e-3f);
        solution.MidPosition.Y.Should().BeApproximately(-0.4f, 5e-3f);
        solution.MidPosition.Z.Should().BeApproximately(0f, 5e-3f);
    }

    [Fact]
    public void Solve_StretchesOnlyAsFarAsTheBudgetAllows()
    {
        Vector3 target = new(0f, -1f, 0f);

        TwoBoneIKSolution stretched = TwoBoneIK.Solve(Root, Mid, End, target, null, 0.1f);
        stretched.Scale.Should().BeApproximately(1.1f, 1e-4f);

        // Past the reach with no budget the limb simply straightens toward the target and does not arrive.
        TwoBoneIKSolution clamped = TwoBoneIK.Solve(Root, Mid, End, target, null, 0f);
        clamped.Scale.Should().Be(1f);
        clamped.MidPosition.Y.Should().BeApproximately(-0.4f, 1e-4f);
    }

    [Fact]
    public void Solve_BendsTowardTheHint()
    {
        // A straight chain has no plane of its own: the hint picks one, and the mid bends into it.
        Vector3 target = new(0f, -0.75f, 0f);

        TwoBoneIKSolution solution = TwoBoneIK.Solve(Root, Mid, End, target, new Vector3(0f, 0f, 1f), 0f);

        solution.MidPosition.Z.Should().BeGreaterThan(0f);
        Vector3.Distance(Root, solution.MidPosition).Should().BeApproximately(0.4f, 1e-4f);
        Vector3.Distance(solution.MidPosition, target).Should().BeApproximately(0.4f, 1e-4f);
    }
}
