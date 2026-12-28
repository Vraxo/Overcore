using AwesomeAssertions;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// When an avatar is allowed to import its character. The rule exists because ten bots that all dress in the first frame
/// is a second of frozen input, so it is worth pinning down: one import a frame, and only when the avatar is close
/// enough to be looked at.
/// </summary>
public class LootopiaAvatarDressingTests
{
    [Fact]
    public void OneAvatarDressesInAFrame()
    {
        AvatarDressBudget budget = new();

        budget.TryTake(7).Should().BeTrue();
        budget.TryTake(7).Should().BeFalse("the frame has spent its import");
        budget.TryTake(7).Should().BeFalse();
        budget.Taken.Should().Be(1);
    }

    [Fact]
    public void TheNextFrameStartsWithAFreshBudget()
    {
        AvatarDressBudget budget = new();

        budget.TryTake(1).Should().BeTrue();
        budget.TryTake(1).Should().BeFalse();

        budget.TryTake(2).Should().BeTrue("frame 2 is a new frame, whatever frame 1 did");
        budget.Taken.Should().Be(1);
    }

    [Fact]
    public void TenBotsDressOverTenFrames()
    {
        AvatarDressBudget budget = new();
        int dressed = 0;
        for (int frame = 0; frame < 10; frame++)
        {
            for (int bot = 0; bot < 10; bot++)
            {
                if (budget.TryTake(frame))
                {
                    dressed++;
                }
            }
        }

        // Every bot asked in every frame, and exactly one of them per frame got through: ten imports, ten frames,
        // never ten imports in one frame.
        dressed.Should().Be(10);
    }

    [Fact]
    public void ABiggerBudgetSpendsMoreOfTheFrame()
    {
        AvatarDressBudget budget = new(perFrame: 3);

        budget.TryTake(0).Should().BeTrue();
        budget.TryTake(0).Should().BeTrue();
        budget.TryTake(0).Should().BeTrue();
        budget.TryTake(0).Should().BeFalse();
    }

    [Fact]
    public void ABudgetIsAlwaysAtLeastOneAvatar()
    {
        AvatarDressBudget budget = new(perFrame: 0);

        budget.PerFrame.Should().Be(1);
        budget.TryTake(0).Should().BeTrue("a zero-import budget would leave every avatar a capsule forever");
    }

    [Fact]
    public void ResetForgetsTheFrameInProgress()
    {
        AvatarDressBudget budget = new();
        budget.TryTake(5).Should().BeTrue();

        budget.Reset();

        budget.Taken.Should().Be(0);
        budget.TryTake(5).Should().BeTrue("the frame was forgotten, so 5 counts as new");
    }

    [Theory]
    [InlineData(0f, 90f, true)]
    [InlineData(89f, 90f, true)]
    [InlineData(90f, 90f, true)]
    [InlineData(91f, 90f, false)]
    [InlineData(400f, 90f, false)]
    public void AnAvatarDressesWhenTheViewerIsCloseEnough(float distance, float dressWithin, bool expected)
    {
        LootopiaAvatarDressing.IsNearEnough(distance, dressWithin).Should().Be(expected);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    public void AThresholdOfZeroMeansDressAtOnce(float dressWithin)
    {
        // The player's own body is at distance zero from the camera and asks for no deferral at all; so does any avatar
        // in a scene with no camera, which is why the zero case has to mean "no distance to keep" rather than "0 m".
        LootopiaAvatarDressing.IsNearEnough(5000f, dressWithin).Should().BeTrue();
    }

    [Fact]
    public void TheDefaultReachCoversAnIslandWithoutCoveringTheHorizon()
    {
        LootopiaAvatarDressing.DefaultDressWithin.Should().Be(90f);
    }
}
