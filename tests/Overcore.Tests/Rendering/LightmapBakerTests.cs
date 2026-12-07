using System.Numerics;
using AwesomeAssertions;
using Overcore.Core;
using Overcore.Rendering;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

public class LightmapBakerTests
{
    [Fact]
    public void Bake_RasterizesUv1AndWritesAmbientCoverage()
    {
        BakedLightmap result = LightmapBaker.Bake([Triangle("floor", z: 0f)], [],
            new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0.25f, Padding = 0 }).Single();

        result.Width.Should().Be(16);
        result.Height.Should().Be(16);
        result.CoveredTexels.Should().BeGreaterThan(0);
        result.Rgba.Should().HaveCount(16 * 16 * 4);
        int pixel = FindCovered(result);
        result.Rgba[pixel * 4].Should().Be((byte)64);
        result.Rgba[pixel * 4 + 1].Should().Be((byte)64);
        result.Rgba[pixel * 4 + 2].Should().Be((byte)64);
        result.Rgba[pixel * 4 + 3].Should().Be(byte.MaxValue);
    }

    [Fact]
    public void Bake_DirectionalLightAddsLambertIrradiance()
    {
        BakedLightmap result = LightmapBaker.Bake([Triangle("floor", z: 0f)],
            [new BakedLight(LightmapLightType.Directional, Vector3.Zero, new Vector3(0, 0, -1), Vector3.One, 0.5f, 0)],
            new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0f, Padding = 0 }).Single();

        int pixel = FindCovered(result);
        result.Rgba[pixel * 4].Should().Be((byte)128);
        result.Rgba[pixel * 4 + 1].Should().Be((byte)128);
    }

    [Fact]
    public void Bake_AmbientOcclusionDampensOnlyTheAmbientFloor()
    {
        LightmapBakeMesh receiver = Triangle("floor", z: 0f);
        LightmapBakeMesh blocker = LargeHorizontalTriangle("ceiling", z: 0.5f);
        var settings = new LightmapBakeSettings
        {
            Resolution = 16,
            AmbientStrength = 0.5f,
            AmbientOcclusionStrength = 1f,
            AmbientOcclusionSamples = 32,
            AmbientOcclusionDistance = 2f,
            Padding = 0
        };
        BakedLightmap open = LightmapBaker.Bake([receiver], [], settings).Single();
        BakedLightmap occluded = LightmapBaker.Bake([receiver, blocker], [], settings)[0];
        int openPixel = FindCovered(open);
        int occludedPixel = FindCovered(occluded);

        occluded.Rgba[occludedPixel * 4].Should().BeLessThan(open.Rgba[openPixel * 4]);
    }

    [Fact]
    public void Bake_AmbientOcclusionIncludesLayer31()
    {
        LightmapBakeMesh receiver = Triangle("floor", z: 0f);
        LightmapBakeMesh blocker = LargeHorizontalTriangle("ceiling", z: 0.5f) with { Layer = 31 };
        var settings = new LightmapBakeSettings
        {
            Resolution = 16, AmbientStrength = 0.5f, AmbientOcclusionStrength = 1f,
            AmbientOcclusionSamples = 32, AmbientOcclusionDistance = 2f, Padding = 0
        };
        BakedLightmap open = LightmapBaker.Bake([receiver], [], settings)[0];
        BakedLightmap occluded = LightmapBaker.Bake([receiver, blocker], [], settings)[0];
        int pixel = FindCovered(open);
        occluded.Rgba[pixel * 4].Should().BeLessThan(open.Rgba[pixel * 4]);
    }

    [Fact]
    public void Bake_DiffuseIndirectBounceAddsLightFromHitSurfaces()
    {
        LightmapBakeMesh receiver = Triangle("floor", z: 0f);
        LightmapBakeMesh ceiling = LargeHorizontalTriangle("ceiling", z: 0.5f);
        // The ceiling faces downward, so illuminate it from below rather than lighting its back face.
        BakedLight light = new(LightmapLightType.Directional, Vector3.Zero, new Vector3(0, 0, 1), Vector3.One, 0.25f, 0);
        var directOnlySettings = new LightmapBakeSettings
        {
            Resolution = 16, AmbientStrength = 0f, AmbientOcclusionSamples = 0,
            IndirectBounceStrength = 0f, Padding = 0
        };
        var bounceSettings = directOnlySettings with
        {
            IndirectBounceStrength = 1f,
            IndirectBounceSamples = 16,
            IndirectBounceDistance = 2f
        };
        BakedLightmap directOnly = LightmapBaker.Bake([receiver, ceiling], [light], directOnlySettings)[0];
        BakedLightmap withBounce = LightmapBaker.Bake([receiver, ceiling], [light], bounceSettings)[0];
        int directPixel = FindCovered(directOnly);
        int bouncePixel = FindCovered(withBounce);

        withBounce.Rgba[bouncePixel * 4].Should().BeGreaterThan(directOnly.Rgba[directPixel * 4]);
    }

    [Fact]
    public void Bake_SpotLightUsesItsOuterConeAndInnerFalloff()
    {
        LightmapBakeMesh receiver = Triangle("floor", z: 0f);
        BakedLight onAxis = new(LightmapLightType.Spot, new Vector3(0, 0, 1), new Vector3(0, 0, -1),
            Vector3.One, 1f, 10f, InnerConeAngle: 5f, OuterConeAngle: 20f);
        BakedLight outsideCone = onAxis with { Direction = Vector3.UnitX };
        IReadOnlyList<BakedLightmap> maps = LightmapBaker.Bake([receiver], [onAxis, outsideCone],
            new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0f, Padding = 0 });

        int pixel = FindCovered(maps[0]);
        maps[0].Rgba[pixel * 4].Should().Be((byte)206);
    }

    [Fact]
    public void Bake_LightCullingMaskFiltersReceiverLayers()
    {
        LightmapBakeMesh receiver = Triangle("floor", z: 0f) with { Layer = 1 };
        BakedLight light = new(LightmapLightType.Directional, Vector3.Zero, new Vector3(0, 0, -1), Vector3.One, 1f, 0,
            CullingMask: 1 << 0);
        BakedLightmap result = LightmapBaker.Bake([receiver], [light],
            new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0f, Padding = 0 }).Single();

        int pixel = FindCovered(result);
        result.Rgba[pixel * 4].Should().Be((byte)0);
    }

    [Fact]
    public void Bake_GeometryOccludesDirectionalLight()
    {
        LightmapBakeMesh receiver = Triangle("floor", z: 0f);
        LightmapBakeMesh blocker = Triangle("blocker", z: 0.5f, uvMax: 0.25f);
        BakedLight light = new(LightmapLightType.Directional, Vector3.Zero, new Vector3(0, 0, -1), Vector3.One, 1f, 0);
        BakedLightmap result = LightmapBaker.Bake([receiver, blocker], [light],
            new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0f, IndirectBounceStrength = 0f, Padding = 0 })[0];

        result.CoveredTexels.Should().BeGreaterThan(0);
        result.Rgba.Where((_, index) => index % 4 == 3).Should().Contain((byte)255);
        result.Rgba.Where((_, index) => index % 4 == 0).Should().OnlyContain(value => value == 0);
    }

    [Fact]
    public void Bake_RejectsUvOutsideLightmapAtlas()
    {
        LightmapBakeMesh mesh = Triangle("bad", z: 0f) with
        {
            Vertices = Triangle("bad", z: 0f).Vertices.Select((vertex, index) =>
            {
                if (index != 0) return vertex;
                vertex.TexCoord1 = new Vector2(2f, 0f);
                return vertex;
            }).ToArray()
        };

        Action bake = () => LightmapBaker.Bake([mesh], []);
        bake.Should().Throw<ArgumentException>().WithMessage("*UV1*");
    }

    [Fact]
    public void EncodePng_RoundTripsThroughEngineImageDecoder()
    {
        BakedLightmap map = LightmapBaker.Bake([Triangle("floor", z: 0f)], [],
            new LightmapBakeSettings { Resolution = 16, AmbientStrength = 0.5f, Padding = 0 }).Single();

        ImageData? decoded = ImageLoader.LoadFromMemory(map.EncodePng(), flipVertical: false);
        decoded.Should().NotBeNull();
        decoded!.Value.Width.Should().Be(16);
        decoded.Value.Height.Should().Be(16);
        decoded.Value.Data.Should().HaveCount(16 * 16 * 4);
    }

    [Fact]
    public void Bake_CancellationIsObservedBeforeStartingMesh()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Action bake = () => LightmapBaker.Bake([Triangle("floor", z: 0f)], [], cancellationToken: cancellation.Token);
        bake.Should().Throw<OperationCanceledException>();
    }

    private static int FindCovered(BakedLightmap map)
    {
        for (int i = 0; i < map.Width * map.Height; i++)
            if (map.Rgba[i * 4 + 3] != 0)
                return i;
        throw new InvalidOperationException("Test lightmap contains no covered texels.");
    }

    private static LightmapBakeMesh LargeHorizontalTriangle(string name, float z)
    {
        Vertex[] vertices =
        [
            new(new(-10, -10, z), -Vector3.UnitZ, RgbaFloat.White, Vector2.Zero, new(0, 0), Vector4.Zero, Vector4.Zero),
            new(new(10, -10, z), -Vector3.UnitZ, RgbaFloat.White, Vector2.UnitX, new(1, 0), Vector4.Zero, Vector4.Zero),
            new(new(0, 10, z), -Vector3.UnitZ, RgbaFloat.White, Vector2.UnitY, new(0, 1), Vector4.Zero, Vector4.Zero)
        ];
        return new LightmapBakeMesh(name, vertices, [0, 1, 2], Matrix4x4.Identity);
    }

    private static LightmapBakeMesh Triangle(string name, float z, float uvMax = 1f)
    {
        Vertex[] vertices =
        [
            new(new(0, 0, z), Vector3.UnitZ, RgbaFloat.White, Vector2.Zero, new(0, 0), Vector4.Zero, Vector4.Zero),
            new(new(1, 0, z), Vector3.UnitZ, RgbaFloat.White, Vector2.UnitX, new(uvMax, 0), Vector4.Zero, Vector4.Zero),
            new(new(0, 1, z), Vector3.UnitZ, RgbaFloat.White, Vector2.UnitY, new(0, uvMax), Vector4.Zero, Vector4.Zero)
        ];
        return new LightmapBakeMesh(name, vertices, [0, 1, 2], Matrix4x4.Identity);
    }
}
