using AwesomeAssertions;
using Overcore.Animation;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The twist split (docs/avatar.md §8): a limb's roll about its own line divides between the bones along it,
/// and the two halves compose back to the roll that went in. A quarter turn is not special — the limb
/// direction must stay a flip-safe piece of information, and the split reads it as a signed roll.
/// </summary>
public class TwistDistributionTests
{
    [Fact]
    public void TwistAngle_ReadsTheRollAboutTheAxisAndIgnoresTheSwing()
    {
        Quaternion roll = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 3f);
        TwistDistribution.TwistAngle(roll, Vector3.UnitY).Should().BeApproximately(MathF.PI / 3f, 1e-5f);

        Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 4f);
        TwistDistribution.TwistAngle(tilt, Vector3.UnitY).Should().BeApproximately(0f, 1e-5f);

        // The sign follows the axis: the same roll read against a flipped line is negative.
        TwistDistribution.TwistAngle(roll, -Vector3.UnitY).Should().BeApproximately(-MathF.PI / 3f, 1e-5f);
    }

    [Fact]
    public void Split_HandsTheFractionDownAndComposesBack()
    {
        Quaternion roll = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f);

        TwistDistribution.Split(roll, Vector3.UnitY, 0.25f, out Quaternion keep, out Quaternion passed);

        TwistDistribution.TwistAngle(keep, Vector3.UnitY).Should().BeApproximately(0.45f, 1e-5f);
        TwistDistribution.TwistAngle(passed, Vector3.UnitY).Should().BeApproximately(0.15f, 1e-5f);

        Quaternion composed = Quaternion.Multiply(passed, keep);
        MathF.Abs(Quaternion.Dot(composed, roll)).Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void Split_KeepsTheAimOutOfTheExchange()
    {
        // A rotation mixing a roll about the limb with a swing off it: only the roll divides.
        Quaternion delta = Quaternion.Multiply(
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f));

        TwistDistribution.Split(delta, Vector3.UnitY, 1f, out Quaternion keep, out Quaternion passed);

        TwistDistribution.TwistAngle(keep, Vector3.UnitY).Should().BeApproximately(0f, 1e-4f);
        TwistDistribution
            .TwistAngle(passed, Vector3.UnitY)
            .Should().BeApproximately(TwistDistribution.TwistAngle(delta, Vector3.UnitY), 1e-4f);
    }

    [Fact]
    public void Split_HandlesAnExactQuarterTurn()
    {
        Quaternion roll = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);

        TwistDistribution.Split(roll, Vector3.UnitY, 0.5f, out Quaternion keep, out Quaternion passed);

        TwistDistribution.TwistAngle(keep, Vector3.UnitY).Should().BeApproximately(MathF.PI / 4f, 1e-5f);
        TwistDistribution.TwistAngle(passed, Vector3.UnitY).Should().BeApproximately(MathF.PI / 4f, 1e-5f);
    }
}
