using AwesomeAssertions;
using Xunit;

namespace Overcore.Tests.Rendering;

public class VeldridPbrSourceTests
{
    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Overcore.slnx")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }

    [Fact]
    public void VeldridSceneShaderSamplesEveryPbrMapAndUvSet()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "SceneRenderer.cs"));
        source.Should().Contain("layout(location = 4) in vec2 TexCoord1;");
        source.Should().Contain("layout(set = 1, binding = 8) uniform texture2D EmissiveTexture;");
        source.Should().Contain("layout(set = 1, binding = 10) uniform texture2D LightmapTexture;");
        source.Should().Contain("LightmapSettings.x > 0.5");
        source.Should().Contain("layout(set = 3, binding = 0) uniform textureCube IrradianceTexture;");
        source.Should().Contain("layout(set = 3, binding = 2) uniform textureCube PrefilteredEnvironment;");
        source.Should().Contain("layout(set = 3, binding = 4) uniform texture2D BrdfLutTexture;");
        source.Should().Contain("prefiltered * (f0 * brdf.x + brdf.y)");
        source.Should().Contain("PixelFormat.R16_G16_Float");
        source.Should().Contain("textureLod(samplerCube(PrefilteredEnvironment, PrefilteredSampler)");
        string resources = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "ResourceManager.cs"));
        resources.Should().Contain("GenerateMipmaps(cubemap)");
        source.Should().Contain("int(setIndex + 0.5) == 1 ? fsin_Uv1 : fsin_Uv0");
        source.Should().Contain("texture(sampler2D(MetallicRoughnessTexture, MetallicRoughnessSampler), uv)");
        source.Should().Contain("texture(sampler2D(NormalTexture, NormalSampler), uv)");
        source.Should().Contain("texture(sampler2D(OcclusionTexture, OcclusionSampler), aoUv)");
        source.Should().Contain("texture(sampler2D(EmissiveTexture, EmissiveSampler), emissiveUv)");
        source.Should().Contain("DirectPbr(DirectionalColorAmbient.rgb");
        source.Should().Contain("PointPositionRange[i]");
        source.Should().Contain("SpotPositionRange[i]");
        source.Should().Contain("AlphaMode == MaterialAlphaMode.Blend");
        source.Should().Contain("OrderByDescending(draw => draw.ViewDepth)");
        source.Should().Contain("sourceAlphaFactor: BlendFactor.One");
        source.Should().Contain("FaceCullMode.Back");
        source.Should().Contain("_doubleSidedPipeline");
        source.Should().Contain("depthWriteEnabled: false");
        source.Should().Contain("ShadowCasters.IsVisible(gameObject)");
    }

    [Fact]
    public void VeldridBackendPacksTheJointPaletteAndRestoresBindPoseWhenUnbound()
    {
        // GPU skinning now: the palette goes up as BonePalette-packed texels and the shader moves the vertices.
        // The one CPU deformation left is the blend shapes, and a mesh that loses its morphs must get its bind
        // pose back rather than keep drawing the last deformed buffer.
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "VeldridMeshRendererData.cs"));
        source.Should().Contain("skeleton.FillJointMatrices(rendererWorld, jointMatrices)");
        source.Should().Contain("BonePalette.Pack(jointMatrices, _palette)");
        source.Should().Contain("BlendShapes.MorphPosition(source.Position, _mesh.MorphTargets");
        source.Should().Contain("commandList.UpdateBuffer(VertexBuffer, 0, _drawnVertices)");
        source.Should().Contain("commandList.UpdateBuffer(VertexBuffer, 0, _sourceVertices)");
        string scene = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "SceneRenderer.cs"));
        scene.Should().Contain("data.UpdateBlendShapes(commandList, skinnedMesh)");
        scene.Should().Contain("data.UpdatePalette(skinnedMesh!.Skeleton!");
    }

    [Fact]
    public void VeldridDirectionalShadowPassUsesCascadeArrayAndMaterialAlphaCutouts()
    {
        string shadow = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "VeldridShadowRenderer.cs"));
        shadow.Should().Contain("ShadowCasters.Collect(gameObjects)");
        shadow.Should().Contain("ShadowCasters.IsVisibleToCascade(gameObject, cascade, frame, frame.Culler)");
        shadow.Should().Contain("ShadowCasters.IsVisibleToLight(gameObject, light)");
        shadow.Should().Contain("Texture2D((uint)side, (uint)side, 1, (uint)layers");
        shadow.Should().Contain("frame.Cascades[layer].LightViewProjection");
        shadow.Should().Contain("data.UpdateBlendShapes(commandList");
        shadow.Should().Contain("data.UpdatePalette(");
        shadow.Should().Contain("if (material.AlphaMode == MaterialAlphaMode.Blend)");
        shadow.Should().Contain("base.a < BaseUvSettings.z");
        shadow.Should().Contain("ShadowCasters.CullsFrontFaces(gameObject)");
        string openglShadow = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "OpenTK", "OpenGLShadowRenderer.cs"));
        openglShadow.Should().Contain("ShadowCasters.IsVisibleToCascade(gameObject, layer, frame, frame.Culler)");
        openglShadow.Should().Contain("ShadowCasters.IsVisibleToLight(gameObject, light)");

        string scene = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "SceneRenderer.cs"));
        scene.Should().Contain("float CascadeVisibility(int cascade");
        scene.Should().Contain("ShadowFilter.z");
        scene.Should().Contain("AlphaSettings.y < 0.5");
        scene.Should().Contain("?.ReceiveShadows ?? true");
    }

    [Fact]
    public void VeldridTextureLoaderUsesSrgbFormatsForColorMapsAndLinearFormatsForDataMaps()
    {
        string loader = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "TextureLoader.cs"));
        loader.Should().Contain("PixelFormat.R8_G8_B8_A8_UNorm_SRgb");
        loader.Should().Contain("PixelFormat.R8_G8_B8_A8_UNorm,");
        string manager = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "ResourceManager.cs"));
        manager.Should().Contain("TextureColorSpace.Linear ? _linearTextures : _textures");
    }

    [Fact]
    public void VeldridReflectionProbeBindingsBlendGlobalIblAndBoxProjectSpecularSamples()
    {
        string scene = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "SceneRenderer.cs"));
        scene.Should().Contain("GlobalIrradianceTexture");
        scene.Should().Contain("GlobalPrefilteredEnvironment");
        scene.Should().Contain("EnvironmentProbeBinding");
        string probes = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Components", "ReflectionProbe.cs"));
        probes.Should().Contain("EnvironmentProbeParameters").And.Contain("SelectBlend");
        scene.Should().Contain("BoxProjectedReflection");
        scene.Should().Contain("SecondaryPrefilteredEnvironment");
        scene.Should().Contain("secondaryWeight");
        string data = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "VeldridMeshRendererData.cs"));
        data.Should().Contain("new Vector4[24]");
        data.Should().Contain("ResolveTexture(null, lightmapTextureName, null, TextureColorSpace.Linear, resources)");
        data.Should().Contain("environment.ProbeMax");
        data.Should().Contain("environment.SecondaryProbeMax");
    }

    [Fact]
    public void VeldridMaterialUploadIncludesPbrFactorsAlphaModeAndPerMapUvTransforms()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering", "VeldridMeshRendererData.cs"));
        foreach (string property in new[]
        {
            "material.BaseColorFactor", "material.MetallicFactor", "material.RoughnessFactor",
            "material.NormalScale", "material.OcclusionStrength", "material.EmissiveStrength",
            "material.MetallicRoughnessTextureRotation", "material.NormalTextureCoordinate",
            "material.OcclusionTextureOffset", "material.EmissiveTextureTiling", "material.AlphaMode"
        })
            source.Should().Contain(property);
    }
}
