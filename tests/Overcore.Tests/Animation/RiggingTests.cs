using AwesomeAssertions;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Linq;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The rigging layer (docs/rigging.md): constraint components evaluated after the animation pose by a
/// <see cref="RigBuilder"/> — the two-bone solver landing limbs on targets, the aim solver landing a
/// bone's axis on a point, the chain solver converging a spine, and the builder's snapshot/restore
/// keeping a rig from leaking into a clip's baseline frame over frame.
/// </summary>
public class RiggingTests
{
    // ------------------------------------------------------------------ two-bone IK

    [Fact]
    public void TwoBoneIK_LandsTheEndBoneOnItsTarget_AndBendsTowardTheHint()
    {
        ChainRig rig = Chain();
        RigBuilder builder = rig.Root.AddComponent<RigBuilder>();
        TwoBoneIKConstraint ik = rig.Root.AddComponent<TwoBoneIKConstraint>();
        ik.RootBone = rig.Root;
        ik.MidBone = rig.Mid;
        ik.EndBone = rig.End;
        ik.Target = rig.Target;
        ik.Hint = rig.Hint;

        builder.Evaluate();

        AssertNear(rig.End.Transform.WorldPosition, rig.Target.Transform.WorldPosition, 1e-3f);

        // Bone lengths survive the solve, and the elbow bent toward the hint side of the line.
        Vector3.Distance(rig.Root.Transform.WorldPosition, rig.Mid.Transform.WorldPosition)
            .Should().BeApproximately(1f, 1e-3f);
        Vector3.Distance(rig.Mid.Transform.WorldPosition, rig.End.Transform.WorldPosition)
            .Should().BeApproximately(1f, 1e-3f);
        rig.Mid.Transform.WorldPosition.Y.Should().BeLessThan(0.4f);
    }

    [Fact]
    public void TwoBoneIK_ZeroWeight_LeavesTheAnimatedPoseAlone()
    {
        ChainRig rig = Chain();
        RigBuilder builder = rig.Root.AddComponent<RigBuilder>();
        TwoBoneIKConstraint ik = rig.Root.AddComponent<TwoBoneIKConstraint>();
        ik.RootBone = rig.Root;
        ik.MidBone = rig.Mid;
        ik.EndBone = rig.End;
        ik.Target = rig.Target;
        ik.Weight = 0f;

        builder.Evaluate();

        AssertNear(rig.End.Transform.WorldPosition, new Vector3(2f, 0f, 0f), 1e-4f);
    }

    [Fact]
    public void TwoBoneIK_PartialWeight_MovesTheEndBonePartway()
    {
        ChainRig rig = Chain();
        RigBuilder builder = rig.Root.AddComponent<RigBuilder>();
        TwoBoneIKConstraint ik = rig.Root.AddComponent<TwoBoneIKConstraint>();
        ik.RootBone = rig.Root;
        ik.MidBone = rig.Mid;
        ik.EndBone = rig.End;
        ik.Target = rig.Target;
        ik.Weight = 0.5f;

        Vector3 start = rig.End.Transform.WorldPosition;
        builder.Evaluate();

        float before = Vector3.Distance(start, rig.Target.Transform.WorldPosition);
        float after = Vector3.Distance(rig.End.Transform.WorldPosition, rig.Target.Transform.WorldPosition);
        after.Should().BeGreaterThan(0f);
        after.Should().BeLessThan(before * 0.8f);
    }

    [Fact]
    public void TwoBoneIK_Stretch_LetsTheChainReachPastItsLength()
    {
        ChainRig rig = Chain(new Vector3(3f, 0f, 0f), new Vector3(0.5f, -1f, 0f));
        RigBuilder builder = rig.Root.AddComponent<RigBuilder>();
        TwoBoneIKConstraint ik = rig.Root.AddComponent<TwoBoneIKConstraint>();
        ik.RootBone = rig.Root;
        ik.MidBone = rig.Mid;
        ik.EndBone = rig.End;
        ik.Target = rig.Target;
        ik.Hint = rig.Hint;
        ik.Stretch = 1f;

        builder.Evaluate();

        AssertNear(rig.End.Transform.WorldPosition, new Vector3(3f, 0f, 0f), 1e-3f);
        Vector3.Distance(rig.Root.Transform.WorldPosition, rig.Mid.Transform.WorldPosition)
            .Should().BeApproximately(1.5f, 1e-3f);
    }

    // ------------------------------------------------------------------ multi-aim

    [Fact]
    public void MultiAim_PointsTheAimAxisAtTheTarget_AndKeepsTheUpAxisUp()
    {
        GameObject bone = Bone("Bone", null, Vector3.Zero,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
        GameObject target = Bone("Target", null, new Vector3(0f, 0.5f, -3f));
        RigBuilder builder = bone.AddComponent<RigBuilder>();
        MultiAimConstraint aim = bone.AddComponent<MultiAimConstraint>();
        aim.DrivenBone = bone;
        aim.Target = target;

        builder.Evaluate();

        Vector3 aimDir = Vector3.Transform(new Vector3(0f, 0f, -1f), bone.Transform.WorldRotation);
        Vector3 desired = Vector3.Normalize(target.Transform.WorldPosition - bone.Transform.WorldPosition);
        AngleDegrees(aimDir, desired).Should().BeLessThan(0.01f);

        Vector3 upDir = Vector3.Transform(Vector3.UnitY, bone.Transform.WorldRotation);
        Vector3 desiredUp = Vector3.Normalize(
            Vector3.UnitY - (desired * Vector3.Dot(Vector3.UnitY, desired)));
        AngleDegrees(upDir, desiredUp).Should().BeLessThan(0.01f);
    }

    [Fact]
    public void MultiAim_PartialWeight_TakesOnlyItsShareOfTheSwing()
    {
        GameObject bone = Bone("Bone", null, Vector3.Zero,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
        GameObject target = Bone("Target", null, new Vector3(0f, 0f, -3f));
        RigBuilder builder = bone.AddComponent<RigBuilder>();
        MultiAimConstraint aim = bone.AddComponent<MultiAimConstraint>();
        aim.DrivenBone = bone;
        aim.Target = target;
        aim.Weight = 0.5f;

        builder.Evaluate();

        // Ninety degrees of yaw error, half taken: the aim axis sits at forty-five.
        Vector3 aimDir = Vector3.Transform(new Vector3(0f, 0f, -1f), bone.Transform.WorldRotation);
        Vector3 desired = Vector3.Normalize(target.Transform.WorldPosition - bone.Transform.WorldPosition);
        AngleDegrees(aimDir, desired).Should().BeApproximately(45f, 0.5f);
    }

    // ------------------------------------------------------------------ chain IK

    [Fact]
    public void ChainIK_ConvergesTheTipOntoTheTargetOverIterations()
    {
        GameObject root = Bone("Root", null, Vector3.Zero);
        GameObject mid = Bone("Mid", root.Transform, new Vector3(1f, 0f, 0f));
        GameObject tip = Bone("Tip", mid.Transform, new Vector3(1f, 0f, 0f));
        GameObject target = Bone("Target", null, new Vector3(1f, 1f, 0f));

        RigBuilder builder = root.AddComponent<RigBuilder>();
        builder.Iterations = 32;
        ChainIKConstraint chain = root.AddComponent<ChainIKConstraint>();
        chain.RootBone = root;
        chain.TipBone = tip;
        chain.Target = target;

        builder.Evaluate();

        Vector3.Distance(tip.Transform.WorldPosition, target.Transform.WorldPosition)
            .Should().BeLessThan(0.05f);
    }

    [Fact]
    public void ChainIK_ZeroStartShare_LeavesTheRootBoneToTheClip()
    {
        GameObject root = Bone("Root", null, Vector3.Zero);
        GameObject mid = Bone("Mid", root.Transform, new Vector3(1f, 0f, 0f));
        GameObject tip = Bone("Tip", mid.Transform, new Vector3(1f, 0f, 0f));
        GameObject target = Bone("Target", null, new Vector3(1f, 1f, 0f));

        RigBuilder builder = root.AddComponent<RigBuilder>();
        ChainIKConstraint chain = root.AddComponent<ChainIKConstraint>();
        chain.RootBone = root;
        chain.TipBone = tip;
        chain.Target = target;
        chain.StartWeight = 0f;

        builder.Evaluate();

        root.Transform.Rotation.Should().Be(Quaternion.Identity);
        tip.Transform.WorldPosition.Should().NotBe(new Vector3(2f, 0f, 0f));
    }

    [Fact]
    public void ChainIK_TipOutsideTheRoot_HoldsThePose()
    {
        GameObject root = Bone("Root", null, Vector3.Zero);
        GameObject stray = Bone("Stray", null, new Vector3(1f, 0f, 0f));
        GameObject target = Bone("Target", null, new Vector3(0f, 1f, 0f));

        RigBuilder builder = root.AddComponent<RigBuilder>();
        ChainIKConstraint chain = root.AddComponent<ChainIKConstraint>();
        chain.RootBone = root;
        chain.TipBone = stray;
        chain.Target = target;

        builder.Evaluate();

        stray.Transform.WorldPosition.Should().Be(new Vector3(1f, 0f, 0f));
    }

    // ------------------------------------------------------------------ builder hygiene

    [Fact]
    public void Builder_EvaluatingTwice_IsIdempotent_AndRestoreHandsThePoseBack()
    {
        ChainRig rig = Chain();
        RigBuilder builder = rig.Root.AddComponent<RigBuilder>();
        TwoBoneIKConstraint ik = rig.Root.AddComponent<TwoBoneIKConstraint>();
        ik.RootBone = rig.Root;
        ik.MidBone = rig.Mid;
        ik.EndBone = rig.End;
        ik.Target = rig.Target;
        ik.Hint = rig.Hint;

        builder.Evaluate();
        Vector3 firstEnd = rig.End.Transform.WorldPosition;
        Quaternion firstMidLocal = rig.Mid.Transform.Rotation;

        // A second evaluation of the same animated pose lands in the same place: the restore at the
        // top of Evaluate keeps the rig from aiming at its own output.
        builder.Evaluate();
        AssertNear(rig.End.Transform.WorldPosition, firstEnd, 1e-4f);
        rig.Mid.Transform.Rotation.Should().Be(firstMidLocal);

        builder.RestoreFrame();
        rig.Mid.Transform.Rotation.Should().Be(Quaternion.Identity);
        AssertNear(rig.End.Transform.WorldPosition, new Vector3(2f, 0f, 0f), 1e-4f);
    }

    [Fact]
    public void Builder_WeightsMultiply_ConstraintTimesLayerTimesBuilder()
    {
        GameObject root = Bone("Root", null, Vector3.Zero);
        GameObject bone = Bone("Bone", root.Transform, new Vector3(0f, 1f, 0f));
        GameObject target = Bone("Target", null, new Vector3(0f, 1f, -3f));

        Rig layer = root.AddComponent<Rig>();
        layer.Weight = 0f;

        RigBuilder builder = root.AddComponent<RigBuilder>();
        MultiAimConstraint aim = bone.AddComponent<MultiAimConstraint>();
        aim.DrivenBone = bone;
        aim.Target = target;

        // The zeroed layer mutes the constraint beneath it entirely.
        Quaternion before = bone.Transform.Rotation;
        builder.Evaluate();
        bone.Transform.Rotation.Should().Be(before);

        // And the builder's own zero mutes whatever the layer passes.
        layer.Weight = 1f;
        builder.Weight = 0f;
        builder.Evaluate();
        bone.Transform.Rotation.Should().Be(before);
    }

    [Fact]
    public void Builder_Order_DecidesEvaluationSequence()
    {
        // Two aims fight over one bone toward opposite targets. Order alone decides who runs last —
        // and therefore whose target the bone ends up facing at full weight in a single pass.
        GameObject bone = Bone("Bone", null, Vector3.Zero);
        GameObject ahead = Bone("Ahead", null, new Vector3(0f, 0f, -3f));
        GameObject behind = Bone("Behind", null, new Vector3(0f, 0f, 3f));

        RigBuilder builder = bone.AddComponent<RigBuilder>();
        MultiAimConstraint first = bone.AddComponent<MultiAimConstraint>();
        first.DrivenBone = bone;
        first.Target = ahead;
        first.Order = 2;
        MultiAimConstraint second = bone.AddComponent<MultiAimConstraint>();
        second.DrivenBone = bone;
        second.Target = behind;
        second.Order = 1;

        builder.Constraints.Should().BeEmpty();
        builder.RefreshConstraints();
        builder.Constraints.Should().ContainInOrder(second, first);

        builder.Evaluate();
        Vector3 aimDir = Vector3.Transform(new Vector3(0f, 0f, -1f), bone.Transform.WorldRotation);
        AngleDegrees(aimDir, Vector3.Transform(new Vector3(0f, 0f, -1f), Quaternion.Identity))
            .Should().BeLessThan(0.01f);
    }

    [Fact]
    public void Constraints_MissingReferences_HoldThePoseWithoutThrowing()
    {
        GameObject bone = Bone("Bone", null, Vector3.Zero);
        RigBuilder builder = bone.AddComponent<RigBuilder>();
        bone.AddComponent<TwoBoneIKConstraint>();
        bone.AddComponent<MultiAimConstraint>();
        bone.AddComponent<ChainIKConstraint>();

        builder.Evaluate();

        bone.Transform.Rotation.Should().Be(Quaternion.Identity);
    }

    // ------------------------------------------------------------------ scene step

    [Fact]
    public void SceneStep_RigRunsAfterTheClip_AndDoesNotLeakIntoTheNextFrame()
    {
        // The clip addresses only Hips' height; Chest is the clip's blind spot. Without the restore
        // before sampling, frame two would baseline its aim on frame one's bend and drift.
        GameObject root = new("Root");
        GameObject hips = Bone("Hips", root.Transform, Vector3.Zero);
        GameObject chest = Bone("Chest", hips.Transform, new Vector3(0f, 1f, 0f));
        GameObject target = Bone("Target", null, new Vector3(5f, 1f, 0f));

        using PhysicsSystem physics = new();
        using AudioSystem audio = new();
        Scene scene = new("Test.scene", [root, target]);
        scene.Start(physics, audio);

        AnimationClip clip = new("Height") { WrapMode = AnimationWrapMode.ClampForever };
        AnimationCurve curve = new("Hips", AnimationProperty.LocalPosition, AnimationAxis.Y);
        curve.AddKey(0f, 0f);
        curve.AddKey(1f, 0f);
        clip.AddCurve(curve);
        root.AddComponent(new AnimationPlayer { Clip = clip });

        RigBuilder builder = root.AddComponent<RigBuilder>();
        MultiAimConstraint aim = chest.AddComponent<MultiAimConstraint>();
        aim.DrivenBone = chest;
        aim.Target = target;

        scene.Update(0.1f);
        Quaternion firstFrame = chest.Transform.Rotation;
        Vector3 firstAim = Vector3.Transform(new Vector3(0f, 0f, -1f), chest.Transform.WorldRotation);
        AngleDegrees(firstAim, Vector3.UnitX).Should().BeLessThan(0.01f);

        scene.Update(0.1f);

        chest.Transform.Rotation.Should().Be(firstFrame);
    }

    // ------------------------------------------------------------------ catalog

    [Fact]
    public void Catalog_OffersTheRiggingComponents()
    {
        ComponentCatalog.BuiltIn.Select(entry => entry.DisplayName).Should().Contain(
        [
            "Rig Builder",
            "Rig",
            "Two Bone IK Constraint",
            "Multi Aim Constraint",
            "Chain IK Constraint",
        ]);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record ChainRig(GameObject Root, GameObject Mid, GameObject End, GameObject Target, GameObject Hint);

    /// <summary>A straight two-unit chain along +X, a target up-left of the end, and a hint below the line.</summary>
    private static ChainRig Chain(Vector3? targetPos = null, Vector3? hintPos = null)
    {
        GameObject root = Bone("Root", null, Vector3.Zero);
        GameObject mid = Bone("Mid", root.Transform, new Vector3(1f, 0f, 0f));
        GameObject end = Bone("End", mid.Transform, new Vector3(1f, 0f, 0f));
        GameObject target = Bone("Target", null, targetPos ?? new Vector3(1f, 1f, 0f));
        GameObject hint = Bone("Hint", null, hintPos ?? new Vector3(0.5f, -1f, 0f));
        return new ChainRig(root, mid, end, target, hint);
    }

    private static GameObject Bone(string name, Transform? parent, Vector3 localPosition, Quaternion? localRotation = null)
    {
        GameObject bone = new(name);
        if (parent is not null)
        {
            bone.Transform.Parent = parent;
        }

        bone.Transform.Position = localPosition;
        if (localRotation is { } rotation)
        {
            bone.Transform.Rotation = rotation;
        }

        return bone;
    }

    private static float AngleDegrees(Vector3 a, Vector3 b)
    {
        float dot = Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f);
        return MathF.Acos(dot) * (180f / MathF.PI);
    }

    private static void AssertNear(Vector3 actual, Vector3 expected, float precision)
    {
        actual.X.Should().BeApproximately(expected.X, precision);
        actual.Y.Should().BeApproximately(expected.Y, precision);
        actual.Z.Should().BeApproximately(expected.Z, precision);
    }
}
