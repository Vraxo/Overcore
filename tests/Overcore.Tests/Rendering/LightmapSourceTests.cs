using AwesomeAssertions;
using Xunit;

namespace Overcore.Tests.Rendering;

public class LightmapSourceTests
{
    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Overcore.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }

    [Fact]
    public void StaticOpenGlShaderUsesTheBakedDiffuseBranchAndUnitOneBinding()
    {
        string root = RepositoryRoot();
        string shader = File.ReadAllText(Path.Combine(root, "src", "OvercoreEditor", "EditorResources", "Shaders", "scene.frag"));
        string renderer = RendererUnit.OpenGl(root);
        shader.Should().Contain("uniform sampler2D uLightmap;")
            .And.Contain("texture(uLightmap, fsin_RawTexCoord1).rgb")
            .And.Contain("base.rgb * bakedDiffuse + bakedEmission")
            .And.Contain("bool mixedLightmap = uHasLightmap == 2")
            .And.Contain("if (mixedLightmap && colorIntensity.w < 0.0)");
        renderer.Should().Contain("TextureUnit.Texture1")
            .And.Contain("GetTexture(renderer.LightmapTextureName, TextureColorSpace.Linear)")
            .And.Contain("program.UploadLightmap(!hasLightmap ? 0 : renderer.LightmapRealtime ? 2 : 1)");
        // The bake-flag encoding moved into the shared Forward+ packing (section 4.3).
        string forwardPlus = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "Pipeline", "ForwardPlus.cs"));
        forwardPlus.Should().Contain("encodeBakeFlags && light.ContributeToLightmap");
    }

    [Fact]
    public void VeldridShaderAndTextureLayoutCarryLightmapBindingAndState()
    {
        string root = RepositoryRoot();
        string renderer = RendererUnit.Veldrid(root);
        string resources = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "VeldridMeshRendererData.cs"));
        renderer.Should().Contain("LightmapTexture").And.Contain("LightmapSampler").And.Contain("LightmapSettings.x > 0.5")
            .And.Contain("mixedLightmap && colorIntensity.w < 0.0");
        resources.Should().Contain("new Vector4[24]")
            .And.Contain("ResolveTexture(null, lightmapTextureName, null, TextureColorSpace.Linear, resources)")
            .And.Contain("data[23] = new Vector4(hasLightmap ? 1f : 0f");
    }
}
