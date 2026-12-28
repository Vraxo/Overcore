using AwesomeAssertions;
using Overcore.Core;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// <see cref="Material.Clone"/>: the one thing that makes a per-avatar colour possible, because every remote avatar is a
/// clone of one template and the clone shares the template's materials.
/// </summary>
public class MaterialCloneTests
{
    [Fact]
    public void ACloneRendersTheSameSurface()
    {
        Material original = new(null, "Assets/Textures/skin.png")
        {
            BaseColorFactor = new Vector4(0.8f, 0.6f, 0.5f, 1f),
            RoughnessFactor = 0.4f,
            MetallicFactor = 0.25f,
            EmissiveColor = new Vector3(0.1f, 0.2f, 0.3f),
            EmissiveStrength = 2f,
            AlphaMode = MaterialAlphaMode.Mask,
            AlphaCutoff = 0.4f,
            TextureTiling = new Vector2(2f, 3f),
            TextureCoordinate = 1,
        };

        Material copy = original.Clone();

        copy.BaseColorFactor.Should().Be(original.BaseColorFactor);
        copy.RoughnessFactor.Should().Be(0.4f);
        copy.MetallicFactor.Should().Be(0.25f);
        copy.EmissiveColor.Should().Be(new Vector3(0.1f, 0.2f, 0.3f));
        copy.EmissiveStrength.Should().Be(2f);
        copy.AlphaMode.Should().Be(MaterialAlphaMode.Mask);
        copy.AlphaCutoff.Should().Be(0.4f);
        copy.TextureTiling.Should().Be(new Vector2(2f, 3f));
        copy.TextureCoordinate.Should().Be(1);
        copy.TextureName.Should().Be("Assets/Textures/skin.png");
    }

    [Fact]
    public void ChangingACloneLeavesTheOriginal()
    {
        Material original = new(null, "Assets/Textures/skin.png");
        Material copy = original.Clone();

        copy.BaseColorFactor = new Vector4(0.35f, 0.9f, 1f, 1f);
        copy.AlphaMode = MaterialAlphaMode.Blend;

        original.BaseColorFactor.Should().Be(Vector4.One, "the template every avatar was cloned from is untouched");
        original.AlphaMode.Should().Be(MaterialAlphaMode.Opaque);
        copy.BaseColorFactor.Should().Be(new Vector4(0.35f, 0.9f, 1f, 1f));
    }

    [Fact]
    public void ACloneSharesTheTextureItWasGiven()
    {
        // The texture is the uploaded object: re-uploading an atlas so that one avatar can be tinted would cost more
        // than the tint is worth, so a clone points at the same one.
        Material original = new(null, "Assets/Textures/skin.png");
        Material copy = original.Clone();

        ReferenceEquals(copy.Texture, original.Texture).Should().BeTrue();
        copy.TextureName.Should().Be(original.TextureName);
    }

    [Fact]
    public void ACloneSharesTheShaderParameterTable()
    {
        // Documented rather than desirable: a shader parameter is compiled state, so a clone points at the same table.
        // Anything that needs per-instance shader parameters needs its own table, not a clone.
        Material original = new(null, string.Empty);
        original.SetShaderParameter("windStrength", 0.5f);

        Material copy = original.Clone();

        copy.ShaderParameters.Should().ContainKey("windStrength");
        ReferenceEquals(copy.ShaderParameters, original.ShaderParameters).Should().BeTrue();
    }
}
