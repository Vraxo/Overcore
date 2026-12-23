using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Pipeline;
using System.Numerics;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The render list (increment 1 of docs/render-pipeline.md): which opaque static submeshes a frame submits,
/// how they group, sort and instance, and which instances stay individual. Everything here is arithmetic over
/// the scene — transforms, bounds, material identity — so it is asserted exactly. The GPU draw an instanced
/// run issues is the part no test here proves, the same boundary docs/culling.md §7 draws.
/// </summary>
public class RenderListTests
{
    private static Material White(string textureName = "White") => new(null, textureName);

    private static MeshRenderer Renderer(GameObject gameObject, Mesh mesh, Material material)
    {
        var renderer = new MeshRenderer { Mesh = mesh, MeshName = string.Empty, Material = material };
        gameObject.AddComponent(renderer);
        return renderer;
    }

    private static GameObject CubeAt(string name, Vector3 position, Mesh mesh, Material material, out MeshRenderer renderer)
    {
        var gameObject = new GameObject(name);
        gameObject.Transform.Position = position;
        renderer = Renderer(gameObject, mesh, material);
        return gameObject;
    }

    private static Camera CameraAt(Vector3 position)
    {
        var gameObject = new GameObject("Eye");
        gameObject.Transform.Position = position;
        return gameObject.AddComponent(new Camera());
    }

    // ---------------------------------------------------------------- grouping

    [Fact]
    public void RepeatedDrawsOfOneMeshAndMaterialFormOneInstancedRun()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        GameObject a = CubeAt("A", new Vector3(-2f, 0f, -5f), cube, material, out _);
        GameObject b = CubeAt("B", new Vector3(0f, 0f, -5f), cube, material, out _);
        GameObject c = CubeAt("C", new Vector3(2f, 0f, -5f), cube, material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b, c], ViewCuller.Everything);

        list.Runs.Should().HaveCount(1);
        RenderRun run = list.Runs[0];
        run.Mesh.Should().BeSameAs(cube);
        run.Material.Should().BeSameAs(material);
        run.Instances.Should().HaveCount(3);
        run.IsInstanced.Should().BeTrue();
        list.TotalInstances.Should().Be(3);
        list.InstancedRunCount.Should().Be(1);
        list.IndividualInstanceCount.Should().Be(0);
        list.DrawCallCount.Should().Be(1, "three crates, one merged draw — the increment's gate");
        list.DrawCallsSaved.Should().Be(2);
    }

    [Fact]
    public void AStandaloneDrawStaysAnIndividualRun()
    {
        GameObject a = CubeAt("A", Vector3.Zero, Mesh.CreateCube(), White(), out _);

        RenderList list = RenderList.BuildOpaqueStatic([a], ViewCuller.Everything);

        list.Runs.Should().HaveCount(1);
        list.Runs[0].IsInstanced.Should().BeFalse();
        list.IndividualInstanceCount.Should().Be(1);
        list.DrawCallsSaved.Should().Be(0);
    }

    [Fact]
    public void DifferentMaterialsSplitRunsEvenOnOneMesh()
    {
        Mesh cube = Mesh.CreateCube();
        Material first = White();
        Material second = White();
        GameObject a = CubeAt("A", Vector3.Zero, cube, first, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, second, out _);
        GameObject c = CubeAt("C", new Vector3(4f, 0f, 0f), cube, first, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b, c], ViewCuller.Everything);

        // Equal-valued but distinct materials split: sharing an instanced draw is the author sharing the object.
        list.Runs.Should().HaveCount(2);
        list.Runs[0].Material.Should().BeSameAs(first);
        list.Runs[0].Instances.Should().HaveCount(2);
        list.Runs[1].Material.Should().BeSameAs(second);
        list.Runs[1].Instances.Should().HaveCount(1);
    }

    [Fact]
    public void DifferentMeshesSplitRunsEvenUnderOneMaterial()
    {
        Material material = White();
        GameObject a = CubeAt("A", Vector3.Zero, Mesh.CreateCube(), material, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), Mesh.CreateSphere(0.5f), material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().HaveCount(2);
    }

    [Fact]
    public void ReceiveShadowsIsPartOfTheKey()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        GameObject a = CubeAt("A", Vector3.Zero, cube, material, out MeshRenderer ra);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, material, out MeshRenderer rb);
        ra.ReceiveShadows = true;
        rb.ReceiveShadows = false;

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().HaveCount(2, "one draw cannot carry two receive-shadow uniforms");
        list.Runs[0].ReceiveShadows.Should().BeTrue();
        list.Runs[1].ReceiveShadows.Should().BeFalse();
    }

    [Fact]
    public void InstancesSortFrontToBackWithinARun()
    {
        Camera camera = CameraAt(Vector3.Zero);
        ViewCuller culler = ViewCuller.FromCamera(camera, 1f);
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        // Authored far-first on purpose: the list, not the scene order, decides submission order.
        GameObject far = CubeAt("Far", new Vector3(0f, 0f, -10f), cube, material, out _);
        GameObject near = CubeAt("Near", new Vector3(0f, 0f, -3f), cube, material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([far, near], culler);

        list.Runs.Should().HaveCount(1);
        list.Runs[0].Instances.Select(instance => instance.GameObject.Name)
            .Should().Equal("Near", "Far");
        list.Runs[0].Instances[0].ViewDepth.Should().BeLessThan(list.Runs[0].Instances[1].ViewDepth);
    }

    // ---------------------------------------------------------------- exclusions

    [Fact]
    public void BlendedSubmeshesAreNotInTheOpaqueList()
    {
        Material material = White();
        material.AlphaMode = MaterialAlphaMode.Blend;
        GameObject a = CubeAt("A", Vector3.Zero, Mesh.CreateCube(), material, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), Mesh.CreateCube(), material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().BeEmpty("transparent keeps its own back-to-front walk");
        list.TotalInstances.Should().Be(0);
    }

    [Fact]
    public void CutoutCountsAsOpaque()
    {
        Material material = White();
        material.AlphaMode = MaterialAlphaMode.Mask;
        Mesh cube = Mesh.CreateCube();
        GameObject a = CubeAt("A", Vector3.Zero, cube, material, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().HaveCount(1);
        list.Runs[0].IsInstanced.Should().BeTrue();
    }

    [Fact]
    public void ShadowsOnlyDisabledAndSkyboxObjectsAreExcluded()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        GameObject shadowsOnly = CubeAt("Shadow", Vector3.Zero, cube, material, out MeshRenderer rs);
        rs.CastShadows = ShadowCastingMode.ShadowsOnly;
        GameObject disabled = CubeAt("Off", new Vector3(2f, 0f, 0f), cube, material, out MeshRenderer rd);
        rd.Enabled = false;
        var sky = new GameObject("Sky");
        sky.AddComponent(new Skybox(null!, string.Empty));
        Renderer(sky, cube, material);

        RenderList list = RenderList.BuildOpaqueStatic([shadowsOnly, disabled, sky], ViewCuller.Everything);

        list.Runs.Should().BeEmpty();
    }

    [Fact]
    public void ACulledObjectSubmitsNothingAndASubmeshOutsideTheViewIsDroppedAlone()
    {
        Camera camera = CameraAt(Vector3.Zero);
        ViewCuller culler = ViewCuller.FromCamera(camera, 1f);
        Material material = White();

        // Behind the eye: the whole-mesh test drops it before any submesh is measured.
        GameObject behind = CubeAt("Behind", new Vector3(0f, 0f, 10f), Mesh.CreateCube(), material, out _);

        // One mesh, two triangles: the left one inside the frustum, the right one far outside it. The whole mesh
        // straddles the view and draws; only its visible submesh's range joins the list.
        Vertex[] vertices =
        [
            new(new Vector3(-0.5f, -0.5f, -5f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new Vector3(0.5f, -0.5f, -5f), Vector3.UnitY, RgbaFloat.White, Vector2.One),
            new(new Vector3(0f, 0.5f, -5f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new Vector3(99f, -0.5f, -5f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero),
            new(new Vector3(101f, -0.5f, -5f), Vector3.UnitY, RgbaFloat.White, Vector2.One),
            new(new Vector3(100f, 0.5f, -5f), Vector3.UnitY, RgbaFloat.White, Vector2.Zero)
        ];
        var splitMesh = new Mesh(vertices, [0u, 1u, 2u, 3u, 4u, 5u],
            [new MeshSubmesh(0, 3, 0), new MeshSubmesh(3, 3, 0)]);
        var split = new GameObject("Split");
        Renderer(split, splitMesh, material);

        RenderList list = RenderList.BuildOpaqueStatic([behind, split], culler);

        list.Runs.Should().HaveCount(1);
        list.Runs[0].Submesh.IndexStart.Should().Be(0, "only the in-view triangle submits");
        list.Runs[0].First.GameObject.Should().BeSameAs(split);
    }

    // ---------------------------------------------------------------- instancing eligibility

    [Fact]
    public void CustomShaderMaterialsStayIndividual()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        material.ShaderName = "Shaders/glow.glsl";
        GameObject a = CubeAt("A", Vector3.Zero, cube, material, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().HaveCount(2, "a custom vertex stage cannot be instanced yet");
        list.InstancedRunCount.Should().Be(0);
    }

    [Fact]
    public void LightmappedRenderersStayIndividual()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        GameObject a = CubeAt("A", Vector3.Zero, cube, material, out MeshRenderer ra);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, material, out MeshRenderer rb);
        ra.LightmapTextureName = "Assets/Lightmaps/a.png";
        rb.LightmapTextureName = "Assets/Lightmaps/a.png";

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().HaveCount(2);
        list.InstancedRunCount.Should().Be(0);
    }

    [Fact]
    public void MaterialInstancingOptOutStaysIndividual()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        material.EnableInstancing = false;
        GameObject a = CubeAt("A", Vector3.Zero, cube, material, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, material, out _);

        RenderList list = RenderList.BuildOpaqueStatic([a, b], ViewCuller.Everything);

        list.Runs.Should().HaveCount(2);
        list.InstancedRunCount.Should().Be(0);
    }

    [Fact]
    public void AReflectionProbeInTheSceneDisablesInstancingForTheFrame()
    {
        Mesh cube = Mesh.CreateCube();
        Material material = White();
        GameObject a = CubeAt("A", Vector3.Zero, cube, material, out _);
        GameObject b = CubeAt("B", new Vector3(2f, 0f, 0f), cube, material, out _);
        var probeObject = new GameObject("Probe");
        probeObject.AddComponent(new ReflectionProbe { Cubemap = "sky" });

        RenderList list = RenderList.BuildOpaqueStatic([a, b, probeObject], ViewCuller.Everything);

        // Probe blending resolves per submesh centre; one instanced draw cannot vary it per instance yet, so
        // the draws survive — unmerged.
        list.TotalInstances.Should().Be(2);
        list.InstancedRunCount.Should().Be(0);
        list.Runs.Should().HaveCount(2);
    }

    // ---------------------------------------------------------------- instance packing

    [Fact]
    public void InstanceDataPacksTheMatrixAsShaderColumns()
    {
        // A translation negated on Z plus a uniform scale: the columns the shader builds mat4(...) from are the
        // rows of the row-vector matrix the engine holds, which is what makes the instanced and uniform paths agree.
        Matrix4x4 model = Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(10f, 20f, -5f);

        InstanceData data = InstanceData.FromMatrix(model);

        data.Column0.Should().Be(new Vector4(model.M11, model.M12, model.M13, model.M14));
        data.Column1.Should().Be(new Vector4(model.M21, model.M22, model.M23, model.M24));
        data.Column2.Should().Be(new Vector4(model.M31, model.M32, model.M33, model.M34));
        data.Column3.Should().Be(new Vector4(model.M41, model.M42, model.M43, model.M44));
        data.Tint.Should().Be(Vector4.One);
        InstanceData.SizeInBytes.Should().Be(80);

        // And the packed columns really do move a vertex where the matrix does: a column-major mat4 times the
        // point (the shader's arithmetic) equals the row-vector transform the engine drew with before.
        var point = new Vector4(1f, 1f, 1f, 1f);
        Vector3 expected = Vector3.Transform(new Vector3(1f, 1f, 1f), model);
        var columnMajor = new Vector4(
            data.Column0.X * point.X + data.Column1.X * point.Y + data.Column2.X * point.Z + data.Column3.X * point.W,
            data.Column0.Y * point.X + data.Column1.Y * point.Y + data.Column2.Y * point.Z + data.Column3.Y * point.W,
            data.Column0.Z * point.X + data.Column1.Z * point.Y + data.Column2.Z * point.Z + data.Column3.Z * point.W,
            data.Column0.W * point.X + data.Column1.W * point.Y + data.Column2.W * point.Z + data.Column3.W * point.W);
        columnMajor.X.Should().BeApproximately(expected.X, 1e-5f);
        columnMajor.Y.Should().BeApproximately(expected.Y, 1e-5f);
        columnMajor.Z.Should().BeApproximately(expected.Z, 1e-5f);
    }
}
