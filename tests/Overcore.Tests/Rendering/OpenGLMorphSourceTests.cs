using AwesomeAssertions;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The OpenGL backend's blend-shape contract, pinned against the source the way VeldridPbrSourceTests pins its
/// draw path. Morph targets are the one CPU deformation: the buffer must carry the morphed bind pose, guarded by
/// <c>BlendShapeVersion</c> so unchanged weights cost nothing, restored to the bind pose when the morphs go away —
/// and a morph-only mesh (a <c>SkinnedMesh</c> with no skeleton) must actually be drawn and cast its shadow,
/// rather than fall between the static and skinned passes.
/// </summary>
public class OpenGLMorphSourceTests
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

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    [Fact]
    public void TheVertexBufferCarriesTheMorphedBindPose_AndReturnsItWhenUnbound()
    {
        string geometry = Read("src", "Overcore", "Rendering", "OpenTK", "OpenGLMeshRendererData.cs");

        geometry.Should().Contain("BlendShapes.MorphPosition(source.Position, _mesh.MorphTargets");
        geometry.Should().Contain("GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero,");
        geometry.Should().Contain("Upload(_drawnVertices)");
        geometry.Should().Contain("Upload(_sourceVertices)");
        geometry.Should().Contain("morphVersion == _lastMorphVersion");
        geometry.Should().Contain("skinnedMesh?.BlendShapeVersion ?? int.MinValue");
    }

    [Fact]
    public void BothPassesFeedTheMorphsAndThePassSplitRoutesOnlySkeletonsAway()
    {
        // The scene pass, its transparent branch and the shadow pass all run the morph upload before drawing, and
        // the static passes skip only meshes that HAVE a skeleton — a morph-only mesh draws and casts shadows.
        string scene = RendererUnit.OpenGl(RepositoryRoot());
        scene.Should().Contain("data.UpdateBlendShapes(go.GetComponent<SkinnedMesh>())");
        scene.Should().Contain("data.UpdateBlendShapes(skinned);");
        scene.Should().Contain("skinnedData.UpdateBlendShapes(morphSource);");
        scene.Should().Contain("data.UpdateBlendShapes(morphSource);");
        // The static/skinned split itself now lives in the render-list builder both backends share.
        string renderList = Read("src", "Overcore", "Rendering", "Pipeline", "RenderList.cs");
        renderList.Should().Contain("go.GetComponent<SkinnedMesh>()?.Skeleton is not null");

        string shadow = Read("src", "Overcore", "Rendering", "OpenTK", "OpenGLShadowRenderer.cs");
        shadow.Should().Contain("data.UpdateBlendShapes(gameObject.GetComponent<SkinnedMesh>())");
        shadow.Should().Contain("data.UpdateBlendShapes(skinned);");
        shadow.Should().Contain("gameObject.GetComponent<SkinnedMesh>()?.Skeleton is not null");
    }
}
