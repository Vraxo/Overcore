using Overcore.Animation;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Turns a bone hierarchy into a ragdoll: a <see cref="RigidBody"/> and a capsule collider per bone, and a
/// <see cref="CharacterJoint"/> between each bone and its parent bone — the runtime foundation the editor's
/// "Create Ragdoll from Avatar" command wraps (see <c>docs/joints.md</c> §9).
/// </summary>
/// <remarks>
/// <para>
/// Two entry points. <see cref="Create"/> is hierarchy-driven: it treats the root and every
/// <see cref="Transform"/> descendant as a bone, so it works on any skeleton the glTF importer produces. Pass the
/// skeleton's root (the hips or the armature), not a character root that also holds meshes and attachments.
/// <see cref="CreateFromAvatar"/> is mapping-driven: it builds only the avatar's major humanoid bones and reads each
/// joint's swing/twist limits from the avatar's muscle ranges, so a ragdoll matches the rig's authored DoF envelope.
/// </para>
/// <para>
/// Each bone's capsule is sized from the distance to its next bone and centred on that segment; capsules are
/// Y-aligned in the bone's local frame, which matches glTF bones that point along local Y. A direction-aware capsule
/// is a later refinement. The joint's twist axis is the true bone direction regardless, so the constraints are correct
/// even where the capsule approximation is not.
/// </para>
/// </remarks>
public static class RagdollBuilder
{
    /// <summary>The sizing and limits a ragdoll is built with.</summary>
    public sealed class Options
    {
        /// <summary>The whole ragdoll's mass, in kilograms, distributed across bones by length.</summary>
        public float TotalMass { get; set; } = 60.0f;

        /// <summary>The capsule radius, in metres, before the bone's own scale.</summary>
        public float Thickness { get; set; } = 0.1f;

        /// <summary>The swing cone half-angle, in degrees, on every joint (the fallback when a bone has no swing muscle).</summary>
        public float SwingLimit { get; set; } = 40.0f;

        /// <summary>The lower twist bound, in degrees, on every joint (the fallback when a bone has no twist muscle).</summary>
        public float LowTwistLimit { get; set; } = -20.0f;

        /// <summary>The upper twist bound, in degrees, on every joint (the fallback when a bone has no twist muscle).</summary>
        public float HighTwistLimit { get; set; } = 20.0f;

        /// <summary>Whether neighbouring bones collide. False (the default) keeps a ragdoll from self-jittering.</summary>
        public bool EnableCollision { get; set; }
    }

    /// <summary>
    /// The humanoid bones a ragdoll carries bodies on — the trunk, head, arms and legs. Fingers, toes, eyes and the
    /// jaw are left on the animation hierarchy: they are too small to simulate stably and Unity's wizard skips them.
    /// </summary>
    private static readonly HumanBodyBones[] MajorBones =
    [
        HumanBodyBones.Hips,
        HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest,
        HumanBodyBones.Neck, HumanBodyBones.Head,
        HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
        HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
        HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
        HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot
    ];

    /// <summary>
    /// Builds a ragdoll on <paramref name="root"/> and its descendants, adding the bodies, colliders and joints in
    /// place. Bones that already carry a <see cref="RigidBody"/> are left as they are.
    /// </summary>
    /// <param name="root">The skeleton root; it and every descendant become a bone.</param>
    /// <param name="options">Sizing and limits; defaults when omitted.</param>
    /// <returns>The bones processed, root first, depth-first.</returns>
    public static IReadOnlyList<GameObject> Create(GameObject root, Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        Options settings = options ?? new Options();

        List<GameObject> bones = [];
        Collect(root, bones);

        return Build(bones, settings, FirstChildBone, _ =>
            (settings.SwingLimit, settings.SwingLimit, settings.LowTwistLimit, settings.HighTwistLimit));
    }

    /// <summary>
    /// Builds a ragdoll from a humanoid <see cref="Avatar"/>: a body and capsule on each mapped major bone, and a
    /// <see cref="CharacterJoint"/> whose swing/twist limits come from the avatar's muscle ranges (muscle units are
    /// quarter-turns, so a range end of <c>1</c> is 90°). Bones the avatar does not map, and bones that already carry
    /// a <see cref="RigidBody"/>, are left as they are.
    /// </summary>
    /// <param name="root">The character or skeleton root the avatar's bone paths resolve under.</param>
    /// <param name="avatar">The validated humanoid mapping and muscle ranges.</param>
    /// <param name="options">Sizing and fallback limits; defaults when omitted.</param>
    /// <returns>The mapped major bones that were resolved, in <see cref="MajorBones"/> order.</returns>
    /// <remarks>
    /// A bone's limits fall back to <paramref name="options"/> when it has no muscle of that kind (the hips have no
    /// muscles at all). The connected body is the nearest mapped ancestor, so unmapped intermediate bones are bridged.
    /// </remarks>
    public static IReadOnlyList<GameObject> CreateFromAvatar(GameObject root, Avatar avatar, Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(avatar);
        Options settings = options ?? new Options();

        List<GameObject> bones = [];
        Dictionary<GameObject, HumanBodyBones> boneKinds = [];
        foreach (HumanBodyBones kind in MajorBones)
        {
            if (avatar.TryGetSkeletonPath(kind, out string path)
                && ResolveBone(root, path) is { } bone
                && !boneKinds.ContainsKey(bone))
            {
                bones.Add(bone);
                boneKinds[bone] = kind;
            }
        }

        HashSet<GameObject> included = [.. bones];

        return Build(
            bones,
            settings,
            bone => NearestDescendant(bone, included),
            bone => LimitsFor(avatar, boneKinds[bone], settings));
    }

    /// <summary>
    /// Adds the bodies, colliders and joints for <paramref name="bones"/>. <paramref name="nextBone"/> sizes each
    /// capsule; <paramref name="limitsOf"/> supplies each joint's swing/twist envelope. The connected body is the
    /// nearest ancestor that is itself a bone, which bridges any unmapped transforms between them.
    /// </summary>
    private static IReadOnlyList<GameObject> Build(
        List<GameObject> bones,
        Options settings,
        Func<GameObject, GameObject?> nextBone,
        Func<GameObject, (float Swing1, float Swing2, float LowTwist, float HighTwist)> limitsOf)
    {
        // Bone lengths drive both the capsule size and the mass share. A leaf borrows its parent's segment length.
        Dictionary<GameObject, float> lengths = [];
        float totalLength = 0.0f;
        foreach (GameObject bone in bones)
        {
            float length = BoneLength(bone, nextBone);
            lengths[bone] = length;
            totalLength += length;
        }

        if (totalLength <= 1.0e-6f)
        {
            totalLength = 1.0f;
        }

        HashSet<GameObject> boneSet = [.. bones];

        foreach (GameObject bone in bones)
        {
            float length = lengths[bone];
            float radius = MathF.Max(settings.Thickness, 1.0e-3f);

            if (bone.GetComponent<RigidBody>() is null)
            {
                Vector3 midpoint = SegmentMidpoint(bone, nextBone);
                bone.AddComponent(new CapsuleCollider
                {
                    Radius = radius,
                    Height = MathF.Max(length, radius * 2.0f),
                    Center = bone.Transform.InverseTransformPoint(midpoint)
                });

                bone.AddComponent(new RigidBody
                {
                    Mass = MathF.Max(settings.TotalMass * (length / totalLength), 1.0e-3f)
                });
            }

            // A non-root bone is tied to its nearest ancestor bone at its own origin.
            if (NearestAncestor(bone, boneSet) is { } parentBone
                && bone.GetComponent<CharacterJoint>() is null)
            {
                Vector3 boneDirection = BoneDirection(bone, nextBone);
                Vector3 localAxis = Vector3.Transform(
                    boneDirection,
                    Quaternion.Conjugate(bone.Transform.WorldRotation));
                (float swing1, float swing2, float lowTwist, float highTwist) = limitsOf(bone);

                bone.AddComponent(new CharacterJoint
                {
                    ConnectedBody = parentBone.GetComponent<RigidBody>(),
                    Anchor = Vector3.Zero,
                    AutoConfigureConnectedAnchor = true,
                    Axis = localAxis,
                    Swing1Limit = swing1,
                    Swing2Limit = swing2,
                    LowTwistLimit = lowTwist,
                    HighTwistLimit = highTwist,
                    EnableCollision = settings.EnableCollision
                });
            }
        }

        return bones;
    }

    /// <summary>
    /// The swing/twist envelope of one humanoid bone, read from the avatar's muscle ranges. Muscle units are
    /// quarter-turns (<see cref="MuscleSpace.QuarterTurn"/>), so a range end multiplies by 90 to become degrees.
    /// Swing DoFs feed a symmetric cone; the twist DoF feeds the low/high twist bounds. A bone with no muscle of a
    /// kind falls back to <paramref name="settings"/>.
    /// </summary>
    private static (float Swing1, float Swing2, float LowTwist, float HighTwist) LimitsFor(
        Avatar avatar, HumanBodyBones bone, Options settings)
    {
        float swing1 = settings.SwingLimit;
        float swing2 = settings.SwingLimit;
        float lowTwist = settings.LowTwistLimit;
        float highTwist = settings.HighTwistLimit;

        int dofCount = HumanTrait.MuscleCountFor(bone);
        float maxSwing = 0.0f;
        bool hasSwing = false;

        for (int dof = 0; dof < dofCount; dof++)
        {
            int muscle = HumanTrait.MuscleFromBone(bone, dof);
            if (muscle < 0)
            {
                continue;
            }

            avatar.GetMuscleRange(muscle, out float min, out float max);

            if (IsTwist(bone, dof, dofCount))
            {
                lowTwist = Math.Clamp(min * 90.0f, -180.0f, 180.0f);
                highTwist = Math.Clamp(max * 90.0f, -180.0f, 180.0f);
            }
            else
            {
                float extent = MathF.Max(MathF.Abs(min), MathF.Abs(max)) * 90.0f;
                maxSwing = MathF.Max(maxSwing, extent);
                hasSwing = true;
            }
        }

        if (hasSwing)
        {
            swing1 = Math.Clamp(maxSwing, 0.0f, 180.0f);
            swing2 = swing1;
        }

        if (lowTwist > highTwist)
        {
            (lowTwist, highTwist) = (highTwist, lowTwist);
        }

        return (swing1, swing2, lowTwist, highTwist);
    }

    /// <summary>
    /// Whether a bone's DoF is its twist. Three-DoF bones twist on their last DoF; the two-DoF knees, elbows and
    /// feet twist on their second; every other two-DoF bone (hands, shoulders, eyes, jaw) swings on both.
    /// </summary>
    private static bool IsTwist(HumanBodyBones bone, int dof, int dofCount)
    {
        if (dofCount == 3)
        {
            return dof == 2;
        }

        return bone is HumanBodyBones.LeftLowerLeg or HumanBodyBones.RightLowerLeg
            or HumanBodyBones.LeftLowerArm or HumanBodyBones.RightLowerArm
            or HumanBodyBones.LeftFoot or HumanBodyBones.RightFoot
            ? dof == 1
            : false;
    }

    /// <summary>
    /// Resolves an avatar bone path (e.g. <c>"Hips/Spine/Chest"</c>) to a live object under <paramref name="root"/>.
    /// The first segment may be the root itself or any descendant; the rest walk direct children by name.
    /// </summary>
    private static GameObject? ResolveBone(GameObject root, string path)
    {
        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        Transform? current = root.Name == segments[0] ? root.Transform : FindDescendant(root.Transform, segments[0]);
        if (current is null)
        {
            return null;
        }

        for (int i = 1; i < segments.Length; i++)
        {
            Transform? next = null;
            foreach (Transform child in current.Children)
            {
                if (child.GameObject.Name == segments[i])
                {
                    next = child;
                    break;
                }
            }

            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current.GameObject;
    }

    private static Transform? FindDescendant(Transform root, string name)
    {
        Queue<Transform> pending = new();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            Transform current = pending.Dequeue();
            if (current.GameObject.Name == name)
            {
                return current;
            }

            foreach (Transform child in current.Children)
            {
                pending.Enqueue(child);
            }
        }

        return null;
    }

    private static void Collect(GameObject bone, List<GameObject> bones)
    {
        bones.Add(bone);
        foreach (Transform child in bone.Transform.Children)
        {
            Collect(child.GameObject, bones);
        }
    }

    private static GameObject? FirstChildBone(GameObject bone) =>
        bone.Transform.Children.Count > 0 ? bone.Transform.Children[0].GameObject : null;

    /// <summary>The nearest descendant that is itself a bone, breadth-first — the next segment of an avatar limb.</summary>
    private static GameObject? NearestDescendant(GameObject bone, HashSet<GameObject> included)
    {
        Queue<Transform> pending = new();
        foreach (Transform child in bone.Transform.Children)
        {
            pending.Enqueue(child);
        }

        while (pending.Count > 0)
        {
            Transform current = pending.Dequeue();
            if (included.Contains(current.GameObject))
            {
                return current.GameObject;
            }

            foreach (Transform child in current.Children)
            {
                pending.Enqueue(child);
            }
        }

        return null;
    }

    /// <summary>The nearest ancestor that is itself a bone, or null for the root.</summary>
    private static GameObject? NearestAncestor(GameObject bone, HashSet<GameObject> boneSet)
    {
        Transform? parent = bone.Transform.Parent;
        while (parent is not null)
        {
            if (boneSet.Contains(parent.GameObject))
            {
                return parent.GameObject;
            }

            parent = parent.Parent;
        }

        return null;
    }

    private static float BoneLength(GameObject bone, Func<GameObject, GameObject?> nextBone)
    {
        if (nextBone(bone) is { } child)
        {
            return Vector3.Distance(bone.Transform.WorldPosition, child.Transform.WorldPosition);
        }

        if (bone.Transform.Parent is { } parent)
        {
            return Vector3.Distance(bone.Transform.WorldPosition, parent.GameObject.Transform.WorldPosition);
        }

        return 0.2f;
    }

    private static Vector3 BoneDirection(GameObject bone, Func<GameObject, GameObject?> nextBone)
    {
        if (nextBone(bone) is { } child)
        {
            Vector3 direction = child.Transform.WorldPosition - bone.Transform.WorldPosition;
            if (direction.LengthSquared() > 1.0e-8f)
            {
                return Vector3.Normalize(direction);
            }
        }

        if (bone.Transform.Parent is { } parent)
        {
            Vector3 direction = bone.Transform.WorldPosition - parent.GameObject.Transform.WorldPosition;
            if (direction.LengthSquared() > 1.0e-8f)
            {
                return Vector3.Normalize(direction);
            }
        }

        return Vector3.UnitY;
    }

    private static Vector3 SegmentMidpoint(GameObject bone, Func<GameObject, GameObject?> nextBone)
    {
        if (nextBone(bone) is { } child)
        {
            return (bone.Transform.WorldPosition + child.Transform.WorldPosition) * 0.5f;
        }

        return bone.Transform.WorldPosition;
    }
}
