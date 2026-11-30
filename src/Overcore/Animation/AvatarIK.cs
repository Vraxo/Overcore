namespace Overcore.Animation;

/// <summary>An IK goal the solvers chase — Unity's <c>AvatarIKGoal</c>. §8's two-bone IK consumes these.</summary>
public enum AvatarIKGoal
{
    LeftFoot,
    RightFoot,
    LeftHand,
    RightHand,
}

/// <summary>An IK hint that steers a limb's bend — Unity's <c>AvatarIKHint</c>. §8's pole vectors consume these.</summary>
public enum AvatarIKHint
{
    LeftKnee,
    RightKnee,
    LeftElbow,
    RightElbow,
}
