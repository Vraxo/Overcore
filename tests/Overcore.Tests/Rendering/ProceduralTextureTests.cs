using Overcore.Core;
using AwesomeAssertions;
using Overcore.Rendering;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The generator's contract: deterministic bytes, a tile that wraps, three maps that decode, and a normal map whose
/// decoded vectors are unit length — the property that decides whether relief reads as relief.
/// </summary>
public class ProceduralTextureTests
{
    [Fact]
    public void Build_ProducesThreeDecodableMapsAtTheRequestedSize()
    {
        SurfaceTextureSet set = ProceduralTextures.Build(SurfaceRecipe.Rock, size: 128, seed: 3);

        set.Size.Should().Be(128);
        set.EncodedBytes.Should().BeGreaterThan(0);

        foreach (byte[] png in new[] { set.Albedo, set.Normal, set.Orm })
        {
            ImageData? decoded = ImageLoader.LoadFromMemory(png, flipVertical: false);
            decoded.Should().NotBeNull("the engine's own decoder has to accept what the encoder wrote");
            decoded!.Value.Width.Should().Be(128);
            decoded.Value.Height.Should().Be(128);
            decoded.Value.Data.Should().HaveCount(128 * 128 * 4);
        }
    }

    [Fact]
    public void Build_IsDeterministicForASeedAndDifferentWithout()
    {
        SurfaceTextureSet first = ProceduralTextures.Build(SurfaceRecipe.Grass, size: 128, seed: 11);
        SurfaceTextureSet again = ProceduralTextures.Build(SurfaceRecipe.Grass, size: 128, seed: 11);
        SurfaceTextureSet other = ProceduralTextures.Build(SurfaceRecipe.Grass, size: 128, seed: 12);

        again.Albedo.Should().Equal(first.Albedo, "a template build has to look the same twice");
        again.Normal.Should().Equal(first.Normal);
        other.Albedo.Should().NotEqual(first.Albedo, "the seed has to reach the noise");
    }

    [Fact]
    public void Build_WritesAUnitNormalMap()
    {
        SurfaceTextureSet set = ProceduralTextures.Build(SurfaceRecipe.Rock, size: 128, seed: 5);
        ImageData normal = ImageLoader.LoadFromMemory(set.Normal, flipVertical: false)!.Value;

        // Every texel is a normal encoded as n * 0.5 + 0.5; decoding must give a vector whose length is one, or the
        // shader's normalize() is correcting a bake that should not need it.
        for (int i = 0; i < 128 * 128; i++)
        {
            float x = (normal.Data[i * 4] / 255f * 2f) - 1f;
            float y = (normal.Data[(i * 4) + 1] / 255f * 2f) - 1f;
            float z = (normal.Data[(i * 4) + 2] / 255f * 2f) - 1f;
            float length = MathF.Sqrt((x * x) + (y * y) + (z * z));
            length.Should().BeApproximately(1f, 0.02f);
        }
    }

    [Fact]
    public void Build_PacksOcclusionRoughnessAndMetallicTheWayTheShaderReadsThem()
    {
        SurfaceRecipe recipe = SurfaceRecipe.Grass;
        SurfaceTextureSet set = ProceduralTextures.Build(recipe, size: 128, seed: 9);
        ImageData orm = ImageLoader.LoadFromMemory(set.Orm, flipVertical: false)!.Value;

        for (int i = 0; i < 128 * 128; i++)
        {
            // R = occlusion, G = roughness, B = metallic: the glTF packing the built-in stages sample (.r, .g, .b).
            float occlusion = orm.Data[i * 4] / 255f;
            float roughness = orm.Data[(i * 4) + 1] / 255f;
            float metallic = orm.Data[(i * 4) + 2] / 255f;

            occlusion.Should().BeInRange(0.54f, 1.01f);
            roughness.Should().BeInRange(recipe.RoughnessMin - 0.01f, recipe.RoughnessMax + 0.01f);
            metallic.Should().BeApproximately(recipe.Metallic, 0.005f);
        }
    }

    [Fact]
    public void Build_TilesWithoutASeam()
    {
        // A 256-pixel tile is stretched over metres, so the wrap step has to be an ordinary step. The noise lattice
        // wraps at each octave's frequency, which is what makes that true; this is the check that it stayed true.
        SurfaceTextureSet set = ProceduralTextures.Build(SurfaceRecipe.Rock, size: 128, seed: 7);
        ImageData orm = ImageLoader.LoadFromMemory(set.Orm, flipVertical: false)!.Value;
        const int size = 128;

        float interiorMax = 0f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                interiorMax = MathF.Max(interiorMax, MathF.Abs(OcclusionAt(orm, x, y)
                    - OcclusionAt(orm, x + 1, y)));
            }
        }

        float wrapMax = 0f;
        for (int y = 0; y < size; y++)
        {
            wrapMax = MathF.Max(wrapMax, MathF.Abs(OcclusionAt(orm, size - 1, y) - OcclusionAt(orm, 0, y)));
        }

        wrapMax.Should().BeLessThanOrEqualTo(interiorMax,
            "the edge of the tile meets itself, so it cannot be a bigger step than one inside it");
    }

    /// <summary>The occlusion channel of one texel, which is the height field's mapping and therefore seamless.</summary>
    private static float OcclusionAt(ImageData image, int x, int y) =>
        image.Data[(((y * image.Width) + x) * 4)] / 255f;

    [Fact]
    public void Build_RejectsATileTooSmallForItsFrequencies()
    {
        // Grass is 8 cells over five octaves: its highest lattice is 128, which 100 does not divide.
        Action build = () => ProceduralTextures.Build(SurfaceRecipe.Grass, size: 100);
        build.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*128*");
    }

    [Fact]
    public void ToMaterial_BindsEveryMapAndLetsTheTextureDecideTheFactors()
    {
        SurfaceTextureSet set = ProceduralTextures.Build(SurfaceRecipe.Wood, size: 128, seed: 2);
        Material material = set.ToMaterial(new Vector2(3f, 1f), normalScale: 1.5f);

        material.TextureData.Should().BeSameAs(set.Albedo);
        material.NormalTextureData.Should().BeSameAs(set.Normal);
        material.OcclusionTextureData.Should().BeSameAs(set.Orm);
        material.MetallicRoughnessTextureData.Should().BeSameAs(set.Orm, "one ORM image feeds both slots");

        material.TextureTiling.Should().Be(new Vector2(3f, 1f));
        material.NormalTextureTiling.Should().Be(new Vector2(3f, 1f));
        material.OcclusionTextureTiling.Should().Be(new Vector2(3f, 1f));
        material.MetallicRoughnessTextureTiling.Should().Be(new Vector2(3f, 1f));

        material.NormalScale.Should().Be(1.5f);
        material.OcclusionStrength.Should().Be(1f);
        material.MetallicFactor.Should().Be(1f);
        material.RoughnessFactor.Should().Be(1f);
    }
}
