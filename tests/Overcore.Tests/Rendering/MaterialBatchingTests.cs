using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering.OpenTK;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The batching gate (increment 2 of docs/render-pipeline.md §4.2, §7): uploads count distinct materials, never
/// objects. Both backends' decision objects are pure — identity in, upload-or-not out — so the gate is pinned here
/// exactly; that the GL/Veldrid calls behind a "yes" land in the right uniforms is what the GPU tests prove when
/// they run, the same boundary docs/culling.md §7 draws. One cache per program on OpenGL (uniforms are
/// per-program state); one per material slot on Veldrid (the property block mixes constants with per-draw state,
/// so identity there is over values, not references).
/// </summary>
public class MaterialBatchingTests
{
    private static Material White() => new(null, "White");

    // ---------------------------------------------------------------- OpenGL: once per material per frame

    [Fact]
    public void SameMaterialUploadsOnceHoweverOftenItDraws()
    {
        var cache = new MaterialConstantCache();
        Material material = White();

        for (int draw = 0; draw < 100; draw++)
        {
            cache.ShouldUpload(material).Should().Be(draw == 0);
        }

        cache.UploadsThisFrame.Should().Be(1, "one hundred draws, one upload — the gate");
    }

    [Fact]
    public void DistinctMaterialsEachUploadOnceAndAnInterleaveDoesNotReping()
    {
        var cache = new MaterialConstantCache();
        Material first = White();
        Material second = White();

        cache.ShouldUpload(first).Should().BeTrue();
        cache.ShouldUpload(second).Should().BeTrue();
        cache.ShouldUpload(first).Should().BeFalse("A-B-A within a frame uploads A once, not twice");
        cache.UploadsThisFrame.Should().Be(2);
    }

    [Fact]
    public void TheFrameResetMakesEveryMaterialUploadableAgain()
    {
        var cache = new MaterialConstantCache();
        Material material = White();

        cache.ShouldUpload(material).Should().BeTrue();
        cache.ResetFrame();

        cache.UploadsThisFrame.Should().Be(0);
        cache.ShouldUpload(material).Should().BeTrue("a new frame re-uploads, so a mutated material lands within a frame");
        cache.UploadsThisFrame.Should().Be(1);
    }

    [Fact]
    public void EqualValuedButDistinctMaterialsUploadSeparately()
    {
        var cache = new MaterialConstantCache();

        cache.ShouldUpload(White()).Should().BeTrue();
        cache.ShouldUpload(White()).Should().BeTrue("sharing is by object identity, as grouping is — the author shares the Material");
        cache.UploadsThisFrame.Should().Be(2);
    }

    // ---------------------------------------------------------------- Veldrid: unchanged block uploads nothing

    private static Vector4[] Block(float seed) =>
        [new Vector4(seed, 0f, 0f, 1f), new Vector4(0f, 1f, 0f, 1f)];

    [Fact]
    public void IdenticalPropertyBlocksUploadOnce()
    {
        var cache = new MaterialPropertiesCache();

        cache.ShouldUpload(Block(1f)).Should().BeTrue();
        cache.ShouldUpload(Block(1f)).Should().BeFalse("a fresh array with the same values is the same block");
        cache.ShouldUpload(Block(1f)).Should().BeFalse();
        cache.UploadCount.Should().Be(1);
    }

    [Fact]
    public void AnyChangedValueUploadsAgain()
    {
        var cache = new MaterialPropertiesCache();

        cache.ShouldUpload(Block(1f)).Should().BeTrue();
        cache.ShouldUpload(Block(2f)).Should().BeTrue("one changed lane — a probe resolved differently, say — is a new block");
        cache.ShouldUpload(Block(2f)).Should().BeFalse();
        cache.UploadCount.Should().Be(2);
    }
}
