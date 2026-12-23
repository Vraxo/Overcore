using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The Lootopia character rig as a component: imports the bundled UAL mannequin
/// (<see cref="ModelPath"/>, CC0 — see the template's UAL-NOTICE), builds the locomotion
/// <see cref="BlendTree2D"/> controller and the <c>RigBuilder</c> aim rig ported from
/// Lootopia's <c>aim.ts</c> (docs/rigging.md §5), and drives both from whatever actor driver
/// shares the object — a <see cref="LootopiaPlayerController"/> (velocity/sector/aim
/// readouts + camera aim direction), a <see cref="LootopiaBotController"/> (its sector,
/// speed and blackboard aim angles), or neither, in which case a
/// <see cref="LootopiaRemoteAvatar"/> owns the Animator parameters and this rig only poses
/// the aim floor ahead of facing. On a successful import the builder's capsule
/// <c>Body</c>/<c>Gun</c> children are hidden; if the model cannot be imported they stay —
/// the capsule remains the honest fallback body.
/// </summary>
/// <remarks>
/// This is the rig the unified Lootopia template wears: the island scene's Player carries
/// the builder + controller + this component, replacing the capsule the builder spawns.
/// The aim fractions and support-arm solve are aim.ts's numbers verbatim (see the constants
/// below); docs/rigging.md §5 is the recipe this component implements once, so every avatar
/// (player, bot, remote template) can share it instead of re-deriving it per template.
/// </remarks>
public sealed class LootopiaRiggedAvatar : Script, Netcode.IClientOnly
{
    /// <summary>Model to import in <see cref="Start"/>, relative to the project root (or absolute).</summary>
    public string ModelPath { get; set; } = "Assets/ual-mannequin.glb";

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

    private const float WalkSpeedThreshold = 0.3f;
    private const float RingSpeed = 8f;
    private const float HipAimFloor = 0.35f;

    private Animator? _animator;
    private GameObject? _aimTarget;
    private GameObject? _foregripTarget;
    private GameObject? _aimHint;
    private GameObject? _rightHand;
    private GameObject? _leftElbow;
    private readonly List<(MultiAimConstraint Aim, float Fraction)> _aims = [];
    private TwoBoneIKConstraint? _supportArm;

    private LootopiaPlayerController? _player;
    private LootopiaBotController? _bot;
    private AIController? _ai;
    private AIAimTarget? _aimComponent;
    private bool _built;
    private bool _capsuleHidden;
    private float _aimAmount = HipAimFloor;

    /// <summary>True once the mannequin imported and the locomotion + aim rig were built.</summary>
    [HideInInspector]
    public bool IsRigged => _built;

    public override void Start()
    {
        base.Start();
        ResolveDrivers();

        ImportedModel? model = null;
        try
        {
            model = ModelImporter.Import(ModelPath);
        }
        catch (Exception)
        {
            // Missing/unreadable model: stay unrigged and keep the capsule body (the fallback).
            model = null;
        }

        if (model is null || GameObject is null)
        {
            return;
        }

        foreach (GameObject root in model.Roots)
        {
            root.Transform.SetParent(Transform, worldPositionStays: false);
        }

        BuildLocomotion(model);
        BuildAimRig();
        _built = true;
        _capsuleHidden = HideCapsuleBody();
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (!_built)
        {
            return;
        }

        ResolveDrivers();
        if (!_capsuleHidden)
        {
            // The island builder's Start may run after ours; retry until its capsule exists to hide.
            _capsuleHidden = HideCapsuleBody();
        }

        if (_animator is null || _aimTarget is null)
        {
            return;
        }

        // An AIAimTarget on this object owns the aim marker (and its damped direction);
        // adopt its marker instead of fighting it for the same job.
        bool markerOwnedExternally = false;
        if (_aimComponent is not null && _aimComponent.AimTarget is { } componentMarker)
        {
            _aimTarget = componentMarker;
            markerOwnedExternally = true;
        }

        // --- driver readouts -------------------------------------------------
        Vector3 aimDirection = Transform.Forward;
        bool aiming = false;
        if (_player is not null)
        {
            Vector3 velocity = _player.CurrentVelocity;
            float speed = MathF.Sqrt((velocity.X * velocity.X) + (velocity.Z * velocity.Z));
            float magnitude = speed > WalkSpeedThreshold ? Math.Clamp(speed / RingSpeed, 0f, 1f) : 0f;
            Vector3 facing = Transform.Forward;
            float yaw = MathF.Atan2(facing.X, facing.Z);
            int sector = LootopiaAngles.SectorFromVelocity(velocity.X, velocity.Z, yaw);
            (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(sector);
            _animator.SetFloat("MoveX", directionX * magnitude, 0.12f, deltaTime);
            _animator.SetFloat("MoveY", directionY * magnitude, 0.12f, deltaTime);
            _animator.SetBool("Aiming", _player.IsAimingNow);
            _animator.SetBool("Crouched", _player.IsCrouchedNow);
            _animator.SetBool("Sliding", _player.IsSlidingNow);
            _animator.SetBool("Airborne", _player.IsAirborneNow);

            aiming = _player.IsAimingNow;
            if (_player.CurrentAimDirection.LengthSquared() > 1e-8f)
            {
                aimDirection = Vector3.Normalize(_player.CurrentAimDirection);
            }
        }
        else if (_bot is not null)
        {
            // The bot publishes the same Animator ring from its own Update; writing the same
            // values here is harmless and keeps the rig correct when its Animator resolved
            // before this component added one.
            float magnitude = _bot.CurrentSpeed > WalkSpeedThreshold
                ? Math.Clamp(_bot.CurrentSpeed / RingSpeed, 0f, 1f)
                : 0f;
            (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(_bot.MoveSector);
            _animator.SetFloat("MoveX", directionX * magnitude, 0.12f, deltaTime);
            _animator.SetFloat("MoveY", directionY * magnitude, 0.12f, deltaTime);
            _animator.SetBool("Aiming", _bot.IsAiming);

            aiming = _bot.IsAiming;
            if (_aimComponent is not null && _aimComponent.AimDirection.LengthSquared() > 1e-8f)
            {
                // The AIAimTarget already damped the blackboard yaw/pitch into a direction
                // and parked the marker on it; aim the rig where it points.
                aiming = _aimComponent.IsAiming;
                aimDirection = Vector3.Normalize(_aimComponent.AimDirection);
            }
            else if (_ai is not null && _ai.Blackboard.Has("AimYaw"))
            {
                float yaw = _ai.Blackboard.GetFloat("AimYaw");
                float pitch = _ai.Blackboard.Has("AimPitch") ? _ai.Blackboard.GetFloat("AimPitch") : 0f;
                float cosPitch = MathF.Cos(pitch);
                aimDirection = new Vector3(
                    MathF.Sin(yaw) * cosPitch,
                    MathF.Sin(pitch),
                    MathF.Cos(yaw) * cosPitch);
            }
        }
        // No local driver: a LootopiaRemoteAvatar owns the Animator parameters; the rig
        // below still poses the hip-fire floor ahead of facing.

        // --- aim: full aim while aiming, hip play keeps the partial floor (aim.ts) ---
        float aimGoal = aiming ? 1f : HipAimFloor;
        float dt = MathF.Max(0f, deltaTime);
        _aimAmount += (aimGoal - _aimAmount) * MathF.Min(1f, dt * 8f);

        if (!markerOwnedExternally)
        {
            Vector3 chest = Transform.WorldPosition + new Vector3(0f, 1.45f, 0f);
            _aimTarget.Transform.WorldPosition = chest + (aimDirection * 8f);
        }

        foreach ((MultiAimConstraint aim, float fraction) in _aims)
        {
            aim.Weight = fraction * _aimAmount;
        }

        // The support hand goes to the weapon's forend: 0.2 m ahead of the grip along the
        // aim, dropped 0.045 m below it (aim.ts), with the elbow poled down and back.
        if (_supportArm is not null && _rightHand is not null && _foregripTarget is not null && _aimHint is not null)
        {
            Vector3 gunUpRaw = Vector3.UnitY - (aimDirection * aimDirection.Y);
            Vector3 gunUp = gunUpRaw.LengthSquared() > 1e-6f ? Vector3.Normalize(gunUpRaw) : Vector3.UnitY;
            _foregripTarget.Transform.WorldPosition =
                _rightHand.Transform.WorldPosition + (aimDirection * 0.2f) - (gunUp * 0.045f);
            if (_leftElbow is not null)
            {
                Vector3 pole = Vector3.Normalize(-Vector3.UnitY - (aimDirection * 0.35f));
                _aimHint.Transform.WorldPosition = _leftElbow.Transform.WorldPosition + (pole * 0.5f);
            }

            _supportArm.Weight = _aimAmount;
        }
    }

    private void ResolveDrivers()
    {
        _player ??= GameObject?.GetComponent<LootopiaPlayerController>();
        _bot ??= GameObject?.GetComponent<LootopiaBotController>();
        _ai ??= GameObject?.GetComponent<AIController>();
        _aimComponent ??= GameObject?.GetComponent<AIAimTarget>();
    }

    /// <summary>Hides the island builder's capsule Body/Gun children once the mannequin is in place.
    /// Returns true only once the Body was found (the builder may Start after this component).</summary>
    private bool HideCapsuleBody()
    {
        if (GameObject is null)
        {
            return false;
        }

        bool foundBody = false;
        foreach (Transform child in Transform.Children)
        {
            if (child.GameObject is not { } childObject)
            {
                continue;
            }
            if ((childObject.Name == "Body" || childObject.Name == "Gun")
                && childObject.GetComponent<MeshRenderer>() is not null)
            {
                // The model roots are parented by bone names, never "Body"/"Gun", so this
                // only ever matches the builder's capsule kit.
                foundBody |= childObject.Name == "Body";
                childObject.SetActive(false);
            }
        }

        return foundBody;
    }

    /// <summary>
    /// The locomotion controller as data: two float parameters, the four pose-flag bools, and one state whose motion is a
    /// freeform-directional 2D blend tree over the UAL walk ring (docs/animation.md §4.3 — the
    /// same ring <see cref="LootopiaRemoteAvatar"/> drives for peers). Clips absent from the
    /// import are skipped rather than fatal.
    /// </summary>
    private void BuildLocomotion(ImportedModel model)
    {
        AnimatorController controller = new();
        AnimatorParameter moveX = controller.AddParameter("MoveX", AnimatorParameterType.Float);
        AnimatorParameter moveY = controller.AddParameter("MoveY", AnimatorParameterType.Float);
        // The pose flags the drivers publish (see Update): declared so transitions can
        // consume them, matching what LootopiaRemoteAvatar writes for peers.
        controller.AddParameter("Aiming", AnimatorParameterType.Bool);
        controller.AddParameter("Crouched", AnimatorParameterType.Bool);
        controller.AddParameter("Sliding", AnimatorParameterType.Bool);
        controller.AddParameter("Airborne", AnimatorParameterType.Bool);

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

        _animator = GameObject!.AddComponent<Animator>();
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
        RigBuilder builder = GameObject!.AddComponent<RigBuilder>();
        builder.Iterations = 3;

        _aimTarget = GameObject.Find("AimTarget") ?? MakeMarker("AimTarget");

        foreach ((string boneName, float fraction) in AimBones)
        {
            GameObject? bone = FindBone(Transform, boneName);
            if (bone is null)
            {
                continue;
            }

            MultiAimConstraint aim = GameObject.AddComponent<MultiAimConstraint>();
            aim.DrivenBone = bone;
            aim.Target = _aimTarget;
            aim.Weight = fraction * _aimAmount;
            _aims.Add((aim, fraction));
        }

        _rightHand = FindBone(Transform, "hand_r");
        _leftElbow = FindBone(Transform, "lowerarm_l");

        GameObject? leftArm = FindBone(Transform, "upperarm_l");
        GameObject? leftHand = FindBone(Transform, "hand_l");
        _foregripTarget = MakeMarker("ForegripTarget");
        _aimHint = MakeMarker("AimHint");
        if (leftArm is not null && _leftElbow is not null && leftHand is not null)
        {
            _supportArm = GameObject.AddComponent<TwoBoneIKConstraint>();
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
        marker.Transform.SetParent(Transform, worldPositionStays: false);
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
