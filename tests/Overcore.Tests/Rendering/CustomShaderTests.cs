using AwesomeAssertions;
using Overcore.Rendering;
using Overcore.Utils;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The parts of a custom shader that need no graphics context: what is read out of the file, what is handed to the
/// compiler, the hooks the engine's stages offer it, and reloading.
/// </summary>
public class CustomShaderTests
{
    [Fact]
    public void BothHooksAndTheUnlitSwitchAreFound()
    {
        CustomShaderSource source = CustomShaderSource.Parse(
            "#pragma unlit\nvoid vertex(inout Vertex v) { }\nvoid surface (inout Surface s)\n{\n}\n");

        source.HasVertex.Should().BeTrue();
        source.HasSurface.Should().BeTrue();
        source.Unlit.Should().BeTrue();
    }

    [Fact]
    public void ACommentedOutOrOnlyDeclaredHookIsNotOne()
    {
        CustomShaderSource source = CustomShaderSource.Parse(
            "// void vertex(inout Vertex v) {}\n/* #pragma unlit\nvoid surface(inout Surface s) {} */\nvoid vertex(inout Vertex v);\n");

        source.HasVertex.Should().BeFalse();
        source.HasSurface.Should().BeFalse();
        source.Unlit.Should().BeFalse();
    }

    [Fact]
    public void SettableUniformsAreReadWithTheirTypesAndDefaults()
    {
        IReadOnlyList<ShaderProperty> properties = CustomShaderSource.Parse("""
            #pragma linear mask
            uniform float amount = 0.5, unset;
            uniform int count = 3;
            uniform bool enabled = true;
            uniform vec2 scale = vec2(2.0);
            uniform vec3 tint = vec3(1.0, 0.5, 0.25);
            uniform vec4 rim = vec4(unknown, 1.0);
            uniform sampler2D mask, detail;
            uniform float weights[4];
            uniform mat4 transform;
            uniform float uTime;
            void surface(inout Surface s) { float uniformlySampled = 1.0; }
            """).Properties;

        properties.Select(property => property.Name)
            .Should().Equal("amount", "unset", "count", "enabled", "scale", "tint", "rim", "mask", "detail");
        properties.Select(property => property.Type).Should().Equal(
            ShaderPropertyType.Float, ShaderPropertyType.Float, ShaderPropertyType.Int, ShaderPropertyType.Bool,
            ShaderPropertyType.Vector2, ShaderPropertyType.Vector3, ShaderPropertyType.Vector4,
            ShaderPropertyType.Texture, ShaderPropertyType.Texture);

        properties[0].Default.Should().Equal(0.5f);
        properties[1].Default.Should().Equal(0f);
        properties[2].Default.Should().Equal(3f);
        properties[3].Default.Should().Equal(1f);
        properties[4].Default.Should().Equal(2f, 2f);
        properties[5].Default.Should().Equal(1f, 0.5f, 0.25f);
        properties[6].Default.Should().Equal(0f, 0f, 0f, 0f);
        properties[7].Linear.Should().BeTrue();
        properties[8].Linear.Should().BeFalse();
    }

    [Fact]
    public void EachStageGetsItsOwnHookNumberedAsTheFile()
    {
        CustomShaderSource source = CustomShaderSource.Parse(
            "uniform float uTime;\nvoid vertex(inout Vertex v) { v.position *= 2.0; }\nvoid surface(inout Surface s) { discard; }\n");
        const string stage = "#version 330 core\nvoid main() {}\n";

        string vertex = source.Compose(stage, ShaderStageKind.Vertex);
        string fragment = source.Compose(stage, ShaderStageKind.Fragment);

        vertex.Should().StartWith("#version 330 core\n#define OVERCORE_VERTEX_STAGE\n#define OVERCORE_VERTEX\n")
            .And.Contain("uniform vec3 uCameraPosition;")
            .And.Contain("#line 2\nvoid main() {}")
            .And.Contain("#line 1 1\n")
            .And.Contain("v.position *= 2.0;")
            .And.NotContain("discard");
        // The file declares uTime itself, so it is not declared a second time.
        vertex.Split("uniform float uTime;").Should().HaveCount(2);

        fragment.Should().Contain("#define OVERCORE_SURFACE\n")
            .And.Contain("discard")
            .And.NotContain("v.position")
            .And.NotContain("OVERCORE_UNLIT");
    }

    [Theory]
    [InlineData("scene.vert")]
    [InlineData("skin.vert")]
    [InlineData("shadow.vert")]
    [InlineData("shadow_skinned.vert")]
    public void EveryVertexStageOffersTheSameVertexHook(string name)
    {
        string source = Shader(name);

        source.Should().Contain("#ifdef OVERCORE_VERTEX\nvoid vertex(inout Vertex v);\n#endif").And.Contain("vertex(v);");
        Block(source, "struct Vertex").Should().Be(Block(Shader("scene.vert"), "struct Vertex"));
    }

    [Theory]
    [InlineData("scene.frag")]
    [InlineData("skin.frag")]
    public void BothColourFragmentStagesOfferTheSameSurfaceHook(string name)
    {
        string source = Shader(name);

        source.Should().Contain("void surface(inout Surface s);")
            .And.Contain("surface(s);")
            .And.Contain("#ifdef OVERCORE_UNLIT");
        Block(source, "struct Surface").Should().Be(Block(Shader("scene.frag"), "struct Surface"));
    }

    [Fact]
    public void TheTemplateUsesBothHooks()
    {
        CustomShaderSource template = CustomShaderSource.Parse(CustomShaderSource.Template);

        template.HasVertex.Should().BeTrue();
        template.HasSurface.Should().BeTrue();
        template.Unlit.Should().BeFalse();
        template.Properties.Select(property => property.Name).Should().Equal("tint", "sway");
    }

    [Fact]
    public void ASavedFileIsReadAgainAndAMissingOneDrawsTheErrorShader()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string? previous = ProjectFiles.ProjectRoot;

        try
        {
            ProjectFiles.ProjectRoot = root;
            CustomShaderLibrary.Clear();
            CustomShaderLibrary.Load("missing.glsl").Source.Should().BeSameAs(CustomShaderSource.Error);

            string file = Path.Combine(root, "test.glsl");
            File.WriteAllText(file, "void surface(inout Surface s) {}");
            LoadedShader first = CustomShaderLibrary.Load("test.glsl");
            first.Source.HasVertex.Should().BeFalse();

            File.WriteAllText(file, "void vertex(inout Vertex v) {}");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
            Thread.Sleep(400); // Past the interval a loaded file is trusted for.

            LoadedShader second = CustomShaderLibrary.Load("test.glsl");
            second.Version.Should().NotBe(first.Version);
            second.Source.HasVertex.Should().BeTrue();
        }
        finally
        {
            ProjectFiles.ProjectRoot = previous;
            CustomShaderLibrary.Clear();
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Block(string source, string opening)
    {
        int start = source.IndexOf(opening, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        return source[start..source.IndexOf("};", start, StringComparison.Ordinal)];
    }

    private static string Shader(string name)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "src", "OvercoreEditor", "EditorResources", "Shaders", name);
            if (File.Exists(path))
            {
                return File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
            }
        }

        throw new FileNotFoundException($"Could not find the shader '{name}' from the test binary.");
    }
}
