using AwesomeAssertions;
using Overcore.Animation;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The trait tables are the pivot muscle space turns on: muscle index 21 must mean
/// <c>Left Upper Leg Front-Back</c> on every rig in the world. Every table is pinned here — counts, orderings,
/// spellings, the muscle tiling, the parent chain and the default ranges — so a reordering or a renamed muscle is
/// a test failure rather than a character that quietly aims its knee at the camera.
/// </summary>
public class HumanTraitTests
{
    [Fact]
    public void Counts_AreFiftyFive_AndTheEnumMatchesThem()
    {
        HumanTrait.BoneCount.Should().Be(55);
        HumanTrait.MuscleCount.Should().Be(55);
        ((int)HumanBodyBones.LastBone).Should().Be(HumanTrait.BoneCount);

        for (int i = 0; i < HumanTrait.BoneCount; i++)
        {
            Enum.IsDefined((HumanBodyBones)i).Should().BeTrue($"bone {i} must be a defined humanoid bone");
        }
    }

    [Fact]
    public void GetBoneName_KnowsEveryBone_IncludingTheSpacedFingerNames()
    {
        HumanTrait.GetBoneName(HumanBodyBones.Hips).Should().Be("Hips");
        HumanTrait.GetBoneName(HumanBodyBones.LeftUpperLeg).Should().Be("LeftUpperLeg");
        HumanTrait.GetBoneName(HumanBodyBones.UpperChest).Should().Be("UpperChest");

        // Mecanim's finger bone names have spaces. The quirk is kept verbatim for importer interop.
        HumanTrait.GetBoneName(HumanBodyBones.LeftThumbProximal).Should().Be("Left Thumb Proximal");
        HumanTrait.GetBoneName(HumanBodyBones.LeftIndexIntermediate).Should().Be("Left Index Intermediate");
        HumanTrait.GetBoneName(HumanBodyBones.RightLittleDistal).Should().Be("Right Little Distal");
    }

    [Fact]
    public void GetBoneName_Throws_ForLastBoneAndForUndefinedValues()
    {
        Action lastBone = () => HumanTrait.GetBoneName(HumanBodyBones.LastBone);
        lastBone.Should().Throw<ArgumentOutOfRangeException>();

        Action undefined = () => HumanTrait.GetBoneName((HumanBodyBones)57);
        undefined.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void TryGetBone_ResolvesBothSpellings_AndNothingElse()
    {
        HumanTrait.TryGetBone("LeftThumbProximal", out HumanBodyBones enumSpelling).Should().BeTrue();
        enumSpelling.Should().Be(HumanBodyBones.LeftThumbProximal);

        HumanTrait.TryGetBone("Left Thumb Proximal", out HumanBodyBones unitySpelling).Should().BeTrue();
        unitySpelling.Should().Be(HumanBodyBones.LeftThumbProximal);

        HumanTrait.TryGetBone("Hips", out HumanBodyBones hips).Should().BeTrue();
        hips.Should().Be(HumanBodyBones.Hips);

        // A name is an identity, not a guess: comparison is exact and ordinal.
        HumanTrait.TryGetBone("leftthumbproximal", out _).Should().BeFalse();
        HumanTrait.TryGetBone("Nose", out _).Should().BeFalse();
        HumanTrait.TryGetBone(null, out _).Should().BeFalse();
    }

    [Fact]
    public void BoneNames_AndMuscleNames_AreEachUnique()
    {
        HashSet<string> boneNames = new(StringComparer.Ordinal);
        HashSet<string> muscleNames = new(StringComparer.Ordinal);

        for (int i = 0; i < HumanTrait.BoneCount; i++)
        {
            boneNames.Add(HumanTrait.GetBoneName((HumanBodyBones)i)).Should().BeTrue($"bone name {i} must be unique");
        }

        for (int m = 0; m < HumanTrait.MuscleCount; m++)
        {
            muscleNames.Add(HumanTrait.GetMuscleName(m)).Should().BeTrue($"muscle name {m} must be unique");
        }
    }

    [Fact]
    public void GetMuscleName_ReadsTheTable_InMuscleOrder()
    {
        HumanTrait.GetMuscleName(0).Should().Be("Spine Front-Back");
        HumanTrait.GetMuscleName(21).Should().Be("Left Upper Leg Front-Back");
        HumanTrait.GetMuscleName(54).Should().Be("Right Hand In-Out");

        Action tooLow = () => HumanTrait.GetMuscleName(-1);
        tooLow.Should().Throw<ArgumentOutOfRangeException>();

        Action tooHigh = () => HumanTrait.GetMuscleName(HumanTrait.MuscleCount);
        tooHigh.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void MuscleBlocks_TileTheMuscleRange_WithNoGapsAndNoOverlaps()
    {
        bool[] seen = new bool[HumanTrait.MuscleCount];

        for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
        {
            HumanBodyBones bone = (HumanBodyBones)i;
            int dofCount = HumanTrait.MuscleCountFor(bone);

            for (int dof = 0; dof < dofCount; dof++)
            {
                int muscle = HumanTrait.MuscleFromBone(bone, dof);

                muscle.Should().BeInRange(0, HumanTrait.MuscleCount - 1);
                seen[muscle].Should().BeFalse($"{HumanTrait.GetMuscleName(muscle)} must be owned by exactly one DoF");
                seen[muscle] = true;
            }
        }

        seen.Should().OnlyContain(muscleIsOwned => muscleIsOwned);
    }

    [Fact]
    public void MuscleFromBone_AndBoneFromMuscle_RoundTrip()
    {
        for (int muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
        {
            HumanBodyBones bone = HumanTrait.BoneFromMuscle(muscle);
            int first = HumanTrait.MuscleFromBone(bone, 0);

            muscle.Should().BeGreaterThanOrEqualTo(first);
            muscle.Should().BeLessThan(first + HumanTrait.MuscleCountFor(bone));
            HumanTrait.MuscleFromBone(bone, muscle - first).Should().Be(muscle);
        }

        // Cross-checks against the layout table, name included.
        HumanTrait.MuscleFromBone(HumanBodyBones.Spine, 2).Should().Be(2);
        HumanTrait.MuscleFromBone(HumanBodyBones.LeftUpperLeg, 0).Should().Be(21);
        HumanTrait.MuscleFromBone(HumanBodyBones.RightHand, 1).Should().Be(54);
        HumanTrait.BoneFromMuscle(19).Should().Be(HumanBodyBones.Jaw);
        HumanTrait.BoneFromMuscle(42).Should().Be(HumanBodyBones.LeftLowerArm);
    }

    [Fact]
    public void MuscleFromBone_IsMinusOne_ForHipsForFingersAndForOutOfRangeDoF()
    {
        // The hips carry root motion (docs/avatar.md §7); fingers pose on the hierarchy.
        HumanTrait.MuscleCountFor(HumanBodyBones.Hips).Should().Be(0);
        HumanTrait.MuscleFromBone(HumanBodyBones.Hips, 0).Should().Be(-1);

        HumanTrait.MuscleCountFor(HumanBodyBones.LeftThumbDistal).Should().Be(0);
        HumanTrait.MuscleFromBone(HumanBodyBones.LeftThumbDistal, 0).Should().Be(-1);
        HumanTrait.MuscleFromBone(HumanBodyBones.RightLittleProximal, 0).Should().Be(-1);

        HumanTrait.MuscleFromBone(HumanBodyBones.LeftLowerLeg, 2).Should().Be(-1);
        HumanTrait.MuscleFromBone(HumanBodyBones.LeftLowerLeg, -1).Should().Be(-1);
    }

    [Fact]
    public void DefaultRanges_KeepTheFiveOneWayMusclesAtZeroToOne()
    {
        // A jaw cannot open past closed, a knee and an elbow cannot hyper-extend.
        List<int> oneWay = [];

        for (int muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
        {
            HumanTrait.GetMuscleDefaultMax(muscle).Should().Be(1f);

            if (HumanTrait.GetMuscleDefaultMin(muscle) == 0f)
            {
                oneWay.Add(muscle);
            }
            else
            {
                HumanTrait.GetMuscleDefaultMin(muscle).Should().Be(-1f);
            }
        }

        oneWay.Should().Equal(19, 24, 32, 42, 51);
        HumanTrait.GetMuscleName(19).Should().Be("Jaw Close");
        HumanTrait.GetMuscleName(24).Should().Be("Left Lower Leg Stretch");
        HumanTrait.GetMuscleName(32).Should().Be("Right Lower Leg Stretch");
        HumanTrait.GetMuscleName(42).Should().Be("Left Forearm Stretch");
        HumanTrait.GetMuscleName(51).Should().Be("Right Forearm Stretch");

        Action tooHigh = () => HumanTrait.GetMuscleDefaultMin(HumanTrait.MuscleCount);
        tooHigh.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ParentOf_WalksEveryChainUpToTheHips()
    {
        HumanTrait.ParentOf(HumanBodyBones.Hips).Should().BeNull();

        // Spot checks on the human hierarchy.
        HumanTrait.ParentOf(HumanBodyBones.Spine).Should().Be(HumanBodyBones.Hips);
        HumanTrait.ParentOf(HumanBodyBones.LeftFoot).Should().Be(HumanBodyBones.LeftLowerLeg);
        HumanTrait.ParentOf(HumanBodyBones.LeftToes).Should().Be(HumanBodyBones.LeftFoot);
        HumanTrait.ParentOf(HumanBodyBones.Head).Should().Be(HumanBodyBones.Neck);
        HumanTrait.ParentOf(HumanBodyBones.Neck).Should().Be(HumanBodyBones.UpperChest);
        HumanTrait.ParentOf(HumanBodyBones.UpperChest).Should().Be(HumanBodyBones.Chest);
        HumanTrait.ParentOf(HumanBodyBones.Jaw).Should().Be(HumanBodyBones.Head);
        HumanTrait.ParentOf(HumanBodyBones.LeftThumbDistal).Should().Be(HumanBodyBones.LeftThumbIntermediate);

        // Every chain reaches the hips without cycling.
        for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
        {
            HumanBodyBones current = (HumanBodyBones)i;

            for (int depth = 0; depth < HumanTrait.BoneCount; depth++)
            {
                HumanBodyBones? parent = HumanTrait.ParentOf(current);

                if (parent is null)
                {
                    break;
                }

                current = parent.Value;
            }

            current.Should().Be(HumanBodyBones.Hips, $"every human bone chains up to the hips, including {(HumanBodyBones)i}");
        }
    }
}
