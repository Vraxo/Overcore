using AwesomeAssertions;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>Source-level invariants for the shared static and skinned PBR shader paths.</summary>
public class PbrShaderTests
{
    private static string ShaderDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "src", "OvercoreEditor", "EditorResources", "Shaders");
            if (Directory.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException("Could not find the editor shader directory from the test binary.");
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void NormalMappingHandlesDegenerateAndMirroredUvFrames(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        int start = source.IndexOf("vec3 SurfaceNormal", StringComparison.Ordinal);
        int end = source.IndexOf("void main()", StringComparison.Ordinal);

        start.Should().BeGreaterThanOrEqualTo(0);
        end.Should().BeGreaterThan(start);
        string normalFunction = source[start..end];

        normalFunction.Should().Contain("abs(determinant) < 1e-8");
        normalFunction.Should().Contain("return normal;");
        normalFunction.Should().Contain("determinant < 0.0 ? -1.0 : 1.0");
        normalFunction.Should().Contain("cross(normal, tangent)");
        normalFunction.Should().Contain("inversesqrt(tangentLengthSquared)");
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void DoubleSidedMaterialsFlipTheirNormalOnBackFaces(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        source.Should().Contain("uniform int uDoubleSided;");
        source.Should().Contain("uDoubleSided != 0 && !gl_FrontFacing");
        source.Should().Contain("geometricNormal = -geometricNormal;");
    }

    [Theory]
    [InlineData("scene.vert")]
    [InlineData("skin.vert")]
    [InlineData("shadow.vert")]
    [InlineData("shadow_skinned.vert")]
    public void ColorAndShadowStagesApplyTheSameRotatedUvTransform(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        source.Should().Contain("uniform float uTextureRotation;");
        source.Should().Contain("vec2 baseUv = uTextureCoordinate == 1 ? aTexCoord1 : aTexCoord;");
        source.Should().Contain("vec2 tiledUv = baseUv * uTiling;");
        source.Should().Contain("float c = cos(uTextureRotation);");
        source.Should().Contain("float s = sin(uTextureRotation);");
        source.Should().Contain("vec2(c * tiledUv.x + s * tiledUv.y, -s * tiledUv.x + c * tiledUv.y) + uTextureOffset");
    }

    [Theory]
    [InlineData("scene.vert")]
    [InlineData("skin.vert")]
    [InlineData("shadow.vert")]
    [InlineData("shadow_skinned.vert")]
    public void VertexStagesAcceptAndSelectTheSecondGltfUvSet(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        source.Should().Contain("layout (location = 6) in vec2 aTexCoord1;");
        source.Should().Contain("uniform int uTextureCoordinate;");
        source.Should().Contain("uTextureCoordinate == 1 ? aTexCoord1 : aTexCoord");
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void FragmentStagesCanSelectAnIndependentUvSetForEachMap(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        source.Should().Contain("in vec2 fsin_RawTexCoord1;");
        source.Should().Contain("coordinateSet == 1 ? fsin_RawTexCoord1 : fsin_RawTexCoord");
        foreach (string channel in new[] { "MetallicRoughness", "Normal", "Occlusion", "Emissive" })
            source.Should().Contain($"u{channel}Coordinate");
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void EachPbrMapUsesItsOwnUvTransform(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        foreach (string channel in new[] { "MetallicRoughness", "Normal", "Occlusion", "Emissive" })
        {
            source.Should().Contain($"u{channel}Tiling");
            source.Should().Contain($"u{channel}Offset");
            source.Should().Contain($"u{channel}Rotation");
        }
        source.Should().Contain("in vec2 fsin_RawTexCoord;");
        source.Should().Contain("TransformMaterialUv(SelectMaterialUv(");
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void OpenGlSpecularIblUsesTheGeneratedSplitSumBrdfLut(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        source.Should().Contain("uniform sampler2D uBrdfLut;");
        source.Should().Contain("texture(uBrdfLut, vec2(max(dot(norm, viewDir), 0.0), roughness)).rg");
        source.Should().Contain("prefiltered * (f0 * brdf.x + brdf.y)");
    }

    [Fact]
    public void StaticAndSkinnedSplitSumIblStayInSync()
    {
        string directory = ShaderDirectory();
        string staticShader = File.ReadAllText(Path.Combine(directory, "scene.frag"));
        string skinnedShader = File.ReadAllText(Path.Combine(directory, "skin.frag"));
        string IblBlock(string source)
        {
            int start = source.IndexOf("vec3 result = vec3(0.0);", StringComparison.Ordinal);
            int end = source.IndexOf("if (uHasDirLight)", start, StringComparison.Ordinal);
            start.Should().BeGreaterThanOrEqualTo(0);
            end.Should().BeGreaterThan(start);
            return source[start..end];
        }
        string staticBlock = IblBlock(staticShader);
        staticBlock.Should().Contain("if (!mixedLightmap)\n            result += diffuseWeight * irradiance * albedo * ao;\n        result += specularIbl * ao;");
        string normalizedStatic = staticBlock.Replace(
            "if (!mixedLightmap)\n            result += diffuseWeight * irradiance * albedo * ao;\n        result += specularIbl * ao;",
            "result += (diffuseWeight * irradiance * albedo + specularIbl) * ao;");
        normalizedStatic.Should().Be(IblBlock(skinnedShader));
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void LocalReflectionProbesBlendGlobalIblAndUseBoxProjectedSpecularLookup(string shader)
    {
        string source = File.ReadAllText(Path.Combine(ShaderDirectory(), shader));
        source.Should().Contain("uniform samplerCube uGlobalIrradianceMap;");
        source.Should().Contain("uniform samplerCube uGlobalPrefilteredEnvironment;");
        source.Should().Contain("uniform samplerCube uSecondaryIrradianceMap;");
        source.Should().Contain("uniform samplerCube uSecondaryPrefilteredEnvironment;");
        source.Should().Contain("uLocalProbeWeight");
        source.Should().Contain("primaryWeight");
        source.Should().Contain("secondaryWeight");
        source.Should().Contain("globalWeight");
        source.Should().Contain("insidePrimary");
        source.Should().Contain("insideSecondary");
        source.Should().Contain("FragPos + reflection * boxDistance - uProbeCenter");
    }

    [Fact]
    public void OpenGlEnvironmentUsesOnlyActiveEnabledSkyboxes()
    {
        string root = Path.GetFullPath(Path.Combine(ShaderDirectory(), "..", "..", "..", ".."));
        string renderer = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "OpenTK", "OpenGLSceneRenderer.cs"));
        renderer.Should().Contain(".Where(gameObject => gameObject.ActiveInHierarchy)");
        renderer.Should().Contain(".Where(skybox => skybox.Enabled)");
    }

    [Fact]
    public void StaticAndSkinnedNormalMappingStayInSync()
    {
        string directory = ShaderDirectory();
        string staticShader = File.ReadAllText(Path.Combine(directory, "scene.frag"));
        string skinnedShader = File.ReadAllText(Path.Combine(directory, "skin.frag"));
        string Function(string source)
        {
            int start = source.IndexOf("vec3 SurfaceNormal", StringComparison.Ordinal);
            int end = source.IndexOf("void main()", StringComparison.Ordinal);
            return source[start..end];
        }

        Function(staticShader).Should().Be(Function(skinnedShader));
    }
}
