using AwesomeAssertions;
using Overcore.Animation;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The 2D blend tree: directional sectors by chord (freeform) or by angle (simple), cartesian
/// barycentric weights over a Delaunay triangulation, and direct per-entry parameters. Heights are
/// read off a one-bone pose the way the 1D tests read them, with the weighted-from-entry at height
/// zero where a blend's arithmetic needs a clean baseline.
/// </summary>
public class BlendTree2DTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public BlendTree2DTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // ------------------------------------------------------------------ freeform directional

    [Fact]
    public void FreeformDirectional_AtAnEntryPosition_PlaysThatClipAlone()
    {
        BlendTree2D tree = CardinalTree(BlendTree2DType.FreeformDirectional2D);

        Sample(tree, 1f, 0f).Should().BeApproximately(0f, 1e-5f);
        Sample(tree, 0f, -1f).Should().BeApproximately(10f, 1e-5f);
    }

    [Fact]
    public void FreeformDirectional_BetweenEntries_BlendsAlongTheChord()
    {
        BlendTree2D tree = CardinalTree(BlendTree2DType.FreeformDirectional2D);

        // The diagonal direction projects to the chord's midpoint: half east (0), half north (10).
        Sample(tree, 0.7071f, 0.7071f).Should().BeApproximately(5f, 1e-3f);

        // In toward the chord from the east entry: three-eighths along it toward north.
        Sample(tree, 0.5f, 0.25f).Should().BeApproximately(3.75f, 1e-3f);
    }

    [Fact]
    public void FreeformDirectional_PastTheRing_ClampsToTheNearestEntry()
    {
        BlendTree2D tree = CardinalTree(BlendTree2DType.FreeformDirectional2D);

        Sample(tree, 4f, 0f).Should().BeApproximately(0f, 1e-5f);
        Sample(tree, 0f, 4f).Should().BeApproximately(10f, 1e-5f);
    }

    [Fact]
    public void Directional_ZeroInput_PlaysTheEntryNearestTheOrigin()
    {
        BlendTree2D tree = CardinalTree(BlendTree2DType.FreeformDirectional2D);
        tree.Add(Clip("Idle", height: 7f), 0f, 0f);

        Sample(tree, 0f, 0f).Should().BeApproximately(7f, 1e-5f);
    }

    // ------------------------------------------------------------------ simple directional

    [Fact]
    public void SimpleDirectional_BlendsByAngle_IgnoringMagnitude()
    {
        BlendTree2D tree = CardinalTree(BlendTree2DType.SimpleDirectional2D);

        // The same diagonal at ring size and far past it blends identically: angle only.
        Sample(tree, 1f, 1f).Should().BeApproximately(5f, 1e-3f);
        Sample(tree, 0.05f, 0.05f).Should().BeApproximately(5f, 1e-3f);
    }

    // ------------------------------------------------------------------ cartesian

    [Fact]
    public void FreeformCartesian_AtTheCenterEntry_PlaysItAlone()
    {
        BlendTree2D tree = SquareTree();
        tree.Add(Clip("Center", height: 10f), 0f, 0f);

        Sample(tree, 0f, 0f).Should().BeApproximately(10f, 1e-5f);
    }

    [Fact]
    public void FreeformCartesian_AtACorner_PlaysItAlone()
    {
        BlendTree2D tree = SquareTree();

        Sample(tree, -1f, -1f).Should().BeApproximately(0f, 1e-5f);
        Sample(tree, 1f, 1f).Should().BeApproximately(10f, 1e-5f);
    }

    [Fact]
    public void FreeformCartesian_OnAHullEdge_BlendsOnlyItsTwoCorners()
    {
        // The right edge's corners sit at zero; the far corners at 99. On the edge, only the edge
        // pair may contribute — any leak from the opposite side shows up as a nonzero height.
        BlendTree2D tree = new(AnimatorController.StringToHash("MoveX"),
            AnimatorController.StringToHash("MoveY"), BlendTree2DType.FreeformCartesian2D);
        tree.Add(Clip("RightTop", height: 0f), 1f, 1f);
        tree.Add(Clip("RightBottom", height: 0f), 1f, -1f);
        tree.Add(Clip("LeftTop", height: 99f), -1f, 1f);
        tree.Add(Clip("LeftBottom", height: 99f), -1f, -1f);

        Sample(tree, 1f, 0f).Should().BeApproximately(0f, 1e-5f);
    }

    [Fact]
    public void FreeformCartesian_OutsideTheHull_ClampsToTheHull()
    {
        // Right corners at 0 and 10: a point past the edge clamps onto the edge itself, landing
        // strictly between the corners rather than on the nearest one.
        BlendTree2D tree = new(AnimatorController.StringToHash("MoveX"),
            AnimatorController.StringToHash("MoveY"), BlendTree2DType.FreeformCartesian2D);
        tree.Add(Clip("RightTop", height: 10f), 1f, 1f);
        tree.Add(Clip("RightBottom", height: 0f), 1f, -1f);
        tree.Add(Clip("LeftTop", height: 0f), -1f, 1f);
        tree.Add(Clip("LeftBottom", height: 0f), -1f, -1f);

        float height = Sample(tree, 3f, 0f);
        height.Should().BeGreaterThan(0f);
        height.Should().BeLessThan(10f);
    }

    // ------------------------------------------------------------------ direct

    [Fact]
    public void Direct_BlendsEachEntryByItsOwnParameter()
    {
        AnimatorParameter a = new("A", AnimatorParameterType.Float) { FloatValue = 0.25f };
        AnimatorParameter b = new("B", AnimatorParameterType.Float) { FloatValue = 0.75f };

        BlendTree2D tree = new(0, 0, BlendTree2DType.Direct2D);
        tree.AddDirect(Clip("Low", height: 0f), a.Hash);
        tree.AddDirect(Clip("High", height: 10f), b.Hash);

        AnimationPose pose = new();
        tree.Sample(0f, pose, 1f, hash => hash == a.Hash ? a : hash == b.Hash ? b : null);

        pose.GetPosition("Bone").Y.Should().BeApproximately(7.5f, 1e-5f);
    }

    // ------------------------------------------------------------------ shape

    [Fact]
    public void Length_IsTheLongestClipInTheTree()
    {
        BlendTree2D tree = new(0, 0);
        tree.Add(Clip("Short"), 1f, 0f);
        AnimationClip longClip = Clip("Long");
        longClip.Length = 2.5f;
        tree.Add(longClip, 0f, 1f);

        tree.Length.Should().BeApproximately(2.5f, 1e-5f);
        tree.IsEmpty.Should().BeFalse();
        new BlendTree2D(0, 0).IsEmpty.Should().BeTrue();
    }

    // ------------------------------------------------------------------ asset round-trip

    [Fact]
    public void ControllerAsset_RoundTripsATwoDimensionalBlendTree()
    {
        AnimatorController controller = new();
        controller.AddParameter("MoveX", AnimatorParameterType.Float);
        controller.AddParameter("MoveY", AnimatorParameterType.Float);
        controller.AddParameter("WeightA", AnimatorParameterType.Float);
        AnimatorLayer layer = controller.AddLayer("Base");
        layer.AddState("Idle", Clip("Idle"));
        AnimatorState move = layer.AddState("Move");

        BlendTree2D tree = new(
            AnimatorController.StringToHash("MoveX"),
            AnimatorController.StringToHash("MoveY"),
            BlendTree2DType.FreeformCartesian2D);
        tree.Add(Clip("Walk"), 0f, 1f);
        tree.Add(Clip("Strafe"), 1f, 0f);
        tree.AddDirect(Clip("Extra"), AnimatorController.StringToHash("WeightA"));
        move.Motion = tree;

        string path = Path.Combine(_directory, "Locomotion2D.controller");
        AnimatorControllerAsset.Save(path, controller);
        AnimatorController loaded = AnimatorControllerAsset.Load(path);

        AnimatorState loadedMove = loaded.FindState("Move")!;
        BlendTree2D loadedTree = loadedMove.Motion.Should().BeOfType<BlendTree2D>().Subject;
        loadedTree.Type.Should().Be(BlendTree2DType.FreeformCartesian2D);
        loadedTree.ParameterXHash.Should().Be(AnimatorController.StringToHash("MoveX"));
        loadedTree.ParameterYHash.Should().Be(AnimatorController.StringToHash("MoveY"));
        loadedTree.Entries.Should().HaveCount(3);
        loadedTree.Entries[0].Clip.Name.Should().Be("Walk");
        loadedTree.Entries[0].X.Should().BeApproximately(0f, 1e-5f);
        loadedTree.Entries[0].Y.Should().BeApproximately(1f, 1e-5f);
        loadedTree.Entries[1].Clip.Name.Should().Be("Strafe");
        loadedTree.Entries[1].X.Should().BeApproximately(1f, 1e-5f);
        loadedTree.Entries[2].Clip.Name.Should().Be("Extra");
        loadedTree.Entries[2].DirectParameterHash.Should().Be(AnimatorController.StringToHash("WeightA"));
        loaded.FindState("Idle")!.Motion.Should().BeOfType<ClipMotion>();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// East=0, North=10, West=0, South=10 — heights chosen so a two-clip blend read off an empty
    /// pose lands on the weighted midpoint (the from-entry sits at the pose's zero baseline).
    /// </summary>
    private static BlendTree2D CardinalTree(BlendTree2DType type)
    {
        BlendTree2D tree = new(AnimatorController.StringToHash("MoveX"), AnimatorController.StringToHash("MoveY"), type);
        tree.Add(Clip("East", height: 0f), 1f, 0f);
        tree.Add(Clip("North", height: 10f), 0f, 1f);
        tree.Add(Clip("West", height: 0f), -1f, 0f);
        tree.Add(Clip("South", height: 10f), 0f, -1f);
        return tree;
    }

    /// <summary>A unit square whose (1,1) corner alone sits at height 10.</summary>
    private static BlendTree2D SquareTree()
    {
        BlendTree2D tree = new(AnimatorController.StringToHash("MoveX"), AnimatorController.StringToHash("MoveY"), BlendTree2DType.FreeformCartesian2D);
        tree.Add(Clip("BottomRight", height: 0f), 1f, -1f);
        tree.Add(Clip("TopRight", height: 10f), 1f, 1f);
        tree.Add(Clip("TopLeft", height: 0f), -1f, 1f);
        tree.Add(Clip("BottomLeft", height: 0f), -1f, -1f);
        return tree;
    }

    /// <summary>Samples the tree at an (X, Y) input and reads the one height channel back.</summary>
    private static float Sample(BlendTree2D tree, float x, float y)
    {
        AnimatorParameter px = new("MoveX", AnimatorParameterType.Float) { FloatValue = x };
        AnimatorParameter py = new("MoveY", AnimatorParameterType.Float) { FloatValue = y };

        AnimationPose pose = new();
        tree.Sample(0f, pose, 1f, hash => hash == px.Hash ? px : hash == py.Hash ? py : null);
        return pose.GetPosition("Bone").Y;
    }

    /// <summary>A one-bone clip whose height is constant, so a blend is a number to read off.</summary>
    private static AnimationClip Clip(string name, float height = 0f)
    {
        AnimationCurve curve = new("Bone", AnimationProperty.LocalPosition, AnimationAxis.Y);
        curve.AddKey(0f, height);
        curve.AddKey(1f, height);

        AnimationClip clip = new(name) { Length = 1f, WrapMode = AnimationWrapMode.Loop };
        clip.AddCurve(curve);
        return clip;
    }
}
