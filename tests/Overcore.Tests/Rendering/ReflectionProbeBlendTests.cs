using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

public sealed class ReflectionProbeBlendTests
{
    [Fact]
    public void TwoOverlappingHighestPriorityProbesAreReturnedForPerFragmentBlending()
    {
        GameObject firstObject = new("first");
        ReflectionProbe first = firstObject.AddComponent(new ReflectionProbe
        {
            Priority = 4,
            Size = new Vector3(10f)
        });
        first.SetEnvironment(new TestTexture());

        GameObject secondObject = new("second");
        ReflectionProbe second = secondObject.AddComponent(new ReflectionProbe
        {
            Priority = 4,
            Size = new Vector3(12f)
        });
        second.SetEnvironment(new TestTexture());

        ReflectionProbeBlendSelection? blend = ReflectionProbe.SelectBlend(
            [firstObject, secondObject], Vector3.Zero);

        blend.Should().NotBeNull();
        blend!.Value.Primary.Probe.Should().BeSameAs(first);
        blend.Value.Secondary.Should().NotBeNull();
        blend.Value.Secondary!.Value.Probe.Should().BeSameAs(second);

        EnvironmentProbeBinding binding = ReflectionProbe.Resolve([firstObject, secondObject], Vector3.Zero, null);
        binding.Local.Should().BeSameAs(first.Environment);
        binding.Secondary.Should().BeSameAs(second.Environment);
        binding.Parameters.ProbeWeights.X.Should().Be(1f);
        binding.Parameters.ProbeWeights.Y.Should().Be(1f);
    }

    [Fact]
    public void HigherPriorityProbeSuppressesLowerPriorityCandidates()
    {
        GameObject lowObject = new("low");
        ReflectionProbe low = lowObject.AddComponent(new ReflectionProbe { Priority = 1 });
        low.SetEnvironment(new TestTexture());
        GameObject highObject = new("high");
        ReflectionProbe high = highObject.AddComponent(new ReflectionProbe { Priority = 3 });
        high.SetEnvironment(new TestTexture());

        ReflectionProbeBlendSelection? blend = ReflectionProbe.SelectBlend(
            [lowObject, highObject], Vector3.Zero);

        blend.Should().NotBeNull();
        blend!.Value.Primary.Probe.Should().BeSameAs(high);
        blend.Value.Secondary.Should().BeNull();
    }

    private sealed class TestTexture : ITexture
    {
        public object GetBackendHandle() => this;
        public void Dispose() { }
    }
}
