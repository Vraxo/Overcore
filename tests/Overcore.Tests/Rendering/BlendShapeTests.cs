using AwesomeAssertions;
using Overcore.Components;
using System.Numerics;
using Veldrid;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// Morph-target deformation (<c>docs/animation.md</c> §3.5): the weighted-delta math every backend draws through,
/// and the blend-shape weights a <see cref="SkinnedMesh"/> carries — pinned here without a graphics context.
/// </summary>
public class BlendShapeTests
{
    private static Mesh TriangleWithSmile(out MorphTarget smile)
    {
        smile = new MorphTarget("Smile",
        [
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 2f),
        ]);

        Mesh mesh = new(
        [
            new Vertex(Vector3.Zero, Vector3.UnitY, new RgbaFloat(1f, 1f, 1f, 1f), Vector2.Zero),
            new Vertex(Vector3.UnitX, Vector3.UnitY, new RgbaFloat(1f, 1f, 1f, 1f), Vector2.Zero),
            new Vertex(Vector3.UnitY, Vector3.UnitY, new RgbaFloat(1f, 1f, 1f, 1f), Vector2.Zero),
        ],
        [0u, 1u, 2u]);

        mesh.AddMorphTarget(smile);
        return mesh;
    }

    [Fact]
    public void MorphPosition_ScalesTheDeltaByTheFraction()
    {
        Mesh mesh = TriangleWithSmile(out MorphTarget smile);

        Vector3 morphed = BlendShapes.MorphPosition(Vector3.Zero, mesh.MorphTargets, [0.5f], 0);

        morphed.Should().Be(new Vector3(0f, 0f, 0.5f), "a half weight is half the delta — weights are 0..1 fractions");
        BlendShapes.MorphPosition(Vector3.Zero, mesh.MorphTargets, [1f], 2).Should().Be(new Vector3(0f, 0f, 2f));
        BlendShapes.MorphPosition(new Vector3(3f, 4f, 5f), mesh.MorphTargets, [0f], 0)
            .Should().Be(new Vector3(3f, 4f, 5f), "a zero weight leaves the base vertex alone");
        smile.Name.Should().Be("Smile");
    }

    [Fact]
    public void MorphPosition_SumsTargets_AndIgnoresWhatTheListsDoNotHold()
    {
        MorphTarget a = new("A", [new Vector3(1f, 0f, 0f)]);
        MorphTarget b = new("B", [new Vector3(0f, 2f, 0f)]);
        MorphTarget late = new("Late", [Vector3.Zero, Vector3.Zero, new Vector3(0f, 0f, 3f)]);

        BlendShapes.MorphPosition(Vector3.Zero, [a, b], [0.5f, 0.25f], 0)
            .Should().Be(new Vector3(0.5f, 0.5f, 0f), "every target contributes its weighted delta");

        BlendShapes.MorphPosition(Vector3.Zero, [a, late], [1f, 1f], 0)
            .Should().Be(new Vector3(1f, 0f, 0f), "a target with no delta for this vertex contributes nothing");

        BlendShapes.MorphPosition(new Vector3(9f, 9f, 9f), [a], [1f, 1f], 0)
            .Should().Be(new Vector3(10f, 9f, 9f), "a weight beyond the targets is ignored");

        BlendShapes.MorphPosition(Vector3.Zero, [], [], 0).Should().Be(Vector3.Zero);
    }

    [Fact]
    public void MorphPosition_HonorsWeightsExactlyAsWritten()
    {
        MorphTarget a = new("A", [new Vector3(1f, 0f, 0f)]);

        BlendShapes.MorphPosition(Vector3.Zero, [a], [-0.5f], 0).Should().Be(new Vector3(-0.5f, 0f, 0f));
        BlendShapes.MorphPosition(Vector3.Zero, [a], [1.5f], 0).Should().Be(new Vector3(1.5f, 0f, 0f));
    }

    [Fact]
    public void Apply_WritesEveryVertex_AndRefusesATooSmallDestination()
    {
        Mesh mesh = TriangleWithSmile(out _);
        Vector3[] basePositions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        Vector3[] destination = new Vector3[3];

        BlendShapes.Apply(basePositions, mesh.MorphTargets, [1f], destination);

        destination[0].Should().Be(new Vector3(0f, 0f, 1f));
        destination[1].Should().Be(new Vector3(1f, 0f, 1f));
        destination[2].Should().Be(new Vector3(0f, 1f, 2f));

        Action tooSmall = () => BlendShapes.Apply(basePositions, mesh.MorphTargets, [1f], new Vector3[2]);
        tooSmall.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SkinnedMeshWeights_GrowOnDemand_AndVersionBumpsOnlyOnChange()
    {
        SkinnedMesh skinned = new();

        skinned.BlendShapeCount.Should().Be(0);
        skinned.GetBlendShapeWeight(0).Should().Be(0f, "an unset weight is zero");

        int version = skinned.BlendShapeVersion;
        skinned.SetBlendShapeWeight(1, 0.25f);

        skinned.BlendShapeCount.Should().Be(2, "setting past the end grows the list with zeros");
        skinned.GetBlendShapeWeight(0).Should().Be(0f);
        skinned.GetBlendShapeWeight(1).Should().Be(0.25f);
        skinned.BlendShapeVersion.Should().BeGreaterThan(version, "a weight change is what a renderer watches");

        int after = skinned.BlendShapeVersion;
        skinned.SetBlendShapeWeight(1, 0.25f);
        skinned.BlendShapeVersion.Should().Be(after, "setting the same value again changes nothing");

        Action negative = () => skinned.SetBlendShapeWeight(-1, 1f);
        negative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void MeshCarriesMorphTargets_InWeightOrder()
    {
        Mesh mesh = TriangleWithSmile(out MorphTarget smile);

        mesh.MorphTargets.Should().HaveCount(1);
        mesh.MorphTargets[0].Should().BeSameAs(smile);
        mesh.AddMorphTarget(new MorphTarget("Frown", [Vector3.Zero, Vector3.Zero, Vector3.Zero]));
        mesh.MorphTargets[1].Name.Should().Be("Frown", "appended targets take the next weight index");
    }
}
