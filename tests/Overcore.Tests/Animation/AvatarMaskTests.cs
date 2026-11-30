using AwesomeAssertions;
using Overcore.Animation;
using Xunit;

namespace Overcore.Tests.AnimationTests;

/// <summary>
/// The mask: which human bones it names, which subtree it sweeps in, and the paths it resolves to on a live
/// avatar — and that an armed mask with nothing to resolve against gates to nothing.
/// </summary>
public class AvatarMaskTests
{
    [Fact]
    public void AMask_NamesHumanBones_AndAnswersContain()
    {
        AvatarMask mask = new AvatarMask().Include(HumanBodyBones.Spine, HumanBodyBones.Head);

        mask.Contains(HumanBodyBones.Spine).Should().BeTrue();
        mask.Contains(HumanBodyBones.Head).Should().BeTrue();
        mask.Contains(HumanBodyBones.Hips).Should().BeFalse();
        mask.Bones.Should().Equal(HumanBodyBones.Spine, HumanBodyBones.Head);
    }

    [Fact]
    public void AMasksSubtree_CoversEverythingBelowTheBone()
    {
        AvatarMask mask = new AvatarMask().IncludeSubtree(HumanBodyBones.LeftUpperLeg);

        mask.Contains(HumanBodyBones.LeftUpperLeg).Should().BeTrue();
        mask.Contains(HumanBodyBones.LeftLowerLeg).Should().BeTrue();
        mask.Contains(HumanBodyBones.LeftFoot).Should().BeTrue();
        mask.Contains(HumanBodyBones.LeftToes).Should().BeTrue();
        mask.Contains(HumanBodyBones.RightUpperLeg).Should().BeFalse();
        mask.Contains(HumanBodyBones.Hips).Should().BeFalse();
    }

    [Fact]
    public void AMaskResolves_AgainstAnAvatarsPaths()
    {
        Avatar avatar = HumanoidFixtures.BuildAvatar(HumanoidFixtures.StraightRig());
        AvatarMask mask = new AvatarMask().Include(HumanBodyBones.Spine, HumanBodyBones.LeftUpperLeg);

        IReadOnlySet<string> paths = mask.Resolve(avatar);

        paths.Should().BeEquivalentTo(["Hips/Spine", "Hips/LeftUpperLeg"]);
    }

    [Fact]
    public void AMaskWithNoAvatar_ResolvesToNothing()
    {
        AvatarMask mask = new AvatarMask().Include(HumanBodyBones.Spine);

        mask.Resolve(null).Should().BeEmpty();
    }

    [Fact]
    public void AMasksUnmappedBones_ContributeNothing()
    {
        // The straight rig maps no finger: naming one must not fail, it must simply resolve to no path.
        Avatar avatar = HumanoidFixtures.BuildAvatar(HumanoidFixtures.StraightRig());
        AvatarMask mask = new AvatarMask().Include(HumanBodyBones.LeftIndexProximal);

        mask.Resolve(avatar).Should().BeEmpty();
    }
}
