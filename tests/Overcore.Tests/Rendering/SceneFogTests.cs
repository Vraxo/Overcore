using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Scene fog: the CPU curve both backends' shaders evaluate (Lootopia's FogExp2 among them),
/// and the scene discovery that picks the first enabled fog, like the skybox.
/// </summary>
public class SceneFogTests
{
    [Fact]
    public void DefaultsMatchLootopiasMatchFog()
    {
        SceneFog fog = new();

        fog.Mode.Should().Be(FogMode.ExponentialSquared);
        fog.Density.Should().BeApproximately(0.0038f, 1e-9f);
        fog.Color.X.Should().BeApproximately(0xaaf / 255f, 1e-6f);
        fog.Color.Y.Should().BeApproximately(0xdc / 255f, 1e-6f);
        fog.Color.Z.Should().BeApproximately(0xf2 / 255f, 1e-6f);
    }

    [Fact]
    public void ExponentialSquared_IsZeroAtCameraAndOneOverDensitySquaredAway()
    {
        SceneFog fog = new() { Density = 0.01f };

        fog.FactorAt(0f).Should().Be(0f);
        fog.FactorAt(-50f).Should().Be(0f);

        // At depth = 1/density the squared term is 1: factor 1 − e⁻¹.
        fog.FactorAt(100f).Should().BeApproximately(1f - MathF.Exp(-1f), 1e-6f);

        float near = fog.FactorAt(10f);
        float far = fog.FactorAt(500f);
        far.Should().BeGreaterThan(near);
        far.Should().BeApproximately(1f, 1e-4f);
    }

    [Fact]
    public void ExponentialAndLinear_FollowTheirCurves()
    {
        SceneFog exponential = new() { Mode = FogMode.Exponential, Density = 0.01f };
        exponential.FactorAt(100f).Should().BeApproximately(1f - MathF.Exp(-1f), 1e-6f);

        SceneFog linear = new() { Mode = FogMode.Linear, StartDistance = 10f, EndDistance = 100f };
        linear.FactorAt(5f).Should().Be(0f);
        linear.FactorAt(55f).Should().BeApproximately(0.5f, 1e-6f);
        linear.FactorAt(200f).Should().Be(1f);
    }

    [Fact]
    public void Blend_MixesTowardTheFogColorByTheFactor()
    {
        SceneFog fog = new()
        {
            Mode = FogMode.Linear,
            StartDistance = 0f,
            EndDistance = 100f,
            Color = new Vector3(0.2f, 0.4f, 0.6f),
        };

        fog.Blend(Vector3.Zero, 50f).Should().Be(new Vector3(0.1f, 0.2f, 0.3f));
        fog.Blend(new Vector3(1f, 1f, 1f), 500f).Should().Be(fog.Color);
    }

    [Fact]
    public void SceneDiscovery_FindsTheFirstEnabledFog()
    {
        GameObject fogObject = new("Fog");
        SceneFog enabled = fogObject.AddComponent(new SceneFog());
        GameObject disabledObject = new("DisabledFog");
        SceneFog disabled = disabledObject.AddComponent(new SceneFog());
        disabled.Enabled = false;

        Scene scene = new("Test.scene", [disabledObject, fogObject]);
        scene.FindMainComponents();

        scene.Fog.Should().BeSameAs(enabled);
    }

    [Fact]
    public void Catalog_OffersSceneFog()
    {
        ComponentCatalog.Find("Scene Fog")!.ComponentType.Should().Be(typeof(SceneFog));
    }
}
