namespace Overcore.Animation;

/// <summary>
/// The humanoid bones Mecanim names, in Mecanim's order — Unity's <c>HumanBodyBones</c> enum, value for value.
/// </summary>
/// <remarks>
/// <para>
/// The order is load-bearing: muscle-space data and retargeting caches index by it, and muscle blocks in
/// <see cref="HumanTrait"/> are laid out against these values. A test pins the mapping from enum value to
/// <see cref="HumanTrait.GetBoneName"/>'s table so a reordering cannot pass unnoticed.
/// </para>
/// <para>
/// The values are Mecanim's: <c>Hips = 0</c> through <c>Jaw = 23</c>, the fingers <c>LeftThumbProximal = 24</c>
/// through <c>RightLittleDistal = 53</c>, <c>UpperChest = 54</c> (added in Unity 2018.1 and kept last), and
/// <c>LastBone = 55</c> as the count sentinel — matching <c>HumanTrait.BoneCount</c>.
/// </para>
/// </remarks>
public enum HumanBodyBones
{
    Hips = 0,
    LeftUpperLeg = 1,
    RightUpperLeg = 2,
    LeftLowerLeg = 3,
    RightLowerLeg = 4,
    LeftFoot = 5,
    RightFoot = 6,
    Spine = 7,
    Chest = 8,
    Neck = 9,
    Head = 10,
    LeftShoulder = 11,
    RightShoulder = 12,
    LeftUpperArm = 13,
    RightUpperArm = 14,
    LeftLowerArm = 15,
    RightLowerArm = 16,
    LeftHand = 17,
    RightHand = 18,
    LeftToes = 19,
    RightToes = 20,
    LeftEye = 21,
    RightEye = 22,
    Jaw = 23,
    LeftThumbProximal = 24,
    LeftThumbIntermediate = 25,
    LeftThumbDistal = 26,
    LeftIndexProximal = 27,
    LeftIndexIntermediate = 28,
    LeftIndexDistal = 29,
    LeftMiddleProximal = 30,
    LeftMiddleIntermediate = 31,
    LeftMiddleDistal = 32,
    LeftRingProximal = 33,
    LeftRingIntermediate = 34,
    LeftRingDistal = 35,
    LeftLittleProximal = 36,
    LeftLittleIntermediate = 37,
    LeftLittleDistal = 38,
    RightThumbProximal = 39,
    RightThumbIntermediate = 40,
    RightThumbDistal = 41,
    RightIndexProximal = 42,
    RightIndexIntermediate = 43,
    RightIndexDistal = 44,
    RightMiddleProximal = 45,
    RightMiddleIntermediate = 46,
    RightMiddleDistal = 47,
    RightRingProximal = 48,
    RightRingIntermediate = 49,
    RightRingDistal = 50,
    RightLittleProximal = 51,
    RightLittleIntermediate = 52,
    RightLittleDistal = 53,
    UpperChest = 54,

    /// <summary>Not a bone: the count of humanoid bones, <c>HumanTrait.BoneCount</c>.</summary>
    LastBone = 55
}
