using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Rendering;
using System.Text.RegularExpressions;
using Xunit;

namespace Overcore.Tests.RenderingTests;

/// <summary>
/// The contract between the palette the CPU packs and the textures the Veldrid skinning shaders fetch. The
/// shaders are strings in <see cref="VeldridSkinShaders"/> rather than files, so the assertions point at the
/// constants directly — and one of them checks the math is still literally <c>skin.vert</c>'s math, because the
/// two backends share one packer and may not drift apart.
/// </summary>
public class VeldridSkinningShaderTests
{
    public enum Stage
    {
        Scene,
        Shadow,
        Outline
    }

    private static string Shader(Stage stage) => stage switch
    {
        Stage.Scene => VeldridSkinShaders.SceneVertex,
        Stage.Shadow => VeldridSkinShaders.ShadowVertex,
        _ => VeldridSkinShaders.OutlineVertex
    };

    // ---------------------------------------------------------------- the palette constants

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void TheBoneTextureIsThreeTexelsPerBone_AsThePalettePacks(Stage stage)
    {
        // The shaders compute `bone * 3`. If either side changed that stride, every bone after the first would
        // read another bone's matrix.
        string shader = Shader(stage);
        shader.Should().Contain("bone * 3");
        shader.Should().Contain($"bone * {BonePalette.TexelsPerBone}");
    }

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void TheShaderReassemblesTheColumnsThePalettePacks(Stage stage)
    {
        // A texel is a column, so GLSL's mat4(column0, column1, column2, column3) is the matrix itself. Reading
        // the texels as rows would transpose every bone and shear a rotating limb.
        string shader = Shader(stage);
        shader.Should().Contain("mat4(column0, column1, column2, vec4(0.0, 0.0, 0.0, 1.0))");
        shader.Should().NotContain("row0");
    }

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void TheSkinningShaderReconstructsTheFourthColumnAsTheAffineConstant(Stage stage)
    {
        // The palette drops the fourth column because an affine matrix always has (0, 0, 0, 1) there. If a
        // shader did not put it back, every vertex would be scaled to the origin by the zero.
        Shader(stage).Should().Contain("vec4(0.0, 0.0, 0.0, 1.0)");
    }

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void TheSkinningShadersReadTheBonePaletteByName(Stage stage)
    {
        // Matched against what the resource layouts declare; a rename on either side binds nothing and samples
        // whatever else sits in the set.
        string shader = Shader(stage);
        shader.Should().Contain("uniform texture2D BoneTexture");
        shader.Should().Contain("uniform sampler BoneSampler");
    }

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void AVerticesFourInfluencesAreBlendedByWeight(Stage stage)
    {
        string shader = Shader(stage);
        shader.Should().Contain("boneWeights.x");
        shader.Should().Contain("boneWeights.y");
        shader.Should().Contain("boneWeights.z");
        shader.Should().Contain("boneWeights.w");
    }

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void AnUnweightedVertexTakesTheIdentityRatherThanAZeroMatrix(Stage stage)
    {
        // Without this a mesh with no bone data is annihilated by a zero matrix — the "imported character
        // disappears to a point" failure, moved from the importer to the shader.
        Shader(stage).Should().Contain("mat4(1.0)");
    }

    // ---------------------------------------------------------------- the vertex layout's locations

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void TheSkinningShaderBindsTheBoneAttributesTheVertexLayoutDeclares(Stage stage)
    {
        // The Veldrid layout (VeldridRenderer) puts bones at location 5 and weights at 6, one past the two UV
        // sets. A shader reading either from another location would fetch a colour or a texcoord and skin by it.
        string shader = Shader(stage);
        shader.Should().Contain("layout(location = 5) in vec4 BoneIndices");
        shader.Should().Contain("layout(location = 6) in vec4 BoneWeights");
    }

    // ---------------------------------------------------------------- the three stages agree

    [Theory]
    [InlineData(Stage.Scene)]
    [InlineData(Stage.Shadow)]
    [InlineData(Stage.Outline)]
    public void AllStagesShareTheOneSkinningImplementation(Stage stage)
    {
        // Scene, shadow and outline must deform a vertex identically, or the shadow and the selection outline
        // stop following the pose.
        Shader(stage).Should().Contain(VeldridSkinShaders.SkinFunctions);
    }

    // ---------------------------------------------------------------- the two backends agree

    [Fact]
    public void ThePaletteMathIsTheOpenGlSkinningShadersMath()
    {
        // skin.vert and VeldridSkinShaders are two hand-written copies of one algorithm over one packer. This
        // normalizes the identifiers that legitimately differ (varying names, the sampler binding) and then
        // demands the remaining text match — the strictest form of "the backends deform the same".
        string openGl = ShaderFile("skin.vert");
        string functions = openGl[openGl.IndexOf("mat4 BoneMatrix(int bone)", StringComparison.Ordinal)..];
        functions = functions[..functions.IndexOf("void main", StringComparison.Ordinal)].TrimEnd();

        string normalizedOpenGl = Normalize(functions
            .Replace("uBoneTexture", "sampler2D(BoneTexture, BoneSampler)")
            .Replace("aWeights", "boneWeights")
            .Replace("aBones", "boneIndices")
            .Replace("SkinMatrix()", "SkinMatrix(vec4 boneIndices, vec4 boneWeights)"));

        Normalize(VeldridSkinShaders.SkinFunctions).Should().Be(normalizedOpenGl,
            "the Veldrid skinning math is a copy of the OpenGL one");
    }

    private static string Normalize(string text) => Regex.Replace(
        string.Join("\n", text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))),
        @"\s+", " ").Trim();

    private static string ShaderFile(string fileName) => File.ReadAllText(Find($"src/OvercoreEditor/EditorResources/Shaders/{fileName}"));

    /// <summary>Walks up from the test binary until the repository root, the way the stylesheet tests do.</summary>
    private static string Find(string relativePath)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, relativePath);

            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"'{relativePath}' not found above '{AppContext.BaseDirectory}'.");
    }
}
