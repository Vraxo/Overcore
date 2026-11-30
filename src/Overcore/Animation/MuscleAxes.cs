using System.Numerics;

namespace Overcore.Animation;

/// <summary>
/// The per-bone DoF rotation axes a humanoid rig's T-pose implies — the geometry muscle space rotates about, built
/// once from the description and cached on the <see cref="Avatar"/>.
/// </summary>
/// <remarks>
/// <para>
/// Every mapped bone gets a right-handed orthonormal frame in its own T-pose local space: <c>Frame0</c>,
/// <c>Frame1</c> (the swing axes) and <c>Frame2</c> (the limb axis the twist muscle turns about). The limbs are
/// what fix the frame: the limb axis runs down the bone toward its human chain child (the T-pose geometry), and
/// the swing axes are built so a muscle's positive extreme is exactly what its name says — a reference direction
/// pulled toward the body-space convention the T-pose stands in: <c>+X</c> right, <c>+Y</c> up, <c>+Z</c> front
/// (the rig faces <c>+Z</c>, Unity's humanoid convention).
/// </para>
/// <para>
/// The axis a DoF rotates about is <c>cross(limb, reference)</c> — the rotation whose positive angle swings the
/// bone toward the reference — except twist muscles, which turn about the limb axis itself right-handed. The
/// reference table is the muscle semantics: <c>Front-Back</c> swings front, <c>In-Out</c> swings toward the body
/// midline, <c>Down-Up</c> swings down, <c>Stretch</c> flexes (the knee folds back, the elbow folds forward), and
/// <c>Jaw Close</c> runs from its closed T-pose toward open — a name is an axis label, the reference is the sign.
/// A <see cref="HumanLimit.Axis"/> on the bone overrides the geometric limb axis; that is the rig saying which way
/// its bone points.
/// </para>
/// <para>
/// Frame order is fixed, never inferred: swing DoFs take <c>Frame0</c>, <c>Frame1</c> in order and twist takes
/// <c>Frame2</c>. A pathological limb direction can make a swing axis approximate, but it can never permute the
/// frame — which is what keeps <see cref="MuscleSpace"/> invertible.
/// </para>
/// </remarks>
public sealed class MuscleAxes
{
    // The body-space directions the muscle names name. The T-pose faces +Z: +X is the character's right.
    private static readonly Vector3 Forward = Vector3.UnitZ;
    private static readonly Vector3 Backward = -Vector3.UnitZ;
    private static readonly Vector3 Left = -Vector3.UnitX;
    private static readonly Vector3 Up = Vector3.UnitY;
    private static readonly Vector3 Down = -Vector3.UnitY;

    private readonly Dictionary<HumanBodyBones, BoneAxes> _bones;

    private readonly struct BoneAxes
    {
        public BoneAxes(Vector3 frame0, Vector3 frame1, Vector3 frame2, Vector3[] dofAxes)
        {
            Frame0 = frame0;
            Frame1 = frame1;
            Frame2 = frame2;
            DoFAxes = dofAxes;
        }

        public Vector3 Frame0 { get; }
        public Vector3 Frame1 { get; }
        public Vector3 Frame2 { get; }
        public Vector3[] DoFAxes { get; }
    }

    private MuscleAxes(Dictionary<HumanBodyBones, BoneAxes> bones)
    {
        _bones = bones;
    }

    /// <summary>Builds the axes of every mapped bone from the avatar's T-pose.</summary>
    public static MuscleAxes Build(Avatar avatar)
    {
        ArgumentNullException.ThrowIfNull(avatar);

        HumanDescription description = avatar.Description;
        Dictionary<string, (Vector3 Position, Quaternion Rotation)> world = ComputeWorldTPose(description);
        Dictionary<HumanBodyBones, HumanLimit> limits = [];

        foreach (HumanBone human in description.Human)
        {
            limits[human.HumanName] = human.Limit;
        }

        Dictionary<HumanBodyBones, BoneAxes> bones = [];

        foreach (HumanBodyBones bone in avatar.MappedBones)
        {
            string path = avatar.GetSkeletonPath(bone);
            (Vector3 position, Quaternion rotation) = world[path];

            // The limb axis: the rig's own hint wins, the T-pose geometry is the fallback.
            Vector3 limbWorld;

            if (limits[bone].Axis.LengthSquared() > 1e-8f)
            {
                // HumanLimit.Axis is bone-local; the frame is built in world space and converted at the end.
                limbWorld = Vector3.Normalize(Vector3.Transform(limits[bone].Axis, rotation));
            }
            else
            {
                limbWorld = LimbDirection(bone, avatar, world, position);
            }

            // Swing references in DoF order; the first one fixes Frame0 exactly on its anatomical axis.
            List<(int Dof, Vector3 Reference)> swings = [];
            int dofCount = HumanTrait.MuscleCountFor(bone);

            for (int dof = 0; dof < dofCount; dof++)
            {
                if (TryGetSwingReference(bone, dof, out Vector3 reference))
                {
                    swings.Add((dof, reference));
                }
            }

            Vector3 frame0 = swings.Count > 0 ? Perpendicular(limbWorld, swings[0].Reference) : AnyPerpendicular(limbWorld);
            Vector3 frame1 = Vector3.Normalize(Vector3.Cross(limbWorld, frame0));
            Vector3 frame2 = limbWorld;

            // The frame is (Frame0, Frame1, Frame2) right-handed by construction: Frame1 = cross(Frame2, Frame0).
            Vector3[] dofAxes = new Vector3[dofCount];
            int swingIndex = 0;

            for (int dof = 0; dof < dofCount; dof++)
            {
                if (!TryGetSwingReference(bone, dof, out Vector3 reference))
                {
                    dofAxes[dof] = frame2;
                    continue;
                }

                if (swingIndex == 0)
                {
                    // Built straight from this DoF's reference: exact, positive toward the reference.
                    dofAxes[dof] = frame0;
                }
                else
                {
                    // Later swings take the next frame axis; the sign follows the anatomical axis so a muscle's
                    // positive extreme keeps its name. A pathological direction only loses axis accuracy here —
                    // the frame stays fixed, so extraction stays invertible.
                    Vector3 anatomical = Perpendicular(limbWorld, reference);
                    float sign = Vector3.Dot(anatomical, frame1) < 0f ? -1f : 1f;
                    dofAxes[dof] = sign * frame1;
                }

                swingIndex++;
            }

            Quaternion inverseRotation = Quaternion.Inverse(rotation);

            bones[bone] = new BoneAxes(
                Vector3.Transform(frame0, inverseRotation),
                Vector3.Transform(frame1, inverseRotation),
                Vector3.Transform(frame2, inverseRotation),
                dofAxes.Select(axis => Vector3.Transform(axis, inverseRotation)).ToArray());
        }

        return new MuscleAxes(bones);
    }

    /// <summary>Whether the axes of a human bone were built.</summary>
    public bool ContainsBone(HumanBodyBones bone) => _bones.ContainsKey(bone);

    /// <summary>
    /// The bone's right-handed frame in its T-pose local space: swing axes first, the limb axis last.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bone is not mapped on the avatar.</exception>
    public void GetFrameAxes(HumanBodyBones bone, out Vector3 frame0, out Vector3 frame1, out Vector3 frame2)
    {
        BoneAxes axes = GetAxes(bone);

        frame0 = axes.Frame0;
        frame1 = axes.Frame1;
        frame2 = axes.Frame2;
    }

    /// <summary>
    /// The axis one DoF rotates about, in the bone's T-pose local space. A positive muscle value is a
    /// right-handed rotation about this axis.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bone is not mapped on the avatar.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The DoF is outside the bone's muscle block.</exception>
    public Vector3 GetDoFAxis(HumanBodyBones bone, int dof)
    {
        BoneAxes axes = GetAxes(bone);

        if (dof < 0 || dof >= axes.DoFAxes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(dof), dof, "The DoF is outside the bone's muscle block.");
        }

        return axes.DoFAxes[dof];
    }

    private BoneAxes GetAxes(HumanBodyBones bone) =>
        _bones.TryGetValue(bone, out BoneAxes axes)
            ? axes
            : throw new InvalidOperationException($"'{HumanTrait.GetBoneName(bone)}' is not mapped, so it has no muscle axes.");

    /// <summary>
    /// The reference direction a swing DoF's positive extreme moves toward — the muscle semantics table. False for
    /// twist/turn DoFs, which turn about the limb axis instead.
    /// </summary>
    private static bool TryGetSwingReference(HumanBodyBones bone, int dof, out Vector3 reference)
    {
        switch (bone)
        {
            case HumanBodyBones.Spine:
            case HumanBodyBones.Chest:
            case HumanBodyBones.UpperChest:
                // Front-Back, Left-Right, Twist.
                switch (dof)
                {
                    case 0: reference = Forward; return true;
                    case 1: reference = Left; return true;
                    default: reference = default; return false;
                }

            case HumanBodyBones.Neck:
            case HumanBodyBones.Head:
                // Nod (the top of the bone swings front, the face goes down), Tilt, Turn.
                switch (dof)
                {
                    case 0: reference = Forward; return true;
                    case 1: reference = Left; return true;
                    default: reference = default; return false;
                }

            case HumanBodyBones.LeftEye:
            case HumanBodyBones.RightEye:
                // Down-Up, In-Out.
                switch (dof)
                {
                    case 0: reference = Down; return true;
                    default: reference = Inward(bone); return true;
                }

            case HumanBodyBones.Jaw:
                // Close (0 is the closed T-pose, positive opens), Left-Right.
                switch (dof)
                {
                    case 0: reference = Down; return true;
                    default: reference = Left; return true;
                }

            case HumanBodyBones.LeftUpperLeg:
            case HumanBodyBones.RightUpperLeg:
                // Front-Back, In-Out, Twist.
                switch (dof)
                {
                    case 0: reference = Forward; return true;
                    case 1: reference = Inward(bone); return true;
                    default: reference = default; return false;
                }

            case HumanBodyBones.LeftLowerLeg:
            case HumanBodyBones.RightLowerLeg:
                // Stretch (positive flexes — the knee folds back), Twist.
                switch (dof)
                {
                    case 0: reference = Backward; return true;
                    default: reference = default; return false;
                }

            case HumanBodyBones.LeftFoot:
            case HumanBodyBones.RightFoot:
                // Up-Down, Twist.
                switch (dof)
                {
                    case 0: reference = Up; return true;
                    default: reference = default; return false;
                }

            case HumanBodyBones.LeftToes:
            case HumanBodyBones.RightToes:
                // Up-Down only.
                reference = Up;
                return true;

            case HumanBodyBones.LeftShoulder:
            case HumanBodyBones.RightShoulder:
                // Down-Up, Front-Back.
                switch (dof)
                {
                    case 0: reference = Down; return true;
                    default: reference = Forward; return true;
                }

            case HumanBodyBones.LeftUpperArm:
            case HumanBodyBones.RightUpperArm:
                // Down-Up, Front-Back, Twist.
                switch (dof)
                {
                    case 0: reference = Down; return true;
                    case 1: reference = Forward; return true;
                    default: reference = default; return false;
                }

            case HumanBodyBones.LeftLowerArm:
            case HumanBodyBones.RightLowerArm:
                // Stretch (positive flexes — the elbow folds forward), Twist.
                switch (dof)
                {
                    case 0: reference = Forward; return true;
                    default: reference = default; return false;
                }

            default:
                // LeftHand/RightHand: Down-Up, In-Out. Fingers have no muscles.
                switch (dof)
                {
                    case 0: reference = Down; return true;
                    default: reference = Inward(bone); return true;
                }
        }
    }

    /// <summary>The midline direction a bone's In-Out muscle swings toward at its positive extreme.</summary>
    private static Vector3 Inward(HumanBodyBones bone) =>
        bone.ToString().StartsWith("Left", StringComparison.Ordinal) ? Vector3.UnitX : -Vector3.UnitX;

    /// <summary>
    /// The axis whose positive rotation swings <paramref name="limb"/> toward <paramref name="reference"/> —
    /// <c>cross(limb, reference)</c>, perpendicular to both.
    /// </summary>
    private static Vector3 Perpendicular(Vector3 limb, Vector3 reference)
    {
        Vector3 axis = Vector3.Cross(limb, reference);

        return axis.LengthSquared() > 1e-8f ? Vector3.Normalize(axis) : AnyPerpendicular(limb);
    }

    /// <summary>A deterministic perpendicular to <paramref name="limb"/>, for a reference parallel to it.</summary>
    private static Vector3 AnyPerpendicular(Vector3 limb)
    {
        Vector3 axis = MathF.Abs(limb.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;

        return Vector3.Normalize(Vector3.Cross(limb, axis));
    }

    /// <summary>
    /// The limb axis: down the bone toward its human chain child's T-pose position, falling back to the direction
    /// from the bone's nearest mapped human ancestor — the way a hand keeps pointing along its forearm.
    /// </summary>
    private static Vector3 LimbDirection(
        HumanBodyBones bone,
        Avatar avatar,
        Dictionary<string, (Vector3 Position, Quaternion Rotation)> world,
        Vector3 position)
    {
        // The human chain child: a mapped bone whose nearest mapped human ancestor is this bone.
        foreach (HumanBodyBones candidate in avatar.MappedBones)
        {
            if (candidate == bone)
            {
                continue;
            }

            HumanBodyBones? ancestor = HumanTrait.ParentOf(candidate);

            while (ancestor is not null && !avatar.ContainsBone(ancestor.Value))
            {
                ancestor = HumanTrait.ParentOf(ancestor.Value);
            }

            if (ancestor == bone)
            {
                Vector3 toChild = world[avatar.GetSkeletonPath(candidate)].Position - position;

                if (toChild.LengthSquared() > 1e-8f)
                {
                    return Vector3.Normalize(toChild);
                }
            }
        }

        // No mapped child: the direction the bone grows out of its nearest mapped human ancestor.
        HumanBodyBones? parent = HumanTrait.ParentOf(bone);

        while (parent is not null && !avatar.ContainsBone(parent.Value))
        {
            parent = HumanTrait.ParentOf(parent.Value);
        }

        if (parent is not null)
        {
            Vector3 fromParent = position - world[avatar.GetSkeletonPath(parent.Value)].Position;

            if (fromParent.LengthSquared() > 1e-8f)
            {
                return Vector3.Normalize(fromParent);
            }
        }

        return Vector3.UnitY;
    }

    /// <summary>
    /// Every skeleton row's T-pose world transform, composed along the path segments. A row the description does
    /// not carry composes as the identity, so an armature prefix costs nothing.
    /// </summary>
    private static Dictionary<string, (Vector3 Position, Quaternion Rotation)> ComputeWorldTPose(HumanDescription description)
    {
        Dictionary<string, (Vector3 Position, Quaternion Rotation)> rows = [];

        foreach (SkeletonBone bone in description.Skeleton)
        {
            rows[bone.Name] = (bone.Position, bone.Rotation);
        }

        Dictionary<string, (Vector3 Position, Quaternion Rotation)> world = [];

        foreach (string path in rows.Keys)
        {
            ComputeWorldRow(path, rows, world);
        }

        return world;
    }

    private static (Vector3 Position, Quaternion Rotation) ComputeWorldRow(
        string path,
        Dictionary<string, (Vector3 Position, Quaternion Rotation)> rows,
        Dictionary<string, (Vector3 Position, Quaternion Rotation)> world)
    {
        if (world.TryGetValue(path, out var computed))
        {
            return computed;
        }

        int separator = path.LastIndexOf('/');

        (Vector3 Position, Quaternion Rotation) parentWorld = separator < 0
            ? (Vector3.Zero, Quaternion.Identity)
            : ComputeWorldRow(path[..separator], rows, world);

        (Vector3 Position, Quaternion Rotation) local = rows.TryGetValue(path, out var found)
            ? found
            : (Vector3.Zero, Quaternion.Identity);

        var result = (
            parentWorld.Position + Vector3.Transform(local.Position, parentWorld.Rotation),
            MuscleSpace.Compose(local.Rotation, parentWorld.Rotation));

        world[path] = result;
        return result;
    }
}
