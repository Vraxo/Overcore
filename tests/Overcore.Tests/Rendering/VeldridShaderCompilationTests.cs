using System.Reflection;
using System.Text;
using AwesomeAssertions;
using Overcore.Rendering;
using Veldrid;
using Veldrid.SPIRV;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Every GLSL stage the Veldrid backend keeps as a C# string, compiled with the same Shaderc the engine uses at run
/// time.
/// </summary>
/// <remarks>
/// <para>
/// This is the check CI could not do: <c>glslangValidator</c> runs over the OpenGL stages because they are files on
/// disk, while these live in string literals and are compiled when a renderer is constructed — so a typo here builds
/// green, tests green, and shows up as a black screen the first time the Veldrid backend draws. Compiling them in a
/// test is the same compiler called one step earlier.
/// </para>
/// <para>
/// Two shapes are covered, because the sources have two: local verbatim literals inside the renderers (extracted by
/// scanning the files, since a <c>const</c> inside a method is not reflectable) and the composed skinning stages on
/// <see cref="VeldridSkinShaders"/> (read by reflection, since those are raw literals concatenated with the shared
/// skin functions). The floor on how many stages each scan finds is what keeps a broken scan from passing: one that
/// finds nothing must not read as a clean run.
/// </para>
/// </remarks>
public class VeldridShaderCompilationTests
{
    /// <summary>Stages found in the renderer sources today; fewer means the scan stopped seeing them.</summary>
    private const int KnownScannedStageCount = 21;

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Overcore.slnx")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }

    public static TheoryData<string, string, ShaderStages> ScannedStages()
    {
        TheoryData<string, string, ShaderStages> data = [];
        string rendering = Path.Combine(RepositoryRoot(), "src", "Overcore", "Rendering");
        foreach (string file in Directory.GetFiles(rendering, "*.cs"))
        {
            // OpenTK's stages are files under EditorResources/Shaders and have their own check; the custom-shader
            // source is a template, not a stage.
            if (Path.GetFileName(file) is "CustomShaderSource.cs")
                continue;

            int ordinal = 0;
            foreach (string stage in ExtractStages(File.ReadAllText(file)))
            {
                data.Add($"{Path.GetFileName(file)} #{ordinal++}", stage, StageOf(stage));
            }
        }

        return data;
    }

    /// <summary>The composed skinning stages, which no literal scan can reconstruct.</summary>
    public static TheoryData<string, string, ShaderStages> SkinningStages()
    {
        TheoryData<string, string, ShaderStages> data = [];
        foreach (FieldInfo field in typeof(VeldridSkinShaders).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is string source
                && source.TrimStart().StartsWith("#version", StringComparison.Ordinal))
            {
                data.Add(field.Name, source, StageOf(source));
            }
        }

        return data;
    }

    /// <summary>The scanned stage count, so a scan that stops seeing the sources fails instead of passing vacuously.</summary>
    [Fact]
    public void TheScanFindsTheStagesThatExist()
    {
        ScannedStages().Count.Should().BeGreaterThanOrEqualTo(
            KnownScannedStageCount,
            "the extraction has to find the stages that are there, or the compile below proves nothing");

        // Scene, shadow and outline vertex stages; all three carry the shared skin functions.
        SkinningStages().Count.Should().Be(3);
    }

    [Theory]
    [MemberData(nameof(ScannedStages))]
    public void EveryScannedStageCompiles(string identity, string source, ShaderStages stage)
        => Compile(identity, source, stage);

    [Theory]
    [MemberData(nameof(SkinningStages))]
    public void EverySkinningStageCompiles(string identity, string source, ShaderStages stage)
        => Compile(identity, source, stage);

    private static void Compile(string identity, string source, ShaderStages stage)
    {
        SpirvCompilationResult result = default!;
        // The file name is only for the compiler's diagnostics; the stage is explicit. The options are default except
        // for being *an instance*: a default-constructed GlslCompileOptions carries a null macro map, which Shaderc's
        // wrapper dereferences, so "no options" has to be spelled out rather than omitted.
        GlslCompileOptions options = new(debug: false);
        Action compile = () => result = SpirvCompilation.CompileGlslToSpirv(source, identity, stage, options);

        compile.Should().NotThrow($"{identity} is a stage the Veldrid backend compiles at run time");
        result.SpirvBytes.Should().NotBeNull();
        result.SpirvBytes.Length.Should().BeGreaterThan(0);
    }

    /// <summary>A stage that writes <c>gl_Position</c> is a vertex stage; nothing else in this backend is.</summary>
    private static ShaderStages StageOf(string source) =>
        source.Contains("gl_Position", StringComparison.Ordinal) ? ShaderStages.Vertex : ShaderStages.Fragment;

    /// <summary>
    /// Every verbatim string literal in <paramref name="text"/> whose first non-space character begins with
    /// <c>#version</c>. Doubled quotes are the C# escape inside a verbatim literal, so <c>""</c> becomes one.
    /// </summary>
    private static IEnumerable<string> ExtractStages(string text)
    {
        int search = 0;
        while (search < text.Length)
        {
            int open = text.IndexOf("@\"", search, StringComparison.Ordinal);
            if (open < 0)
            {
                yield break;
            }

            StringBuilder literal = new();
            int cursor = open + 2;
            while (cursor < text.Length)
            {
                char current = text[cursor];
                if (current == '"')
                {
                    if (cursor + 1 < text.Length && text[cursor + 1] == '"')
                    {
                        literal.Append('"');
                        cursor += 2;
                        continue;
                    }

                    break;
                }

                literal.Append(current);
                cursor++;
            }

            string body = literal.ToString();
            if (body.TrimStart().StartsWith("#version", StringComparison.Ordinal))
            {
                yield return body;
            }

            search = cursor + 1;
        }
    }
}
