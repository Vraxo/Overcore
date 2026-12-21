// LootopiaRigPrototype.cs — a character rig ported from Lootopia's aim.ts/movement.ts:
// the UAL mannequin imported at runtime, an AnimatorController whose locomotion state is a
// freeform-directional BlendTree2D over the eight UAL directional walk clips, and a
// RigBuilder aim rig (docs/rigging.md) that bends the spine, neck, head and weapon arm
// toward the AimTarget object, with the support arm solved onto the weapon's forend.
//
// Controls: WASD move (character-relative), Q/E turn, hold Right Mouse to aim, R/F pitch
// the aim, Shift hustles. The scene's AimTarget marker shows where the rig is aiming.

using Overcore;
using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using System;
using System.Collections.Generic;
using System.Numerics;

public class LootopiaRigPrototype : Script
{
    private const string ModelPath = "Assets/ual-mannequin.glb";

    // Lootopia's aim fractions (aim.ts): most of the correction goes through the spine,
    // which carries both shoulders and the grip together; the weapon arm contributes the
    // remainder. Applied for three passes by the RigBuilder (Iterations below).
    private static readonly (string Bone, float Fraction)[] AimBones =
    [
        ("spine_02", 0.50f),
        ("spine_03", 0.50f),
        ("neck_01", 0.04f),
        ("Head", 0.05f),
        ("upperarm_r", 0.18f),
        ("lowerarm_r", 0.10f),
        ("hand_r", 0.15f),
    ];

    // The eight-way directional walk ring (UAL2 clips grafted into the mannequin), plus the
    // idle parked at the origin for a zero MoveX/MoveY input.
    private static readonly (string Clip, float X, float Y)[] LocomotionRing =
    [
        ("Idle_Loop", 0f, 0f),
        ("Walk_Loop", 0f, 1f),
        ("Walk_Fwd_L_Loop", -0.7071f, 0.7071f),
        ("Walk_L_Loop", -1f, 0f),
        ("Walk_Bwd_L_Loop", -0.7071f, -0.7071f),
        ("Walk_Bwd_Loop", 0f, -1f),
        ("Walk_Bwd_R_Loop", 0.7071f, -0.7071f),
        ("Walk_R_Loop", 1f, 0f),
        ("Walk_Fwd_R_Loop", 0.7071f, 0.7071f),
    ];

    private Animator? _animator;
    private GameObject? _aimTarget;
    private GameObject? _foregripTarget;
    private GameObject? _aimHint;
    private GameObject? _rightHand;
    private GameObject? _leftElbow;
    private readonly List<(MultiAimConstraint Aim, float Fraction)> _aims = [];
    private TwoBoneIKConstraint? _supportArm;

    private float _yawDegrees;
    private float _pitchDegrees;
    private float _aimAmount = 0.35f;

    public override void Start()
    {
        ImportedModel? model = ModelImporter.Import(ModelPath);
        if (model is null)
        {
            return;
        }

        foreach (GameObject root in model.Roots)
        {
            root.Transform.SetParent(transform, worldPositionStays: false);
        }

        BuildLocomotion(model);
        BuildAimRig();
    }

    public override void Update(float deltaTime)
    {
        if (_animator is null || _aimTarget is null)
        {
            return;
        }

        // --- locomotion: WASD in character space becomes the blend tree's (MoveX, MoveY) ---
        float strafe = (Input.IsKeyDown(Key.D) ? 1f : 0f) - (Input.IsKeyDown(Key.A) ? 1f : 0f);
        float forward = (Input.IsKeyDown(Key.W) ? 1f : 0f) - (Input.IsKeyDown(Key.S) ? 1f : 0f);
        Vector2 move = new(strafe, forward);
        if (move.LengthSquared() > 1f)
        {
            move = Vector2.Normalize(move);
        }

        _animator.SetFloat("MoveX", move.X, 0.12f, deltaTime);
        _animator.SetFloat("MoveY", move.Y, 0.12f, deltaTime);

        float turn = (Input.IsKeyDown(Key.E) ? 1f : 0f) - (Input.IsKeyDown(Key.Q) ? 1f : 0f);
        _yawDegrees += turn * 120f * deltaTime;
        transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _yawDegrees * MathF.PI / 180f);

        float speed = Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight) ? 2.6f : 1.4f;
        Vector3 velocity = transform.Right * move.X + transform.Forward * move.Y;
        transform.Position += velocity * (speed * deltaTime);

        // --- aim: hold RMB for full aim, hip play keeps a partial floor (aim.ts) ---
        float aimGoal = Input.IsMouseButtonDown(MouseButton.Right) ? 1f : 0.35f;
        _aimAmount += (aimGoal - _aimAmount) * MathF.Min(1f, deltaTime * 8f);

        float pitchInput = (Input.IsKeyDown(Key.R) ? 1f : 0f) - (Input.IsKeyDown(Key.F) ? 1f : 0f);
        _pitchDegrees = Math.Clamp(_pitchDegrees + pitchInput * 45f * deltaTime, -40f, 40f);

        Vector3 aimDirection = Vector3.Transform(
            transform.Forward,
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, -_pitchDegrees * MathF.PI / 180f));
        Vector3 chest = transform.WorldPosition + new Vector3(0f, 1.45f, 0f);
        _aimTarget.Transform.WorldPosition = chest + aimDirection * 8f;

        foreach ((MultiAimConstraint aim, float fraction) in _aims)
        {
            aim.Weight = fraction * _aimAmount;
        }

        // The support hand goes to the weapon's forend: 0.2 m ahead of the grip along the
        // aim, dropped 0.045 m below it (aim.ts), with the elbow poled down and back.
        if (_supportArm is not null && _rightHand is not null && _foregripTarget is not null && _aimHint is not null)
        {
            Vector3 gunUp = Vector3.Normalize(Vector3.UnitY - aimDirection * aimDirection.Y);
            _foregripTarget.Transform.WorldPosition =
                _rightHand.Transform.WorldPosition + aimDirection * 0.2f - gunUp * 0.045f;
            if (_leftElbow is not null)
            {
                Vector3 pole = Vector3.Normalize(-Vector3.UnitY - aimDirection * 0.35f);
                _aimHint.Transform.WorldPosition = _leftElbow.Transform.WorldPosition + pole * 0.5f;
            }

            _supportArm.Weight = _aimAmount;
        }
    }

    /// <summary>
    /// The controller as data: two float parameters and one state whose motion is a
    /// freeform-directional 2D blend tree over the UAL walk ring (the <c>BlendTree2D</c> in
    /// docs/animation.md §4.3). Clips absent from this import are skipped rather than fatal.
    /// </summary>
    private void BuildLocomotion(ImportedModel model)
    {
        AnimatorController controller = new();
        AnimatorParameter moveX = controller.AddParameter("MoveX", AnimatorParameterType.Float);
        AnimatorParameter moveY = controller.AddParameter("MoveY", AnimatorParameterType.Float);

        BlendTree2D tree = new(moveX.Hash, moveY.Hash, BlendTree2DType.FreeformDirectional2D);
        foreach ((string clipName, float x, float y) in LocomotionRing)
        {
            if (model.Clips.TryGetValue(clipName, out AnimationClip? clip))
            {
                clip.WrapMode = AnimationWrapMode.Loop;
                tree.Add(clip, x, y);
            }
        }

        AnimatorLayer layer = controller.AddLayer("Base");
        layer.AddState("Locomotion", tree);

        _animator = gameObject.AddComponent<Animator>();
        _animator.Controller = controller;
    }

    /// <summary>
    /// Lootopia's <c>applyAim</c> as a rig: one MultiAim per contributing bone at aim.ts's
    /// fractions, three builder passes, and a two-bone solve pinning the support hand to
    /// the forend. The builder snapshots and restores every driven bone around each
    /// frame's animation, exactly like aim.ts's undo maps.
    /// </summary>
    private void BuildAimRig()
    {
        RigBuilder builder = gameObject.AddComponent<RigBuilder>();
        builder.Iterations = 3;

        _aimTarget = GameObject.Find("AimTarget") ?? MakeMarker("AimTarget");

        foreach ((string boneName, float fraction) in AimBones)
        {
            GameObject? bone = FindBone(transform, boneName);
            if (bone is null)
            {
                continue;
            }

            MultiAimConstraint aim = gameObject.AddComponent<MultiAimConstraint>();
            aim.DrivenBone = bone;
            aim.Target = _aimTarget;
            aim.Weight = fraction * _aimAmount;
            _aims.Add((aim, fraction));
        }

        _rightHand = FindBone(transform, "hand_r");
        _leftElbow = FindBone(transform, "lowerarm_l");

        GameObject? leftArm = FindBone(transform, "upperarm_l");
        GameObject? leftHand = FindBone(transform, "hand_l");
        _foregripTarget = MakeMarker("ForegripTarget");
        _aimHint = MakeMarker("AimHint");
        if (leftArm is not null && _leftElbow is not null && leftHand is not null)
        {
            _supportArm = gameObject.AddComponent<TwoBoneIKConstraint>();
            _supportArm.RootBone = leftArm;
            _supportArm.MidBone = _leftElbow;
            _supportArm.EndBone = leftHand;
            _supportArm.Target = _foregripTarget;
            _supportArm.Hint = _aimHint;
            _supportArm.Weight = _aimAmount;
        }
    }

    private GameObject MakeMarker(string markerName)
    {
        GameObject marker = new(markerName);
        marker.Transform.SetParent(transform, worldPositionStays: false);
        return marker;
    }

    private static GameObject? FindBone(Transform root, string boneName)
    {
        if (root.GameObject?.Name == boneName)
        {
            return root.GameObject;
        }

        foreach (Transform child in root.Children)
        {
            GameObject? found = FindBone(child, boneName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
