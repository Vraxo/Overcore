using AwesomeAssertions;
using Overcore.Rendering;
using StbImageSharp;
using Xunit;

namespace Overcore.Tests.Rendering;

public class EnvironmentMapBakerTests
{
    [Fact]
    public void ConstantEnvironmentProducesPiIrradianceAndPreservesSpecularRadiance()
    {
        // A one-pixel opaque white PNG; a constant cube avoids face-orientation ambiguity in this invariant.
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR4nGP4DwQACfsD/fteaysAAAAASUVORK5CYII=");
        ImageResult image = ImageResult.FromMemory(png, ColorComponents.RedGreenBlueAlpha);
        ImageResult[] faces = Enumerable.Repeat(image, 6).ToArray();

        EnvironmentMapBakeResult result = EnvironmentMapBaker.Bake(faces, specularSize: 1, irradianceSize: 1, sampleCount: 16);

        result.IrradianceFaces.Should().HaveCount(6);
        result.SpecularMips.Should().HaveCount(1);
        ((float)result.IrradianceFaces[0][0]).Should().BeApproximately(MathF.PI, 0.01f);
        ((float)result.SpecularMips[0][0][0]).Should().BeApproximately(1f, 0.01f);
        ((float)result.SpecularMips[0][0][3]).Should().BeApproximately(1f, 0.001f);
    }

    [Fact]
    public void BakeRejectsMismatchedFaces()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR4nGP4DwQACfsD/fteaysAAAAASUVORK5CYII=");
        ImageResult image = ImageResult.FromMemory(png, ColorComponents.RedGreenBlueAlpha);

        Action bake = () => EnvironmentMapBaker.Bake([image]);

        bake.Should().Throw<ArgumentException>();
    }
}
