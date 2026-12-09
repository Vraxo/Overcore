using Overcore.Animation;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Components;

public partial class Animator
{
    /// <summary>Records where an IK goal should end up. §8's solvers chase it; until then nothing does.</summary>
    public void SetIKPosition(AvatarIKGoal goal, Vector3 position) =>
        _ikGoals[goal] = State(goal) with { Position = position };

    /// <summary>The recorded position of an IK goal.</summary>
    public Vector3 GetIKPosition(AvatarIKGoal goal) => State(goal).Position;

    /// <summary>Records the orientation an IK goal should take.</summary>
    public void SetIKRotation(AvatarIKGoal goal, Quaternion rotation) =>
        _ikGoals[goal] = State(goal) with { Rotation = rotation };

    /// <summary>The recorded rotation of an IK goal.</summary>
    public Quaternion GetIKRotation(AvatarIKGoal goal) => State(goal).Rotation;

    /// <summary>How much of the goal reaches the limb: one full, zero none.</summary>
    public void SetIKPositionWeight(AvatarIKGoal goal, float weight) =>
        _ikGoals[goal] = State(goal) with { PositionWeight = Math.Clamp(weight, 0f, 1f) };

    /// <summary>The recorded position weight of an IK goal.</summary>
    public float GetIKPositionWeight(AvatarIKGoal goal) => State(goal).PositionWeight;

    /// <summary>How much of the goal rotation reaches the limb.</summary>
    public void SetIKRotationWeight(AvatarIKGoal goal, float weight) =>
        _ikGoals[goal] = State(goal) with { RotationWeight = Math.Clamp(weight, 0f, 1f) };

    /// <summary>The recorded rotation weight of an IK goal.</summary>
    public float GetIKRotationWeight(AvatarIKGoal goal) => State(goal).RotationWeight;

    /// <summary>Records a bend hint for a limb's pole vector — where the knee or elbow points.</summary>
    public void SetIKHintPosition(AvatarIKHint hint, Vector3 position) =>
        _ikHints[hint] = _ikHints.TryGetValue(hint, out IKHintState state) ? state with { Position = position } : new IKHintState(position, 0f);

    /// <summary>The recorded position of an IK hint.</summary>
    public Vector3 GetIKHintPosition(AvatarIKHint hint) =>
        _ikHints.TryGetValue(hint, out IKHintState state) ? state.Position : Vector3.Zero;

    /// <summary>How much of the hint steers the limb's bend.</summary>
    public void SetIKHintPositionWeight(AvatarIKHint hint, float weight) =>
        _ikHints[hint] = (_ikHints.TryGetValue(hint, out IKHintState state) ? state : new IKHintState(Vector3.Zero, 0f))
            with { Weight = Math.Clamp(weight, 0f, 1f) };

    /// <summary>The recorded weight of an IK hint.</summary>
    public float GetIKHintPositionWeight(AvatarIKHint hint) =>
        _ikHints.TryGetValue(hint, out IKHintState state) ? state.Weight : 0f;

    private IKGoalState State(AvatarIKGoal goal) =>
        _ikGoals.TryGetValue(goal, out IKGoalState state) ? state : new IKGoalState(Vector3.Zero, Quaternion.Identity, 0f, 0f);

    // ---------------------------------------------------------------- foot planting and motion warping (§8)

    /// <summary>
    /// Locks a foot to the world — what foot-planting plugins sell per seat. The foot holds its planted world
    /// point while the root travels, the ground under it is raycast at plant time, and the pelvis drops with the
    /// terrain so the leg keeps its bend (<c>docs/avatar.md</c> §8).
    /// </summary>
    public void PlantFoot(AvatarIKGoal foot)
    {
        if (Avatar is not { } avatar || !TryGetGoalChain(avatar, foot, out _, out _, out Transform end))
        {
            return;
        }

        Vector3 position = end.WorldPosition;

        if (Physics.Raycast(position + Vector3.UnitY, -Vector3.UnitY, out RaycastHit hit, 2f))
        {
            position = new Vector3(position.X, hit.Point.Y, position.Z);
        }

        _plantedFeet[foot] = new PlantedFoot(position);
    }

    /// <summary>Releases a planted foot; the clip drives it again.</summary>
    public void UnplantFoot(AvatarIKGoal foot) => _plantedFeet.Remove(foot);

    /// <summary>Whether a foot is currently planted.</summary>
    public bool IsFootPlanted(AvatarIKGoal foot) => _plantedFeet.ContainsKey(foot);

    /// <summary>
    /// Scales and steers the root motion toward a world target over a window — the ledge grab, the rail hop.
    /// The clip keeps its authored timing; the delivered travel becomes the straight line to the target,
    /// prorated so the object lands exactly as the window closes. The translation channel only — the
    /// body-facing delta passes through, and so does a script's own handling of the warped delta.
    /// </summary>
    public void WarpRootMotion(Vector3 target, float overSeconds)
    {
        _warpTarget = target;
        _warpRemaining = overSeconds > 0f && float.IsFinite(overSeconds) ? overSeconds : 0f;
    }

    /// <summary>Cancels a motion warp; the root motion goes back to the clip's own travel.</summary>
    public void ClearMotionWarp() => _warpRemaining = 0f;

    /// <summary>Whether a motion warp is running.</summary>
    public bool IsWarpingRootMotion => _warpRemaining > 0f;

    // ---------------------------------------------------------------- the IK pass

    /// <summary>
    /// The IK pass on the written pose: planted feet drop the pelvis to the terrain and hold their world point
    /// through the leg solve, each weighted goal chases its target through its two-bone chain, the end bones
    /// take their goal rotations, and the twist fields split each limb's roll down its bones.
    /// </summary>
    private void ApplyIKPass()
    {
        if (Avatar is not { } avatar)
        {
            return;
        }

        CaptureIKFrame(avatar);
        DropPelvisToPlantedFeet(avatar);

        foreach (AvatarIKGoal goal in Enum.GetValues<AvatarIKGoal>())
        {
            IKGoalState state = GoalStateFor(goal);

            if (state.PositionWeight <= 0f && state.RotationWeight <= 0f)
            {
                continue;
            }

            if (!TryGetGoalChain(avatar, goal, out Transform upper, out Transform lower, out Transform end))
            {
                continue;
            }

            if (state.PositionWeight > 0f)
            {
                Vector3 target = Vector3.Lerp(end.WorldPosition, state.Position, Math.Clamp(state.PositionWeight, 0f, 1f));
                Vector3? hint = HintFor(goal);

                TwoBoneIKSolution solution = TwoBoneIK.Solve(
                    upper.WorldPosition,
                    lower.WorldPosition,
                    end.WorldPosition,
                    target,
                    hint,
                    StretchFor(avatar, goal));

                // Stretch owns the chain bones' scale while the pass runs — set absolutely, so it never
                // compounds across frames.
                float scale = MathF.Max(solution.Scale, 1f);
                upper.Scale = Vector3.One * scale;
                lower.Scale = Vector3.One * scale;

                RotateTo(upper, lower.WorldPosition, solution.MidPosition);
                RotateTo(lower, end.WorldPosition, target);
            }

            if (state.RotationWeight > 0f)
            {
                end.WorldRotation = Quaternion.Slerp(
                    end.WorldRotation,
                    state.Rotation,
                    Math.Clamp(state.RotationWeight, 0f, 1f));
            }
        }

        DistributeTwist(avatar);
        ApplyFeetSpacing(avatar);
    }

    /// <summary>The goal state, with a planted foot's world lock standing in for whatever the goal held.</summary>
    private IKGoalState GoalStateFor(AvatarIKGoal goal)
    {
        IKGoalState state = State(goal);

        if (_plantedFeet.TryGetValue(goal, out PlantedFoot planted))
        {
            state = state with { Position = planted.Position, PositionWeight = 1f };
        }

        return state;
    }

    /// <summary>
    /// Records the skeleton as the pass found it. The pass lives for its frame and the animation re-evaluates
    /// over it next frame — Mecanim's post-process semantics — so its writes must never feed the baseline.
    /// </summary>
    private void CaptureIKFrame(Avatar avatar)
    {
        _ikFrameBones.Clear();

        foreach (HumanBodyBones bone in Enum.GetValues<HumanBodyBones>())
        {
            if (avatar.TryGetSkeletonPath(bone, out string path)
                && AnimationPose.Resolve(Transform, path) is { } transform)
            {
                _ikFrameBones.Add(new IKFrameBone(transform, transform.Position, transform.Rotation, transform.Scale));
            }
        }
    }

    /// <summary>Hands the skeleton back to the animation: every bone last frame's pass touched, as it found it.</summary>
    private void RestoreIKFrame()
    {
        foreach (IKFrameBone saved in _ikFrameBones)
        {
            saved.Bone.Position = saved.Position;
            saved.Bone.Rotation = saved.Rotation;
            saved.Bone.Scale = saved.Scale;
        }

        _ikFrameBones.Clear();
    }

    /// <summary>The weighted hint steering a goal's bend plane, when its script set one.</summary>
    private Vector3? HintFor(AvatarIKGoal goal)
    {
        AvatarIKHint hint = goal switch
        {
            AvatarIKGoal.LeftFoot => AvatarIKHint.LeftKnee,
            AvatarIKGoal.RightFoot => AvatarIKHint.RightKnee,
            AvatarIKGoal.LeftHand => AvatarIKHint.LeftElbow,
            _ => AvatarIKHint.RightElbow,
        };

        return _ikHints.TryGetValue(hint, out IKHintState state) && state.Weight > 0f ? state.Position : null;
    }

    /// <summary>The limb's stretch budget: how far past its bones it may grow to reach (§8).</summary>
    private static float StretchFor(Avatar avatar, AvatarIKGoal goal) => goal switch
    {
        AvatarIKGoal.LeftFoot or AvatarIKGoal.RightFoot => MathF.Max(avatar.Description.LegStretch, 0f),
        _ => MathF.Max(avatar.Description.ArmStretch, 0f),
    };

    /// <summary>Planted feet stand lower than the clip wanted: the pelvis follows the terrain down to them.</summary>
    private void DropPelvisToPlantedFeet(Avatar avatar)
    {
        if (_plantedFeet.Count == 0)
        {
            return;
        }

        float drop = 0f;

        foreach ((AvatarIKGoal foot, PlantedFoot planted) in _plantedFeet)
        {
            if (!TryGetGoalChain(avatar, foot, out _, out _, out Transform end))
            {
                continue;
            }

            drop = MathF.Max(drop, end.WorldPosition.Y - planted.Position.Y);
        }

        if (drop > 0f
            && avatar.TryGetSkeletonPath(HumanBodyBones.Hips, out string hipsPath)
            && AnimationPose.Resolve(Transform, hipsPath) is { } hips)
        {
            hips.WorldPosition -= Vector3.UnitY * drop;
        }
    }

    /// <summary>The three transforms of a goal's limb chain: shoulder/hip, elbow/knee, hand/foot.</summary>
    private bool TryGetGoalChain(Avatar avatar, AvatarIKGoal goal, out Transform upper, out Transform lower, out Transform end)
    {
        (HumanBodyBones upperBone, HumanBodyBones lowerBone, HumanBodyBones endBone) = goal switch
        {
            AvatarIKGoal.LeftFoot => (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            AvatarIKGoal.RightFoot => (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
            AvatarIKGoal.LeftHand => (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            _ => (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
        };

        upper = null!;
        lower = null!;
        end = null!;

        if (!avatar.TryGetSkeletonPath(upperBone, out string upperPath)
            || !avatar.TryGetSkeletonPath(lowerBone, out string lowerPath)
            || !avatar.TryGetSkeletonPath(endBone, out string endPath))
        {
            return false;
        }

        upper = AnimationPose.Resolve(Transform, upperPath)!;
        lower = AnimationPose.Resolve(Transform, lowerPath)!;
        end = AnimationPose.Resolve(Transform, endPath)!;

        return upper is not null && lower is not null && end is not null;
    }

    /// <summary>Turns a bone so the point it already carries lands on the point it should.</summary>
    private static void RotateTo(Transform bone, Vector3 fromPoint, Vector3 toPoint)
    {
        Vector3 from = fromPoint - bone.WorldPosition;
        Vector3 to = toPoint - bone.WorldPosition;

        if (from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f)
        {
            return;
        }

        bone.WorldRotation = Quaternion.Multiply(RotationBetween(from, to), bone.WorldRotation);
    }

    /// <summary>The smallest rotation that carries one direction onto another.</summary>
    private static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        Vector3 a = Vector3.Normalize(from);
        Vector3 b = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);

        if (dot > 1f - 1e-7f)
        {
            return Quaternion.Identity;
        }

        if (dot < -1f + 1e-7f)
        {
            Vector3 axis = Vector3.Normalize(Vector3.Cross(a, MathF.Abs(a.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));

            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, b)), MathF.Acos(dot));
    }

    /// <summary>Splits every limb's roll down its bones by the description's twist fields (§8).</summary>
    private void DistributeTwist(Avatar avatar)
    {
        HumanDescription description = avatar.Description;

        DistributeTwist(avatar, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, description.UpperArmTwist);
        DistributeTwist(avatar, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, description.LowerArmTwist);
        DistributeTwist(avatar, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, description.UpperArmTwist);
        DistributeTwist(avatar, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, description.LowerArmTwist);
        DistributeTwist(avatar, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, description.UpperLegTwist);
        DistributeTwist(avatar, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, description.LowerLegTwist);
        DistributeTwist(avatar, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, description.UpperLegTwist);
        DistributeTwist(avatar, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, description.LowerLegTwist);
    }

    /// <summary>Hands <paramref name="fraction"/> of the donor's axial roll down to the receiver.</summary>
    private void DistributeTwist(Avatar avatar, HumanBodyBones donorBone, HumanBodyBones receiverBone, float fraction)
    {
        if (fraction <= 0f
            || !avatar.TryGetSkeletonPath(donorBone, out string donorPath)
            || !avatar.TryGetSkeletonPath(receiverBone, out string receiverPath)
            || AnimationPose.Resolve(Transform, donorPath) is not { } donor
            || AnimationPose.Resolve(Transform, receiverPath) is not { } receiver)
        {
            return;
        }

        Vector3 axis = receiver.Position;

        if (axis.LengthSquared() < 1e-12f)
        {
            return;
        }

        // The twist is the deviation from the T-pose's roll about the limb line, so a rig whose bones sit at odd
        // T-pose angles distributes exactly the animation's twist.
        Quaternion tPose = avatar.Description.Skeleton[avatar.GetSkeletonIndex(donorBone)].Rotation;
        Quaternion delta = Quaternion.Multiply(donor.Rotation, Quaternion.Conjugate(tPose));
        TwistDistribution.Split(delta, axis, fraction, out Quaternion keep, out Quaternion passed);

        donor.Rotation = Quaternion.Normalize(Quaternion.Multiply(keep, tPose));
        receiver.Rotation = Quaternion.Normalize(Quaternion.Multiply(passed, receiver.Rotation));
    }

    /// <summary>Separates the feet along the pelvis's own right by the description's <c>FeetSpacing</c> (§8).</summary>
    private void ApplyFeetSpacing(Avatar avatar)
    {
        float spacing = avatar.Description.FeetSpacing;

        if (spacing == 0f
            || !avatar.TryGetSkeletonPath(HumanBodyBones.Hips, out string hipsPath)
            || !avatar.TryGetSkeletonPath(HumanBodyBones.LeftFoot, out string leftPath)
            || !avatar.TryGetSkeletonPath(HumanBodyBones.RightFoot, out string rightPath)
            || AnimationPose.Resolve(Transform, hipsPath) is not { } hips
            || AnimationPose.Resolve(Transform, leftPath) is not { } leftFoot
            || AnimationPose.Resolve(Transform, rightPath) is not { } rightFoot)
        {
            return;
        }

        Vector3 right = Vector3.Transform(Vector3.UnitX, hips.WorldRotation);
        leftFoot.WorldPosition += right * (spacing * 0.5f);
        rightFoot.WorldPosition -= right * (spacing * 0.5f);
    }
}
