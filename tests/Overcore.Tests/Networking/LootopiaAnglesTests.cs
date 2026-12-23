using AwesomeAssertions;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

public class LootopiaAnglesTests
{
    [Fact]
    public void SectorFromVelocity_MatchesMovementTsConventions()
    {
        // Yaw 0 faces +Z in Lootopia convention.
        LootopiaAngles.SectorFromVelocity(0f, 1f, 0f).Should().Be(0);
        LootopiaAngles.SectorFromVelocity(1f, 0f, 0f).Should().Be(6);
        LootopiaAngles.SectorFromVelocity(0f, -1f, 0f).Should().Be(4);
        LootopiaAngles.SectorFromVelocity(-1f, 0f, 0f).Should().Be(2);

        // Yaw π/2 faces +X: moving +X is forward again, moving +Z is the left sector.
        LootopiaAngles.SectorFromVelocity(1f, 0f, MathF.PI / 2f).Should().Be(0);
        LootopiaAngles.SectorFromVelocity(0f, 1f, MathF.PI / 2f).Should().Be(2);
    }

    [Fact]
    public void DirectionFromSector_RoundTripsThroughSectorFromVelocity()
    {
        float yaw = 0.7f;
        float forwardX = MathF.Sin(yaw), forwardZ = MathF.Cos(yaw);
        float rightX = -MathF.Cos(yaw), rightZ = MathF.Sin(yaw);

        for (int sector = 0; sector < 8; sector++)
        {
            (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(sector);
            float velocityX = (rightX * directionX) + (forwardX * directionY);
            float velocityZ = (rightZ * directionX) + (forwardZ * directionY);

            LootopiaAngles.SectorFromVelocity(velocityX, velocityZ, yaw).Should().Be(sector);
        }

        (float x0, float y0) = LootopiaAngles.DirectionFromSector(0);
        x0.Should().BeApproximately(0f, 1e-6f);
        y0.Should().BeApproximately(1f, 1e-6f);
        (float x2, float y2) = LootopiaAngles.DirectionFromSector(2);
        x2.Should().BeApproximately(1f, 1e-6f);
        y2.Should().BeApproximately(0f, 1e-6f);
        (float x4, float y4) = LootopiaAngles.DirectionFromSector(4);
        x4.Should().BeApproximately(0f, 1e-6f);
        y4.Should().BeApproximately(-1f, 1e-6f);
    }
}
