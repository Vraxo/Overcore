using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Increment 6 of docs/render-pipeline.md (§4.6): the RenderTexture asset extra cameras render into, the
/// Camera.TargetTexture link, script-submitted instances (Graphics.DrawMeshInstanced — the §4.2 buffer
/// filled by hand) and their grouping into ScriptRuns. GPU draws are the boundary no test here proves, the
/// same line RenderListTests draws; what is pinned is the asset contract, the submission-queue semantics
/// and the list arithmetic.
/// </summary>
public class RenderTextureTests
{
    public RenderTextureTests() => Graphics.ClearPending();

    private static Material Opaque(string name = "White") => new(null, name);

    private static Material Transparent(string name = "Glass")
        => new(null, name) { AlphaMode = MaterialAlphaMode.Blend };

    private static Matrix4x4 At(float x) => Matrix4x4.CreateTranslation(x, 0f, 0f);

    // ------------------------------------------------------------ the asset

    [Fact]
    public void ANewRenderTextureIsCompositeShaped()
    {
        var texture = new RenderTexture();

        texture.Width.Should().Be(256);
        texture.Height.Should().Be(256);
        texture.ColorFormat.Should().Be(TargetColorFormat.Rgba8);
        texture.DepthFormat.Should().Be(TargetDepthFormat.Depth24Stencil8);
        texture.MsaaSamples.Should().Be(1);
        texture.IsCreated.Should().BeFalse();
        texture.Descriptor.Should().Be(new RenderTargetDescriptor(
            256, 256, 1, TargetColorFormat.Rgba8, TargetDepthFormat.Depth24Stencil8, 1));
    }

    [Fact]
    public void RenderTextureSizesAndSamplesClampToSaneRanges()
    {
        var texture = new RenderTexture { Width = 0, Height = -5, MsaaSamples = 0 };

        texture.Width.Should().Be(1);
        texture.Height.Should().Be(1);
        texture.MsaaSamples.Should().Be(1);

        texture.MsaaSamples = 64;
        texture.MsaaSamples.Should().Be(8);

        texture.MsaaSamples = 4;
        texture.MsaaSamples.Should().Be(4);
    }

    [Fact]
    public void NoneColourIsCoercedToRgba8()
    {
        var texture = new RenderTexture { ColorFormat = TargetColorFormat.None };

        texture.ColorFormat.Should().Be(TargetColorFormat.Rgba8);
    }

    [Fact]
    public void BackendHandleThrowsUntilARendererPublishesOne()
    {
        var texture = new RenderTexture();
        Action getHandle = () => _ = texture.GetBackendHandle();

        getHandle.Should().ThrowExactly<InvalidOperationException>();

        texture.SetBackendHandle(12345);
        texture.IsCreated.Should().BeTrue();
        texture.GetBackendHandle().Should().Be(12345);
    }

    [Fact]
    public void TheAssetIsInTheScriptableObjectCatalog()
    {
        ScriptableObjectCatalog.BuiltIn.Should().Contain(entry => entry.AssetType == typeof(RenderTexture));
    }

    // ------------------------------------------------------------ the camera link

    [Fact]
    public void CameraTargetTextureDefaultsToNullAndRoundTrips()
    {
        var camera = new Camera();
        var texture = new RenderTexture();

        camera.TargetTexture.Should().BeNull();

        camera.TargetTexture = texture;
        camera.TargetTexture.Should().BeSameAs(texture);

        camera.TargetTexture = null;
        camera.TargetTexture.Should().BeNull();
    }

    // ------------------------------------------------------------ script submission

    [Fact]
    public void DrawMeshInstancedQueuesInstancesTintedWhiteByDefault()
    {
        Mesh mesh = Mesh.CreateCube();
        Material material = Opaque();
        Matrix4x4 first = At(-2f), second = At(3f);

        Graphics.DrawMeshInstanced(mesh, material, [first, second]);

        Graphics.PendingInstances.Should().HaveCount(2);
        Graphics.PendingInstances[0].Mesh.Should().BeSameAs(mesh);
        Graphics.PendingInstances[0].Material.Should().BeSameAs(material);
        Graphics.PendingInstances[0].Model.Should().Be(first);
        Graphics.PendingInstances[0].Tint.Should().Be(Vector4.One);
        Graphics.PendingInstances[1].Model.Should().Be(second);
    }

    [Fact]
    public void DrawMeshInstancedAppliesPerInstanceTints()
    {
        Mesh mesh = Mesh.CreateCube();
        Material material = Opaque();
        var red = new Vector4(1f, 0f, 0f, 1f);
        var blue = new Vector4(0f, 0f, 1f, 1f);

        Graphics.DrawMeshInstanced(mesh, material, [At(0f), At(1f)], [red, blue]);

        Graphics.PendingInstances[0].Tint.Should().Be(red);
        Graphics.PendingInstances[1].Tint.Should().Be(blue);
    }

    [Fact]
    public void AMismatchedTintSpanThrowsAndQueuesNothing()
    {
        Action draw = () => Graphics.DrawMeshInstanced(Mesh.CreateCube(), Opaque(), [At(0f), At(1f)], [Vector4.One]);

        draw.Should().ThrowExactly<ArgumentException>();
        Graphics.PendingInstances.Should().BeEmpty();
    }

    [Fact]
    public void NullMeshOrMaterialThrows()
    {
        Mesh mesh = Mesh.CreateCube();
        Material material = Opaque();
        Action nullMesh = () => Graphics.DrawMeshInstanced(null!, material, [At(0f)]);
        Action nullMaterial = () => Graphics.DrawMeshInstanced(mesh, null!, [At(0f)]);

        nullMesh.Should().ThrowExactly<ArgumentNullException>();
        nullMaterial.Should().ThrowExactly<ArgumentNullException>();
        Graphics.PendingInstances.Should().BeEmpty();
    }

    [Fact]
    public void ABlendMaterialSubmitsNothing()
    {
        Graphics.DrawMeshInstanced(Mesh.CreateCube(), Transparent(), [At(0f), At(1f)]);

        Graphics.PendingInstances.Should().BeEmpty();
    }

    [Fact]
    public void ClearPendingEmptiesTheQueue()
    {
        Graphics.DrawMeshInstanced(Mesh.CreateCube(), Opaque(), [At(0f)]);
        Graphics.ClearPending();

        Graphics.PendingInstances.Should().BeEmpty();
    }

    // ------------------------------------------------------------ script runs in the list

    [Fact]
    public void ScriptInstancesGroupByMeshAndMaterialInFirstSeenOrder()
    {
        Mesh cube = Mesh.CreateCube();
        Mesh otherMesh = Mesh.CreateCube();
        Material a = Opaque("A");
        Material b = Opaque("B");
        ScriptInstance[] instances =
        [
            new(cube, b, At(0f), Vector4.One),
            new(cube, a, At(1f), Vector4.One),
            new(cube, b, At(2f), Vector4.One),
            new(otherMesh, a, At(3f), Vector4.One),
        ];

        RenderList list = RenderList.BuildOpaqueStatic([], ViewCuller.Everything, instances);

        list.ScriptRuns.Should().HaveCount(3);
        // First-seen order: (cube, b) was submitted first, so its run leads.
        list.ScriptRuns[0].Mesh.Should().BeSameAs(cube);
        list.ScriptRuns[0].Material.Should().BeSameAs(b);
        list.ScriptRuns[0].Instances.Should().HaveCount(2);
        list.ScriptRuns[0].Instances[0].Model.Should().Be(At(0f));
        list.ScriptRuns[0].Instances[1].Model.Should().Be(At(2f));
        list.ScriptRuns[1].Mesh.Should().BeSameAs(cube);
        list.ScriptRuns[1].Material.Should().BeSameAs(a);
        list.ScriptRuns[2].Mesh.Should().BeSameAs(otherMesh);
        list.ScriptRuns[2].Material.Should().BeSameAs(a);

        list.Runs.Should().BeEmpty();
        list.DrawCallCount.Should().Be(3);
        list.TotalInstances.Should().Be(4);
        list.InstancedRunCount.Should().Be(3);
        list.IndividualInstanceCount.Should().Be(0);
        list.DrawCallsSaved.Should().Be(1);
    }

    [Fact]
    public void InstancesWithoutMeshMaterialOrSubmeshesSubmitNoRun()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = Opaque();
        var emptyMesh = new Mesh([], []);
        ScriptInstance[] instances =
        [
            new(null!, material, At(0f), Vector4.One),
            new(cube, null!, At(1f), Vector4.One),
            new(emptyMesh, material, At(2f), Vector4.One),
        ];

        RenderList list = RenderList.BuildOpaqueStatic([], ViewCuller.Everything, instances);

        list.ScriptRuns.Should().BeEmpty();
        list.DrawCallCount.Should().Be(0);
        list.TotalInstances.Should().Be(0);
    }

    [Fact]
    public void NoScriptInstancesMeansNoScriptRuns()
    {
        RenderList list = RenderList.BuildOpaqueStatic([], ViewCuller.Everything);

        list.ScriptRuns.Should().BeEmpty();
        list.DrawCallCount.Should().Be(0);
    }
}
