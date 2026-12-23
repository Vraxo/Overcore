using System.Numerics;
using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Shadows;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The CPU half of the local-shadow matrix data texture: packing, layer order, and the layout the GLSL reconstructs.
/// </summary>
/// <remarks>
/// The receiver used to read <c>uniform mat4 uLocalShadowMatrices[24]</c>. The replacement reads four texels per
/// matrix, so this file pins the two properties a driver failure must not be allowed to trade away: the same matrix
/// lands in the same slot, and multiplying through the reconstructed matrix gives the same answer.
/// </remarks>
public class LocalShadowMatrixDataTests
{
    private static Camera Camera()
    {
        GameObject gameObject = new("camera");
        Camera camera = new();
        gameObject.AddComponent(camera);

        return camera;
    }

    /// <summary>
    /// The same row-major float order the old <c>GL.UniformMatrix4(..., transpose: false)</c> upload supplied, which
    /// GL interpreted as columns and the new <c>mat4(texel0, texel1, texel2, texel3)</c> constructor also uses as
    /// columns.
    /// </summary>
    private static Matrix4x4 Reconstruct(ReadOnlySpan<float> rows)
    {
        // The shader's mat4(column0, column1, column2, column3), expressed as the System.Numerics row-vector matrix
        // the same memory produces when uploaded with transpose: false.
        return new Matrix4x4(
            rows[0], rows[1], rows[2], rows[3],
            rows[4], rows[5], rows[6], rows[7],
            rows[8], rows[9], rows[10], rows[11],
            rows[12], rows[13], rows[14], rows[15]);
    }

    private static Matrix4x4 ReconstructSlot(float[] data, int slot) =>
        Reconstruct(data.AsSpan(slot * 16, 16));

    private static float[] RowMajor(Matrix4x4 matrix) =>
    [
        matrix.M11, matrix.M12, matrix.M13, matrix.M14,
        matrix.M21, matrix.M22, matrix.M23, matrix.M24,
        matrix.M31, matrix.M32, matrix.M33, matrix.M34,
        matrix.M41, matrix.M42, matrix.M43, matrix.M44
    ];

    [Fact]
    public void PackingIsOneTextureRowOfMatricesThenRects()
    {
        // 64 atlas slots (LocalShadowAtlas.MaxFaces): four texels per matrix, then one rect texel per slot.
        LocalShadowMatrixData.MatrixCount.Should().Be(64);
        LocalShadowMatrixData.TexelsPerMatrix.Should().Be(4);
        LocalShadowMatrixData.RectTexelOffset.Should().Be(256);
        LocalShadowMatrixData.Width.Should().Be(320);
        LocalShadowMatrixData.FloatCount.Should().Be(320 * 4);
    }

    [Fact]
    public void AnEmptyFrameFillsEverySlotWithIdentity()
    {
        // A slot left uninitialised would transform a receiver's shadow lookup by whatever the driver put there.
        float[] data = new float[LocalShadowMatrixData.FloatCount];

        LocalShadowMatrixData.Pack(ShadowFrame.None, data);

        for (int slot = 0; slot < LocalShadowMatrixData.MatrixCount; slot++)
        {
            data.AsSpan(slot * 16, 16).ToArray().Should().Equal(RowMajor(Matrix4x4.Identity));
        }

        // Unused rects are zero: a degenerate tile at the atlas corner, unreachable because the receiver
        // loop only walks admitted lights.
        data.AsSpan(LocalShadowMatrixData.RectTexelOffset * 4).ToArray().Should().OnlyContain(value => value == 0f);
    }

    [Fact]
    public void APackedSlotReconstructsTheSameMatrixTheUniformArraySupplied()
    {
        Matrix4x4 matrix = Matrix4x4.CreateLookAt(
            new Vector3(3f, 7f, -2f),
            new Vector3(3f, 7f, -2f) + Vector3.Normalize(new Vector3(0.3f, -1f, 0.2f)),
            Vector3.UnitY) *
            Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 1f, 0.2f, 40f);

        GameObject pointObject = new("point");
        pointObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.Hard, Range = 20f });
        ShadowFrame frame = ShadowFrame.Build([pointObject], Camera(), 1f);
        LocalShadowLight light = frame.LocalLights.Single();
        int slot = light.FirstSlot;
        Matrix4x4 packedMatrix = light.ViewProjections[0];

        float[] data = new float[LocalShadowMatrixData.FloatCount];
        data.AsSpan(0, 16).Fill(float.NaN);
        LocalShadowMatrixData.Pack(frame, data);

        // Reconstruct exactly as the shader does: four packed texels become mat4 columns.
        Matrix4x4 rebuilt = ReconstructSlot(data, slot);

        Vector4 world = new(1.25f, -0.5f, 8f, 1f);
        Vector4 expected = Vector4.Transform(world, packedMatrix);
        Vector4 actual = Vector4.Transform(world, rebuilt);

        actual.X.Should().BeApproximately(expected.X, 1e-5f);
        actual.Y.Should().BeApproximately(expected.Y, 1e-5f);
        actual.Z.Should().BeApproximately(expected.Z, 1e-5f);
        actual.W.Should().BeApproximately(expected.W, 1e-5f);
    }

    [Fact]
    public void APackedRowsLayoutIsTheRowVectorMatrixNotItsTranspose()
    {
        // The old upload handed these row-major fields to GL, which reads them as columns. Constructing a mat4 from
        // the four row texels as columns therefore reproduces the same matrix. A transpose here would mirror every
        // local shadow about the light.
        GameObject pointObject = new("point");
        pointObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.Hard, Range = 20f });
        ShadowFrame frame = ShadowFrame.Build([pointObject], Camera(), 1f);
        LocalShadowLight light = frame.LocalLights.Single();
        Matrix4x4 matrix = light.ViewProjections[0];

        float[] data = new float[LocalShadowMatrixData.FloatCount];
        LocalShadowMatrixData.Pack(frame, data);
        float[] packed = data.AsSpan(light.FirstSlot * 16, 16).ToArray();
        Matrix4x4 reconstructed = Reconstruct(packed);
        Vector4 point = new(0.5f, -2f, 3f, 1f);

        // The packer writes each System.Numerics row into one RGBA texel.
        packed.Should().Equal(RowMajor(matrix));

        Vector4 expected = Vector4.Transform(point, matrix);
        Vector4 actual = Vector4.Transform(point, reconstructed);
        Vector4 transposed = Vector4.Transform(point, Matrix4x4.Transpose(matrix));

        actual.Should().Be(expected);
        actual.Should().NotBe(transposed, "a view-projection matrix is not symmetric; a transpose would mirror the shadow");

        // The shader's multiply is `M * v` with those columns, which equals the row-vector `v * M`.
        // Column i of the GLSL matrix is packed row i, so the multiply walks the packed floats with a stride of
        // four: component i is texel0[i] * x + texel1[i] * y + texel2[i] * z + texel3[i] * w.
        float[] glsl = new float[4];
        for (int column = 0; column < 4; column++)
        {
            glsl[column] =
                packed[column] * point.X +
                packed[column + 4] * point.Y +
                packed[column + 8] * point.Z +
                packed[column + 12] * point.W;
        }

        glsl[0].Should().BeApproximately(expected.X, 1e-5f);
        glsl[1].Should().BeApproximately(expected.Y, 1e-5f);
        glsl[2].Should().BeApproximately(expected.Z, 1e-5f);
        glsl[3].Should().BeApproximately(expected.W, 1e-5f);
    }

    [Fact]
    public void PointLightFacesOccupyTheirSlotsAndRectsAndUnusedSlotsStayIdentity()
    {
        GameObject pointObject = new("point");
        pointObject.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.Hard, Range = 20f });
        ShadowFrame frame = ShadowFrame.Build([pointObject], Camera(), 1f);
        float[] data = new float[LocalShadowMatrixData.FloatCount];

        LocalShadowMatrixData.Pack(frame, data);

        LocalShadowLight light = frame.LocalLights.Single();
        light.FirstSlot.Should().Be(0);
        light.FaceCount.Should().Be(6);

        for (int face = 0; face < light.FaceCount; face++)
        {
            int slot = light.FirstSlot + face;
            data.AsSpan(slot * 16, 16).ToArray().Should().Equal(RowMajor(light.ViewProjections[face]));

            // The rect texel after the matrices carries the face's atlas tile in UV (minU, minV, sizeU, sizeV).
            Vector4 tile = light.Tiles[face];
            float inverseSide = 1f / LocalShadowAtlas.Side;
            data.AsSpan((LocalShadowMatrixData.RectTexelOffset + slot) * 4, 4).ToArray()
                .Should().Equal(tile.X * inverseSide, tile.Y * inverseSide, tile.Z * inverseSide, tile.W * inverseSide);
        }

        for (int slot = light.FirstSlot + light.FaceCount; slot < LocalShadowMatrixData.MatrixCount; slot++)
        {
            data.AsSpan(slot * 16, 16).ToArray().Should().Equal(RowMajor(Matrix4x4.Identity));
        }
    }

    [Fact]
    public void EveryLocalLightFaceIsFiniteAndInsideItsOwnSlot()
    {
        GameObject first = new("first");
        first.AddComponent(new Light { Type = LightType.Point, Shadows = ShadowType.Hard, Range = 12f });
        GameObject second = new("second");
        second.AddComponent(new Light { Type = LightType.Spot, Shadows = ShadowType.Soft, Range = 30f });
        ShadowFrame frame = ShadowFrame.Build([first, second], Camera(), 1f);
        float[] data = new float[LocalShadowMatrixData.FloatCount];

        LocalShadowMatrixData.Pack(frame, data);

        frame.LocalLights.Should().HaveCount(2);
        frame.LocalLights[0].FirstSlot.Should().Be(0);
        frame.LocalLights[1].FirstSlot.Should().Be(6);
        data.Should().OnlyContain(value => float.IsFinite(value));
    }

    [Fact]
    public void APackedDestinationIsRejectedRatherThanPartiallyWritten()
    {
        float[] shortDestination = new float[LocalShadowMatrixData.FloatCount - 1];

        Action pack = () => LocalShadowMatrixData.Pack(ShadowFrame.None, shortDestination);

        pack.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ReceiversFetchFourTexelsInsteadOfDeclaringATwentyFourMatrixUniformArray()
    {
        string directory = ShaderDirectory();

        foreach (string shader in new[] { "scene.frag", "skin.frag" })
        {
            string code = Code(Path.Combine(directory, shader));

            code.Should().Contain("uniform sampler2D uLocalShadowMatrices;");
            code.Should().Contain("uniform sampler2D uLocalShadowMap;");
            code.Should().Contain("mat4 LocalShadowMatrix(int index)");
            code.Should().Contain("vec4 LocalShadowRect(int slot)");
            code.Should().Contain("texelFetch(uLocalShadowMatrices, ivec2(texel + 3, 0), 0)");
            code.Should().NotContain("uniform mat4 uLocalShadowMatrices[24]");
            code.Should().NotContain("uniform sampler2DArray uLocalShadowMap;");
            code.Should().NotContain("uLocalShadowInfo[4]");
        }
    }

    [Fact]
    public void TheOpenGlRendererUsesOneSharedMatrixTextureOnAFreeUnit()
    {
        string renderer = RendererUnit.OpenGl(RepositoryRoot());

        renderer.Should().Contain("LocalShadowMatrixTextureUnit = TextureUnit.Texture6");
        renderer.Should().Contain("LocalShadowMatrixData.Pack(shadows, _renderer._localShadowMatrixData)");
        renderer.Should().Contain("_renderer._localShadowMatrixTexture.Upload(_renderer._localShadowMatrixData)");
        renderer.Should().Contain("GL.Uniform1(_localShadowMatrices, OpenGLSceneRenderer.SamplerIndex(OpenGLSceneRenderer.LocalShadowMatrixTextureUnit))");
        renderer.Should().NotContain("uLocalShadowMatrices[{i}]");
    }

    [Fact]
    public void StaticAndSkinnedReceiversUseTheSameMatrixFetch()
    {
        string directory = ShaderDirectory();
        string LocalBlock(string path)
        {
            string source = File.ReadAllText(path);
            int start = source.IndexOf("mat4 LocalShadowMatrix(int index)", StringComparison.Ordinal);
            int end = source.IndexOf("float LocalShadowFactor", start, StringComparison.Ordinal);
            start.Should().BeGreaterThanOrEqualTo(0);
            end.Should().BeGreaterThan(start);
            return source[start..end];
        }

        LocalBlock(Path.Combine(directory, "scene.frag"))
            .Should().Be(LocalBlock(Path.Combine(directory, "skin.frag")));
    }

    private static string ShaderDirectory() => Path.Combine(
        RepositoryRoot(), "src", "OvercoreEditor", "EditorResources", "Shaders");

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "OvercoreEditor", "EditorResources", "Shaders")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }

    private static string Code(string path)
    {
        IEnumerable<string> lines = File.ReadAllText(path)
            .Split('\n')
            .Select(line =>
            {
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                return comment >= 0 ? line[..comment] : line;
            });

        return string.Join('\n', lines);
    }
}