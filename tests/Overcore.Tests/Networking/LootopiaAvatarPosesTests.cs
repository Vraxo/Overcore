using AwesomeAssertions;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// Lootopia's <c>clips.ts</c> as the template implements it: which pose a situation plays (and in what order the
/// branches are tried, because the order *is* the rule), how long each crossfade takes, and the cadence each
/// locomotion cycle was authored at. These are tables copied from another project, so the tests are about the copies
/// staying faithful rather than about the code being clever.
/// </summary>
public class LootopiaAvatarPosesTests
{
    private static LootopiaAvatarSituation Moving(float speed = 4f, int sector = 0, bool sprinting = false, bool firing = false) =>
        new(Moving: true, Speed: speed, Sprinting: sprinting, Firing: firing, Sector: sector);

    [Fact]
    public void Select_AirborneIsAJumpUntilTheArcOutlivesTheThreshold()
    {
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Airborne: true, AirTime: 0.1f))
            .Should().Be(LootopiaAvatarPose.Jump);
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Airborne: true, AirTime: LootopiaAvatarClips.FallAirTime))
            .Should().Be(LootopiaAvatarPose.Jump, "the threshold is exclusive, as in clips.ts");
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Airborne: true, AirTime: 0.31f))
            .Should().Be(LootopiaAvatarPose.Fall);
    }

    [Fact]
    public void Select_AirborneBeatsSlidingAndCrouching()
    {
        // Being pushed off a ledge mid-slide is not hypothetical in a storm: the fall has to win.
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Airborne: true, AirTime: 1f, Sliding: true, Crouched: true))
            .Should().Be(LootopiaAvatarPose.Fall);
    }

    [Fact]
    public void Select_SlidingBeatsCrouchingAndSprinting()
    {
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Sliding: true, Crouched: true, Moving: true, Speed: 14.5f, Sprinting: true))
            .Should().Be(LootopiaAvatarPose.Slide);
    }

    [Fact]
    public void Select_CrouchingPicksTheCycleForWhetherTheFeetMove()
    {
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Crouched: true))
            .Should().Be(LootopiaAvatarPose.CrouchIdle);
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(Crouched: true, Moving: true, Speed: 3.8f))
            .Should().Be(LootopiaAvatarPose.CrouchWalk);
    }

    [Fact]
    public void Select_StandingStillIsIdleOrAShuffleWhenTurningInPlace()
    {
        LootopiaAvatarClips.Select(default).Should().Be(LootopiaAvatarPose.Idle);
        LootopiaAvatarClips.Select(new LootopiaAvatarSituation(TurningInPlace: true))
            .Should().Be(LootopiaAvatarPose.Locomotion, "a character whose feet move and whose position does not walks");
    }

    [Fact]
    public void Select_SprintingNeedsEmptyHands()
    {
        LootopiaAvatarClips.Select(Moving(speed: 12.5f, sprinting: true))
            .Should().Be(LootopiaAvatarPose.Sprint);

        // Firing drops out of the sprint cycle: it would take the weapon out of the aim line.
        LootopiaAvatarClips.Select(Moving(speed: 12.5f, sprinting: true, firing: true))
            .Should().Be(LootopiaAvatarPose.Run);
    }

    [Fact]
    public void Select_SlowOrSidewaysMovementStaysOnTheWalkRing()
    {
        LootopiaAvatarClips.Select(Moving(speed: LootopiaAvatarClips.RunSpeedThreshold - 0.1f))
            .Should().Be(LootopiaAvatarPose.Locomotion, "below the run threshold the ring keeps the cadence honest");

        LootopiaAvatarClips.Select(Moving(speed: 8f, sector: 0))
            .Should().Be(LootopiaAvatarPose.Run, "fast and forward is the run cycle");

        // 2 through 6 are sideways and backwards: a forward run cycle there is a moonwalk.
        foreach (int sector in new[] { 2, 3, 4, 5, 6 })
        {
            LootopiaAvatarClips.Select(Moving(speed: 8f, sector: sector))
                .Should().Be(LootopiaAvatarPose.Locomotion, "sector {0} strafes, it does not run", sector);
        }

        foreach (int sector in new[] { 7, 1 })
        {
            LootopiaAvatarClips.Select(Moving(speed: 8f, sector: sector))
                .Should().Be(LootopiaAvatarPose.Run, "diagonal-forward still runs, at sector {0}", sector);
        }
    }

    [Fact]
    public void Select_MasksTheSectorRatherThanTrustingTheCaller()
    {
        // A sector is eight-way; 10 is 2 after the mask, and 2 is a strafe.
        LootopiaAvatarClips.Select(Moving(speed: 8f, sector: 10))
            .Should().Be(LootopiaAvatarPose.Locomotion);
    }

    [Fact]
    public void FadeDuration_IsSlidesShorterAndCrouchsLonger()
    {
        LootopiaAvatarClips.FadeDuration(LootopiaAvatarPose.Run, LootopiaAvatarPose.Slide).Should().Be(0.07f);
        LootopiaAvatarClips.FadeDuration(LootopiaAvatarPose.Sprint, LootopiaAvatarPose.Slide)
            .Should().Be(0.07f, "a slide cuts in fast from anywhere, including a crouch");

        LootopiaAvatarClips.FadeDuration(LootopiaAvatarPose.Idle, LootopiaAvatarPose.CrouchIdle).Should().Be(0.17f);
        LootopiaAvatarClips.FadeDuration(LootopiaAvatarPose.CrouchWalk, LootopiaAvatarPose.Fall).Should().Be(0.17f);

        LootopiaAvatarClips.FadeDuration(LootopiaAvatarPose.Idle, LootopiaAvatarPose.Run).Should().Be(0.14f);
        LootopiaAvatarClips.FadeDuration(LootopiaAvatarPose.Jump, LootopiaAvatarPose.Fall).Should().Be(0.14f);
    }

    [Fact]
    public void ReferenceSpeed_IsTheCadenceEachCycleWasRecordedAt()
    {
        LootopiaAvatarClips.ReferenceSpeed(LootopiaAvatarPose.Locomotion).Should().Be(4.0f);
        LootopiaAvatarClips.ReferenceSpeed(LootopiaAvatarPose.Run).Should().Be(7.3f);
        LootopiaAvatarClips.ReferenceSpeed(LootopiaAvatarPose.Sprint).Should().Be(9.3f);
        LootopiaAvatarClips.ReferenceSpeed(LootopiaAvatarPose.CrouchWalk).Should().Be(2.7f);

        LootopiaAvatarClips.ReferenceSpeed(LootopiaAvatarPose.Slide).Should().Be(0f, "a slide has no cadence to match");
        LootopiaAvatarClips.ReferenceSpeed(LootopiaAvatarPose.Jump).Should().Be(0f);
    }

    [Fact]
    public void DirectionalWalk_IsOneClipPerSectorStartingForward()
    {
        LootopiaAvatarClips.DirectionalWalk.Should().HaveCount(8);
        LootopiaAvatarClips.DirectionalWalk.Should().OnlyHaveUniqueItems("a duplicate would leave a sector unplayable");

        LootopiaAvatarClips.DirectionalWalk[0].Should().Be("Walk");
        LootopiaAvatarClips.DirectionalWalk[1].Should().Be("WalkFwdRight", "sectors run clockwise from forward");
        LootopiaAvatarClips.DirectionalWalk[2].Should().Be("WalkRight");
        LootopiaAvatarClips.DirectionalWalk[4].Should().Be("WalkBack");
        LootopiaAvatarClips.DirectionalWalk[6].Should().Be("WalkLeft");

        LootopiaAvatarClips.ClipNames(LootopiaAvatarPose.Locomotion).Should().Equal(LootopiaAvatarClips.DirectionalWalk.ToArray());
    }

    [Fact]
    public void SectorClipNames_OffersTheArmedClipThenTheUnarmedOne()
    {
        LootopiaAvatarClips.DirectionalWalkFallbacks.Should().HaveCount(8);
        LootopiaAvatarClips.DirectionalWalkFallbacks.Should().OnlyHaveUniqueItems(
            "a clip set without a duplicate is the only kind the ring can place at eight positions");

        LootopiaAvatarClips.SectorClipNames(0).Should().Equal("Walk", "Walk_Loop");
        LootopiaAvatarClips.SectorClipNames(2).Should().Equal("WalkRight", "Walk_R_Loop");
        LootopiaAvatarClips.SectorClipNames(4).Should().Equal("WalkBack", "Walk_Bwd_Loop");

        // A sector is eight-way, and a caller that computed one by subtracting can hand over a negative.
        LootopiaAvatarClips.SectorClipNames(-1).Should().Equal("WalkFwdLeft", "Walk_Fwd_L_Loop");
        LootopiaAvatarClips.SectorClipNames(9).Should().Equal("WalkFwdRight", "Walk_Fwd_R_Loop");
    }

    [Fact]
    public void ClipNames_CoversEveryPose()
    {
        foreach (LootopiaAvatarPose pose in Enum.GetValues<LootopiaAvatarPose>())
        {
            LootopiaAvatarClips.ClipNames(pose).Should().NotBeEmpty("{0} must name a clip to import", pose);
        }
    }

    [Fact]
    public void Loops_IsEverythingButTheLaunch()
    {
        foreach (LootopiaAvatarPose pose in Enum.GetValues<LootopiaAvatarPose>())
        {
            LootopiaAvatarClips.Loops(pose).Should().Be(pose != LootopiaAvatarPose.Jump, "{0}", pose);
        }
    }

    [Fact]
    public void Select_IsAFunctionOfItsInput()
    {
        // Same situation, same answer: the rig publishes this into an Animator parameter every frame, and a
        // selection that drifted would restart clips.
        LootopiaAvatarSituation situation = Moving(speed: 8f, sector: 0);

        LootopiaAvatarClips.Select(situation).Should().Be(LootopiaAvatarClips.Select(situation));
    }
}
