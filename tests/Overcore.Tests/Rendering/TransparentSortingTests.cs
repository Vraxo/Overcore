using AwesomeAssertions;
using Overcore.Components;
using System.Numerics;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

public class TransparentSortingTests
{
    [Fact]
    public void SubmeshBoundsCenterUsesOnlyItsIndexedVertices()
    {
        Vertex[] vertices =
        [
            new(new(-1f, -1f, -1f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new(1f, 1f, 1f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new(3f, 2f, -4f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new(5f, 6f, 2f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero)
        ];
        Mesh mesh = new(vertices, [0, 1, 2, 3], [new MeshSubmesh(2, 2)]);

        mesh.GetSubmeshBoundsCenter(mesh.Submeshes[0]).Should().Be(new Vector3(4f, 4f, -1f));
    }

    [Fact]
    public void SubmeshBoundsCenterRejectsOutOfRangeIndices()
    {
        Mesh mesh = new(
            [new Vertex(Vector3.Zero, Vector3.UnitY, RgbaFloat.White, Vector2.Zero)],
            [0], [new MeshSubmesh(1, 1)]);

        Action action = () => mesh.GetSubmeshBoundsCenter(mesh.Submeshes[0]);

        action.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void BothBackendsSortTransparentSubmeshesInViewDepthAndUseStraightAlpha()
    {
        string root = RepositoryRoot();
        string veldrid = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "SceneRenderer.cs"));
        string openGl = File.ReadAllText(Path.Combine(root, "src", "Overcore", "Rendering", "OpenTK", "OpenGLSceneRenderer.cs"));

        // The depth sort still measures each submesh's centre; the SAME cached measurement now feeds the per-submesh
        // cull, so the two cannot disagree about where a section is.
        veldrid.Should().Contain("GetSubmeshBounds(submesh)");
        veldrid.Should().Contain("OrderByDescending(draw => draw.ViewDepth)");
        veldrid.Should().Contain("sourceAlphaFactor: BlendFactor.One");
        veldrid.Should().Contain("FaceCullMode.Back");
        veldrid.Should().Contain("_doubleSidedPipeline");
        openGl.Should().Contain("GetSubmeshBoundsCenter(submesh)");
        openGl.Should().Contain("OrderByDescending(item => item.ViewDepth)");
        openGl.Should().Contain("GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha");
        openGl.Should().Contain("submeshOnly: item.Submesh");
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Overcore.slnx")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("Could not find the repository root from the test binary.");
    }
}
