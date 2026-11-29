using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

public class BrdfIntegrationLutTests
{
    [Fact]
    public void GeneratedLutContainsFiniteBoundedSplitSumCoefficients()
    {
        ReadOnlySpan<Half> values = BrdfIntegrationLut.Data.Span;
        values.Length.Should().Be(BrdfIntegrationLut.Size * BrdfIntegrationLut.Size * 2);
        foreach (Half half in values)
        {
            float value = (float)half;
            float.IsFinite(value).Should().BeTrue();
            value.Should().BeInRange(0f, 1f);
        }
    }
}
