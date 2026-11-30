namespace Overcore.Animation;

/// <summary>
/// The humanoid trait tables: the bone names, muscle names, muscle layout, default ranges and human parent chain
/// every humanoid rig agrees on — Unity's <c>HumanTrait</c> reimplemented as static data.
/// </summary>
/// <remarks>
/// <para>
/// These tables are the pivot muscle space turns on: muscle index 21 must mean <c>Left Upper Leg Front-Back</c> on
/// every rig in the world, or a retargeted clip means something different on each side. The names, counts and
/// ordering follow <c>UnityEngine.HumanTrait</c>'s public API (the finger bone names keep Mecanim's spaces, like
/// <c>"Left Thumb Proximal"</c>); the default ranges are muscle space's own contract — <c>[-1, 1]</c>, with the five
/// one-way joints (jaw close, knee stretch, elbow stretch) at <c>[0, 1]</c> — and a per-avatar
/// <see cref="HumanLimit"/> overrides them. Tests pin every table, so drift is a failure rather than a mystery.
/// </para>
/// <para>
/// Everything here is pure data and pure functions: no scene, no pose, no clock. The hips have no muscles — root
/// motion carries them (see <c>docs/avatar.md</c> §7) — and neither do finger bones, which pose on the hierarchy.
/// </para>
/// </remarks>
public static class HumanTrait
{
    /// <summary>The number of humanoid bones: <see cref="HumanBodyBones.LastBone"/>.</summary>
    public const int BoneCount = 55;

    /// <summary>The number of muscles in a muscle-space pose. Every rig's pose is this wide, mapped or not.</summary>
    public const int MuscleCount = 55;

    /// <summary>
    /// Unity's <c>HumanTrait.BoneName</c> spellings, in <see cref="HumanBodyBones"/> order. The finger bones keep
    /// Mecanim's spaced names; <see cref="TryGetBone"/> also accepts the enum name, so both spellings resolve.
    /// </summary>
    private static readonly string[] BoneNames =
    [
        "Hips", "LeftUpperLeg", "RightUpperLeg", "LeftLowerLeg", "RightLowerLeg", "LeftFoot", "RightFoot",
        "Spine", "Chest", "Neck", "Head", "LeftShoulder", "RightShoulder", "LeftUpperArm", "RightUpperArm",
        "LeftLowerArm", "RightLowerArm", "LeftHand", "RightHand", "LeftToes", "RightToes", "LeftEye", "RightEye",
        "Jaw",
        "Left Thumb Proximal", "Left Thumb Intermediate", "Left Thumb Distal",
        "Left Index Proximal", "Left Index Intermediate", "Left Index Distal",
        "Left Middle Proximal", "Left Middle Intermediate", "Left Middle Distal",
        "Left Ring Proximal", "Left Ring Intermediate", "Left Ring Distal",
        "Left Little Proximal", "Left Little Intermediate", "Left Little Distal",
        "Right Thumb Proximal", "Right Thumb Intermediate", "Right Thumb Distal",
        "Right Index Proximal", "Right Index Intermediate", "Right Index Distal",
        "Right Middle Proximal", "Right Middle Intermediate", "Right Middle Distal",
        "Right Ring Proximal", "Right Ring Intermediate", "Right Ring Distal",
        "Right Little Proximal", "Right Little Intermediate", "Right Little Distal",
        "UpperChest"
    ];

    /// <summary>
    /// Unity's <c>HumanTrait.MuscleName</c> strings, in muscle order. The DoF layout of
    /// <see cref="Structure"/> must agree with this list block for block.
    /// </summary>
    private static readonly string[] MuscleNames =
    [
        "Spine Front-Back", "Spine Left-Right", "Spine Twist Left-Right",
        "Chest Front-Back", "Chest Left-Right", "Chest Twist Left-Right",
        "UpperChest Front-Back", "UpperChest Left-Right", "UpperChest Twist Left-Right",
        "Neck Nod Down-Up", "Neck Tilt Left-Right", "Neck Turn Left-Right",
        "Head Nod Down-Up", "Head Tilt Left-Right", "Head Turn Left-Right",
        "Left Eye Down-Up", "Left Eye In-Out",
        "Right Eye Down-Up", "Right Eye In-Out",
        "Jaw Close", "Jaw Left-Right",
        "Left Upper Leg Front-Back", "Left Upper Leg In-Out", "Left Upper Leg Twist In-Out",
        "Left Lower Leg Stretch", "Left Lower Leg Twist In-Out",
        "Left Foot Up-Down", "Left Foot Twist In-Out",
        "Left Toes Up-Down",
        "Right Upper Leg Front-Back", "Right Upper Leg In-Out", "Right Upper Leg Twist In-Out",
        "Right Lower Leg Stretch", "Right Lower Leg Twist In-Out",
        "Right Foot Up-Down", "Right Foot Twist In-Out",
        "Right Toes Up-Down",
        "Left Shoulder Down-Up", "Left Shoulder Front-Back",
        "Left Arm Down-Up", "Left Arm Front-Back", "Left Arm Twist In-Out",
        "Left Forearm Stretch", "Left Forearm Twist In-Out",
        "Left Hand Down-Up", "Left Hand In-Out",
        "Right Shoulder Down-Up", "Right Shoulder Front-Back",
        "Right Arm Down-Up", "Right Arm Front-Back", "Right Arm Twist In-Out",
        "Right Forearm Stretch", "Right Forearm Twist In-Out",
        "Right Hand Down-Up", "Right Hand In-Out"
    ];

    /// <summary>
    /// The human skeleton: one row per bone, in <see cref="HumanBodyBones"/> order — the parent in the human
    /// hierarchy and the bone's muscle block (first muscle index and DoF count; <c>-1</c> and <c>0</c> for bones
    /// muscle space does not drive). The muscle blocks tile <c>0</c>..<c>MuscleCount - 1</c> in muscle order, which
    /// is not enum order: the spine block is first in muscle space, the legs precede the arms.
    /// </summary>
    private static readonly (HumanBodyBones? Parent, int FirstMuscle, int DoFCount)[] Structure =
    [
        (null, -1, 0),                              // Hips — root motion, not muscles
        (HumanBodyBones.Hips, 21, 3),               // LeftUpperLeg
        (HumanBodyBones.Hips, 29, 3),               // RightUpperLeg
        (HumanBodyBones.LeftUpperLeg, 24, 2),       // LeftLowerLeg
        (HumanBodyBones.RightUpperLeg, 32, 2),      // RightLowerLeg
        (HumanBodyBones.LeftLowerLeg, 26, 2),       // LeftFoot
        (HumanBodyBones.RightLowerLeg, 34, 2),      // RightFoot
        (HumanBodyBones.Hips, 0, 3),                // Spine
        (HumanBodyBones.Spine, 3, 3),               // Chest
        (HumanBodyBones.UpperChest, 9, 3),          // Neck
        (HumanBodyBones.Neck, 12, 3),               // Head
        (HumanBodyBones.UpperChest, 37, 2),         // LeftShoulder
        (HumanBodyBones.UpperChest, 46, 2),         // RightShoulder
        (HumanBodyBones.LeftShoulder, 39, 3),       // LeftUpperArm
        (HumanBodyBones.RightShoulder, 48, 3),      // RightUpperArm
        (HumanBodyBones.LeftUpperArm, 42, 2),       // LeftLowerArm
        (HumanBodyBones.RightUpperArm, 51, 2),      // RightLowerArm
        (HumanBodyBones.LeftLowerArm, 44, 2),       // LeftHand
        (HumanBodyBones.RightLowerArm, 53, 2),      // RightHand
        (HumanBodyBones.LeftFoot, 28, 1),           // LeftToes
        (HumanBodyBones.RightFoot, 36, 1),          // RightToes
        (HumanBodyBones.Head, 15, 2),               // LeftEye
        (HumanBodyBones.Head, 17, 2),               // RightEye
        (HumanBodyBones.Head, 19, 2),               // Jaw
        (HumanBodyBones.LeftHand, -1, 0),           // LeftThumbProximal — fingers pose on the hierarchy
        (HumanBodyBones.LeftThumbProximal, -1, 0),  // LeftThumbIntermediate
        (HumanBodyBones.LeftThumbIntermediate, -1, 0), // LeftThumbDistal
        (HumanBodyBones.LeftHand, -1, 0),           // LeftIndexProximal
        (HumanBodyBones.LeftIndexProximal, -1, 0),  // LeftIndexIntermediate
        (HumanBodyBones.LeftIndexIntermediate, -1, 0), // LeftIndexDistal
        (HumanBodyBones.LeftHand, -1, 0),           // LeftMiddleProximal
        (HumanBodyBones.LeftMiddleProximal, -1, 0), // LeftMiddleIntermediate
        (HumanBodyBones.LeftMiddleIntermediate, -1, 0), // LeftMiddleDistal
        (HumanBodyBones.LeftHand, -1, 0),           // LeftRingProximal
        (HumanBodyBones.LeftRingProximal, -1, 0),   // LeftRingIntermediate
        (HumanBodyBones.LeftRingIntermediate, -1, 0), // LeftRingDistal
        (HumanBodyBones.LeftHand, -1, 0),           // LeftLittleProximal
        (HumanBodyBones.LeftLittleProximal, -1, 0), // LeftLittleIntermediate
        (HumanBodyBones.LeftLittleIntermediate, -1, 0), // LeftLittleDistal
        (HumanBodyBones.RightHand, -1, 0),          // RightThumbProximal
        (HumanBodyBones.RightThumbProximal, -1, 0), // RightThumbIntermediate
        (HumanBodyBones.RightThumbIntermediate, -1, 0), // RightThumbDistal
        (HumanBodyBones.RightHand, -1, 0),          // RightIndexProximal
        (HumanBodyBones.RightIndexProximal, -1, 0), // RightIndexIntermediate
        (HumanBodyBones.RightIndexIntermediate, -1, 0), // RightIndexDistal
        (HumanBodyBones.RightHand, -1, 0),          // RightMiddleProximal
        (HumanBodyBones.RightMiddleProximal, -1, 0), // RightMiddleIntermediate
        (HumanBodyBones.RightMiddleIntermediate, -1, 0), // RightMiddleDistal
        (HumanBodyBones.RightHand, -1, 0),          // RightRingProximal
        (HumanBodyBones.RightRingProximal, -1, 0),  // RightRingIntermediate
        (HumanBodyBones.RightRingIntermediate, -1, 0), // RightRingDistal
        (HumanBodyBones.RightHand, -1, 0),          // RightLittleProximal
        (HumanBodyBones.RightLittleProximal, -1, 0), // RightLittleIntermediate
        (HumanBodyBones.RightLittleIntermediate, -1, 0), // RightLittleDistal
        (HumanBodyBones.Chest, 6, 3)                // UpperChest
    ];

    /// <summary>
    /// The five muscles that cannot travel through zero — a jaw cannot open past closed, a knee and an elbow
    /// cannot hyper-extend — so they run <c>[0, 1]</c> while every other muscle runs <c>[-1, 1]</c>:
    /// <c>Jaw Close</c>, <c>Left/Right Lower Leg Stretch</c>, <c>Left/Right Forearm Stretch</c>.
    /// </summary>
    private static readonly HashSet<int> OneWayMuscles = [19, 24, 32, 42, 51];

    private static readonly Dictionary<string, HumanBodyBones> BonesByName = new(StringComparer.Ordinal);

    static HumanTrait()
    {
        for (int i = 0; i < BoneCount; i++)
        {
            HumanBodyBones bone = (HumanBodyBones)i;
            BonesByName[BoneNames[i]] = bone;
            BonesByName[bone.ToString()] = bone;
        }
    }

    /// <summary>Unity's spelling of a bone name — <c>"Left Thumb Proximal"</c> and friends, for importer interop.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a humanoid bone.</exception>
    public static string GetBoneName(HumanBodyBones bone) => BoneNames[IndexOf(bone)];

    /// <summary>
    /// Resolves a bone name in either spelling: the enum name (<c>"LeftThumbProximal"</c>) or Unity's
    /// (<c>"Left Thumb Proximal"</c>). Comparison is exact and ordinal — a name is an identity, not a guess.
    /// </summary>
    public static bool TryGetBone(string? name, out HumanBodyBones bone) =>
        BonesByName.TryGetValue(name ?? string.Empty, out bone);

    /// <summary>The muscle name of one muscle index.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <c>0</c>..<c>MuscleCount - 1</c>.</exception>
    public static string GetMuscleName(int muscle)
    {
        if (muscle < 0 || muscle >= MuscleCount)
        {
            throw new ArgumentOutOfRangeException(nameof(muscle), muscle, "A muscle index must be in range 0..54.");
        }

        return MuscleNames[muscle];
    }

    /// <summary>
    /// The bone's parent in the human hierarchy (<c>LeftFoot</c> → <c>LeftLowerLeg</c> → … → <c>Hips</c>), or
    /// <c>null</c> for the hips. Unmapped links are the caller's business: the chain is the *human* tree, not the
    /// rig's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a humanoid bone.</exception>
    public static HumanBodyBones? ParentOf(HumanBodyBones bone) => Structure[IndexOf(bone)].Parent;

    /// <summary>
    /// How many muscle DoFs the bone has: 3 for spine blocks, 2 for knees and elbows, 1 for toes, and 0 for the
    /// hips (root motion carries them) and finger bones (they pose on the hierarchy).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a humanoid bone.</exception>
    public static int MuscleCountFor(HumanBodyBones bone) => Structure[IndexOf(bone)].DoFCount;

    /// <summary>
    /// The muscle index of one DoF of a bone — Unity's <c>HumanTrait.MuscleFromBone</c> — or <c>-1</c> when the
    /// bone has no muscles (hips, fingers) or the DoF index is out of the bone's range.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a humanoid bone.</exception>
    public static int MuscleFromBone(HumanBodyBones bone, int dof)
    {
        var block = Structure[IndexOf(bone)];

        return dof < 0 || dof >= block.DoFCount ? -1 : block.FirstMuscle + dof;
    }

    /// <summary>
    /// The bone that owns a muscle — Unity's <c>HumanTrait.BoneFromMuscle</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <c>0</c>..<c>MuscleCount - 1</c>.</exception>
    public static HumanBodyBones BoneFromMuscle(int muscle)
    {
        if (muscle < 0 || muscle >= MuscleCount)
        {
            throw new ArgumentOutOfRangeException(nameof(muscle), muscle, "A muscle index must be in range 0..54.");
        }

        for (int i = 0; i < BoneCount; i++)
        {
            var block = Structure[i];

            if (block.DoFCount > 0 && muscle >= block.FirstMuscle && muscle < block.FirstMuscle + block.DoFCount)
            {
                return (HumanBodyBones)i;
            }
        }

        // Unreachable while the blocks tile 0..MuscleCount - 1, which a test pins.
        throw new ArgumentOutOfRangeException(nameof(muscle), muscle, "No bone owns this muscle.");
    }

    /// <summary>
    /// The low end of a muscle's default range: <c>0</c> for the five one-way muscles, <c>-1</c> otherwise. A
    /// mapped bone's <see cref="HumanLimit"/> overrides this when <see cref="HumanLimit.UseDefaultValues"/> is
    /// false.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <c>0</c>..<c>MuscleCount - 1</c>.</exception>
    public static float GetMuscleDefaultMin(int muscle)
    {
        ValidateMuscle(muscle);

        return OneWayMuscles.Contains(muscle) ? 0f : -1f;
    }

    /// <summary>
    /// The high end of a muscle's default range: <c>1</c> for every muscle. A mapped bone's
    /// <see cref="HumanLimit"/> overrides this when <see cref="HumanLimit.UseDefaultValues"/> is false.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside <c>0</c>..<c>MuscleCount - 1</c>.</exception>
    public static float GetMuscleDefaultMax(int muscle)
    {
        ValidateMuscle(muscle);

        return 1f;
    }

    private static void ValidateMuscle(int muscle)
    {
        if (muscle < 0 || muscle >= MuscleCount)
        {
            throw new ArgumentOutOfRangeException(nameof(muscle), muscle, "A muscle index must be in range 0..54.");
        }
    }

    private static int IndexOf(HumanBodyBones bone)
    {
        int index = (int)bone;

        if (index < 0 || index >= BoneCount)
        {
            throw new ArgumentOutOfRangeException(nameof(bone), bone, "A humanoid bone must be in range Hips..UpperChest.");
        }

        return index;
    }
}
