using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The runtime bake path: a world built in code can light its statics without a project root, an asset file or a
/// second bake on the next run.
/// </summary>
public class SceneLightmapBakeInMemoryTests
{
    [Fact]
    public void BakeInMemory_AttachesTheLightmapToTheRendererAndNamesNoAsset()
    {
        Scene scene = BoxScene(out MeshRenderer renderer);

        SceneLightmapBakeResult result = SceneLightmapBaker.BakeInMemory(scene, FastSettings());

        result.Entries.Should().ContainSingle();
        result.Entries[0].TexturePath.Should().BeEmpty("an in-memory bake names nothing on disk");
        result.Entries[0].CoveredTexels.Should().BeGreaterThan(0);

        // A cube has no UV1 channel of its own, so the baker unwraps it (one chart per face) and records the seams
        // for the next run rather than regenerating them.
        result.GeneratedUvLayouts.Should().Be(1);
        renderer.LightmapUvData.Should().NotBeEmpty();
        renderer.LightmapTextureName.Should().BeEmpty();

        byte[]? png = renderer.LightmapTextureData;
        png.Should().NotBeNull();
        png!.Take(8).Should().Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        ImageLoader.LoadFromMemory(png, flipVertical: false).Should().NotBeNull();
    }

    [Fact]
    public void BakeInMemory_IsDeterministic()
    {
        Scene first = BoxScene(out MeshRenderer firstRenderer);
        Scene second = BoxScene(out MeshRenderer secondRenderer);

        SceneLightmapBaker.BakeInMemory(first, FastSettings());
        SceneLightmapBaker.BakeInMemory(second, FastSettings());

        // Two worlds built the same way bake the same bytes: a bake that disagreed with itself would make every
        // comparison against it meaningless.
        secondRenderer.LightmapTextureData.Should().Equal(firstRenderer.LightmapTextureData);
    }

    [Fact]
    public void BakeInMemory_WithoutAStaticRendererSaysSo()
    {
        Scene scene = new("Test.scene", [new GameObject("Prop")]);
        Action bake = () => SceneLightmapBaker.BakeInMemory(scene, FastSettings());
        bake.Should().Throw<InvalidOperationException>().WithMessage("*Lightmap Static*");
    }

    /// <summary>A 2 m cube on a floor, one contributing sun, marked static.</summary>
    private static Scene BoxScene(out MeshRenderer renderer)
    {
        GameObject box = new("Box");
        renderer = box.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCube(),
            MeshName = string.Empty,
            Material = new Material(null, string.Empty),
            LightmapStatic = true,
        });
        box.Transform.Position = new Vector3(0f, 1f, 0f);

        GameObject sunObject = new("Sun");
        sunObject.AddComponent(new Light
        {
            Type = LightType.Directional,
            Color = Vector3.One,
            Intensity = 1f,
        });

        Scene scene = new("Test.scene", [box, sunObject]);
        return scene;
    }

    /// <summary>Small and cheap: what is being tested is the binding, not the sampling.</summary>
    private static LightmapBakeSettings FastSettings() => new()
    {
        Resolution = 32,
        Padding = 2,
        AmbientStrength = 0.5f,
        AmbientOcclusionSamples = 0,
        IndirectBounceSamples = 0,
    };
}
