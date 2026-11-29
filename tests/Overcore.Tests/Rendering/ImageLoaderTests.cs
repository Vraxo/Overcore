using AwesomeAssertions;
using Overcore.Core;
using Xunit;

namespace Overcore.Tests.Rendering;

public class ImageLoaderTests
{
    [Fact]
    public void LoadFromMemoryDecodesAnEmbeddedPng()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==");

        ImageData? image = ImageLoader.LoadFromMemory(png, flipVertical: false);

        image.Should().NotBeNull();
        image!.Value.Width.Should().Be(1);
        image.Value.Height.Should().Be(1);
        image.Value.Data.Should().HaveCount(4);
    }

    [Fact]
    public void LoadFromMemoryReturnsNullForInvalidImageData()
    {
        ImageLoader.LoadFromMemory(new byte[] { 1, 2, 3, 4 }).Should().BeNull();
    }
}
