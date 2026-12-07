using System.Numerics;
using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

public class SceneLightmapBakerTests
{
    [Fact]
    public void BakeAndSave_WritesPngAndAssignsAProjectRelativeTexturePath()
    {
        string root = Path.Combine(Path.GetTempPath(), "OvercoreLightmapTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            GameObject go = new("floor");
            Mesh mesh = Triangle();
            go.AddComponent(new MeshRenderer
            {
                Mesh = mesh,
                MeshName = "floor",
                Material = new Material(null, string.Empty),
                LightmapStatic = true
            });
            Scene scene = new("", [go]);

            SceneLightmapBakeResult result = SceneLightmapBaker.BakeAndSave(scene, root,
                new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0.2f, Padding = 0 });

            result.Entries.Should().HaveCount(1);
            result.Entries[0].GeneratedUv.Should().BeTrue();
            result.GeneratedUvLayouts.Should().Be(1);
            result.Entries[0].TexturePath.Should().StartWith("Assets/Lightmaps/").And.EndWith(".png");
            File.Exists(Path.Combine(root, result.Entries[0].TexturePath.Replace('/', Path.DirectorySeparatorChar))).Should().BeTrue();
            MeshRenderer bakedRenderer = go.GetComponent<MeshRenderer>()!;
            bakedRenderer.LightmapTextureName.Should().Be(result.Entries[0].TexturePath);
            bakedRenderer.LightmapUvData.Should().NotBeNullOrWhiteSpace();
            bakedRenderer.Mesh.Vertices[1].TexCoord1.Should().NotBe(Vector2.Zero);
            scene.IsDirty.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BakeAndSave_ExcludesRealtimeOnlyLightsFromTheBakedMap()
    {
        string root = Path.Combine(Path.GetTempPath(), "OvercoreLightmapTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            GameObject receiver = new("floor");
            receiver.AddComponent(new MeshRenderer
            {
                Mesh = Triangle(), MeshName = "floor", Material = new Material(null, string.Empty), LightmapStatic = true
            });
            GameObject lightObject = new("realtime key");
            lightObject.AddComponent(new Light { Type = LightType.Directional, ContributeToLightmap = false });
            Scene scene = new("", [receiver, lightObject]);

            SceneLightmapBakeResult bake = SceneLightmapBaker.BakeAndSave(scene, root,
                new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0f, AmbientOcclusionSamples = 0,
                    IndirectBounceStrength = 0f, Padding = 0 });
            string pngPath = Path.Combine(root, bake.Entries[0].TexturePath.Replace('/', Path.DirectorySeparatorChar));
            ImageData? decoded = ImageLoader.LoadFromMemory(File.ReadAllBytes(pngPath), flipVertical: false);

            decoded.Should().NotBeNull();
            decoded!.Value.Data.Where((_, index) => index % 4 != 3).Should().OnlyContain(channel => channel == 0);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BakeAndSave_RequiresExplicitStaticRendererOptIn()
    {
        GameObject go = new("moving");
        go.AddComponent(new MeshRenderer
        {
            Mesh = Triangle(),
            MeshName = "moving",
            Material = new Material(null, string.Empty)
        });
        Scene scene = new("", [go]);

        Action bake = () => SceneLightmapBaker.BakeAndSave(scene, Path.GetTempPath());
        bake.Should().Throw<InvalidOperationException>().WithMessage("*Lightmap Static*");
    }

    private static Mesh Triangle()
    {
        Vertex[] vertices =
        [
            new(new(0, 0, 0), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero, new(0, 0), Vector4.Zero, Vector4.Zero),
            new(new(1, 0, 0), Vector3.UnitZ, RgbaFloat.White, Vector2.UnitX, Vector2.Zero, Vector4.Zero, Vector4.Zero),
            new(new(0, 1, 0), Vector3.UnitZ, RgbaFloat.White, Vector2.UnitY, Vector2.Zero, Vector4.Zero, Vector4.Zero)
        ];
        return new Mesh(vertices, [0, 1, 2]);
    }
}
