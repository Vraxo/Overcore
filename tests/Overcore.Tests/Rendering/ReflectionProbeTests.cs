using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

public sealed class ReflectionProbeTests
{
    [Fact]
    public void SelectionPrefersPriorityThenSmallerContainingVolume()
    {
        GameObject broadObject = new("Broad");
        ReflectionProbe broad = broadObject.AddComponent(new ReflectionProbe { Size = new Vector3(20f), Priority = 2 });
        broad.SetEnvironment(new TestTexture());

        GameObject smallObject = new("Small");
        ReflectionProbe small = smallObject.AddComponent(new ReflectionProbe { Size = new Vector3(4f), Priority = 2 });
        small.SetEnvironment(new TestTexture());

        GameObject highObject = new("High priority");
        ReflectionProbe high = highObject.AddComponent(new ReflectionProbe { Size = new Vector3(40f), Priority = 3 });
        high.SetEnvironment(new TestTexture());

        ReflectionProbeSelection? selected = ReflectionProbe.Select(
            [broadObject, smallObject, highObject], new Vector3(0.5f, 0f, 0f));

        selected.Should().NotBeNull();
        selected!.Value.Probe.Should().BeSameAs(high);

        ReflectionProbeSelection? samePriority = ReflectionProbe.Select(
            [broadObject, smallObject], new Vector3(0.5f, 0f, 0f));
        samePriority.Should().NotBeNull();
        samePriority!.Value.Probe.Should().BeSameAs(small);
    }

    [Fact]
    public void SelectionFadesToGlobalEnvironmentOutsideProbeBounds()
    {
        GameObject gameObject = new("Probe");
        ReflectionProbe probe = gameObject.AddComponent(new ReflectionProbe
        {
            Size = new Vector3(2f),
            BlendDistance = 2f
        });
        probe.SetEnvironment(new TestTexture());

        ReflectionProbeSelection? selection = ReflectionProbe.Select([gameObject], new Vector3(2f, 0f, 0f));

        selection.Should().NotBeNull();
        selection!.Value.Weight.Should().BeApproximately(0.5f, 0.001f);
        selection.Value.Min.Should().Be(new Vector3(-1f));
        selection.Value.Max.Should().Be(new Vector3(1f));
    }

    [Fact]
    public void ResolveKeepsGlobalEnvironmentWhenNoProbeInfluencesPoint()
    {
        ITexture global = new TestTexture();

        EnvironmentProbeBinding binding = ReflectionProbe.Resolve([], Vector3.Zero, global);

        binding.Local.Should().BeSameAs(global);
        binding.Global.Should().BeSameAs(global);
        binding.Parameters.EnvironmentSettings.X.Should().Be(0f);
        binding.Parameters.EnvironmentSettings.W.Should().Be(1f);
    }

    private sealed class TestTexture : ITexture
    {
        public object GetBackendHandle() => this;
        public void Dispose() { }
    }
}
