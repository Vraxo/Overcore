using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// The Lootopia character as a component: imports the armed UAL character (<see cref="ModelPath"/> — the same
/// skinned model the browser build ships, CC0, see the template's UAL-NOTICE), builds one animator state per pose the
/// clip set carries (<see cref="LootopiaAvatarPoses"/>), and drives it from whatever actor driver shares the
/// object — a <see cref="LootopiaPlayerController"/> (velocity/sector/aim readouts), a
/// <see cref="LootopiaBotController"/> (its sector, speed and blackboard aim angles), a
/// <see cref="LootopiaRemoteActor"/> (another player, whose flags come from the server's snapshot and whose speed comes
/// from where their avatar has been drawn), or none of them, in which case something else owns the Animator parameters
/// and this rig only follows the clips. On a successful import the
/// builder's capsule <c>Body</c> is hidden and its <c>Gun</c> is re-parented to the model's <c>weapon_socket</c>; if
/// the model cannot be imported they stay — the capsule remains the honest fallback body.
/// </summary>
/// <remarks>
/// <para>
/// The model's clips bake the rifle hold: they were recorded with the arms re-posed onto the weapon by IK at build
/// time, so at run time the character only crossfades between clips and no bone is posed per frame. That is the
/// property being copied, and it is why <see cref="AimRig"/> is off by default here — the arms are already where the
/// aim rig would bend them, and running the IK on top would correct a pose that is not wrong.
/// </para>
/// <para>
/// <see cref="AimRig"/> stays for the other case: a rig whose clips are un-armed (the bundled
/// <c>Assets/ual-mannequin.glb</c>). There the arms hang where the mocap left them, and the aim rig ported from
/// Lootopia's <c>aim.ts</c> (docs/rigging.md §5) is what puts the hands on a weapon.
/// </para>
/// <para>
/// Each instance imports its own copy of the model. For a handful of players that is a hitch per join rather than a
/// problem, and one avatar's bones can never be driven by another's clips — which is the failure a shared rig would
/// produce, invisibly, the moment two players stood close together. The clips are addressed by bone path rather than
/// by bone, so sharing one parsed rig between avatars is possible and is the obvious next optimisation.
/// </para>
/// </remarks>
public sealed class LootopiaRiggedAvatar : Script, Netcode.IClientOnly
{
    /// <summary>Model to import in <see cref="Start"/>, relative to the project root (or absolute).</summary>
    public string ModelPath { get; set; } = "Assets/ual-armed.glb";

    /// <summary>
    /// Metres within which this avatar imports its model and puts it on, or zero to do it at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A character out of range keeps the builder's capsule body — the fallback — until the viewer comes close, and then
    /// imports under <see cref="LootopiaAvatarDressing.Budget"/>'s one-import-per-frame rule. Ten bots on a solo island
    /// would otherwise import four megabytes each in the first frame; the player's own body is always at distance zero,
    /// so this only ever defers somebody who cannot be seen clearly yet.
    /// </para>
    /// <para>
    /// With no camera in the scene — a dedicated server, or a test that builds an avatar to read its pose machine — there
    /// is no viewer to wait for, so the avatar dresses at once whatever this says.
    /// </para>
    /// </remarks>
    public float DressWithin { get; set; } = LootopiaAvatarDressing.DefaultDressWithin;

    /// <summary>
    /// Whether to build the aim rig — MultiAim bones at aim.ts's fractions plus a two-bone support arm — over the
    /// imported clips.
    /// </summary>
    /// <remarks>
    /// Off by default because the armed model's clips already hold the weapon. Turn it on for a rig whose clips are
    /// un-armed, which is the only case where it has something to correct.
    /// </remarks>
    public bool AimRig { get; set; }

    /// <summary>Bone of the imported model the character's weapon is parented to; empty to leave the pose alone.</summary>
    public string WeaponSocketBone { get; set; } = "weapon_socket";

    /// <summary>Animator parameter carrying the selected <see cref="LootopiaAvatarPose"/> as its enum value.</summary>
    public const string PoseParameter = "Pose";

    // Lootopia's aim fractions (aim.ts), used only by the opt-in aim rig: most of the correction goes through the
    // spine, which carries both shoulders and the grip together; the weapon arm contributes the remainder. Applied
    // for three passes by the RigBuilder (Iterations below).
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

    private const float WalkSpeedThreshold = 0.3f;
    private const float RingSpeed = 8f;
    private const float HipAimFloor = 0.35f;

    private Animator? _animator;
    private int _poseParameterHash;
    private LootopiaAvatarPose _pose = LootopiaAvatarPose.Idle;
    private float _airTime;

    private bool _aimRigBuilt;
    private GameObject? _aimTarget;
    private GameObject? _foregripTarget;
    private GameObject? _aimHint;
    private GameObject? _rightHand;
    private GameObject? _leftElbow;
    private readonly List<(MultiAimConstraint Aim, float Fraction)> _aims = [];
    private TwoBoneIKConstraint? _supportArm;
    private float _aimAmount = HipAimFloor;

    private LootopiaPlayerController? _player;
    private LootopiaBotController? _bot;
    private LootopiaRemoteActor? _remote;
    private AIController? _ai;
    private AIAimTarget? _aimComponent;
    private bool _built;
    private bool _capsuleHidden;
    private bool _weaponAttached;
    private bool _waitingToDress;

    /// <summary>True once the model imported and the pose machine was built.</summary>
    [HideInInspector]
    public bool IsRigged => _built;

    /// <summary>The pose the rig is currently playing.</summary>
    [HideInInspector]
    public LootopiaAvatarPose Pose => _pose;

    public override void Start()
    {
        base.Start();
        ResolveDrivers();

        if (IsWaitingToDress())
        {
            _waitingToDress = true;

            return;
        }

        Dress();
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);

        if (_waitingToDress)
        {
            // Still out of range, still nothing to do; only ask the budget once the viewer is close, so a far avatar
            // never spends a frame's import on itself while a near one waits.
            if (IsWaitingToDress() || !LootopiaAvatarDressing.Budget.TryTake(Time.FrameCount))
            {
                return;
            }

            _waitingToDress = false;
            Dress();

            return;
        }

        if (!_built || _animator is null)
        {
            return;
        }

        ResolveDrivers();
        if (!_capsuleHidden)
        {
            // The island builder's Start may run after ours; retry until its capsule exists to dress.
            _capsuleHidden = DressCharacter();
        }

        if (_capsuleHidden && !_weaponAttached)
        {
            _weaponAttached = AttachWeaponToSocket();
        }

        // --- driver readouts into one situation ---------------------------------
        Vector3 aimDirection = Transform.Forward;
        float speed = 0f;
        int sector = 0;
        bool moving = false;
        bool sprinting = false;
        bool crouched = false;
        bool sliding = false;
        bool airborne = false;
        bool aiming = false;

        if (_player is not null)
        {
            Vector3 velocity = _player.CurrentVelocity;
            speed = MathF.Sqrt((velocity.X * velocity.X) + (velocity.Z * velocity.Z));
            float yaw = MathF.Atan2(Transform.Forward.X, Transform.Forward.Z);
            sector = LootopiaAngles.SectorFromVelocity(velocity.X, velocity.Z, yaw);
            moving = speed > WalkSpeedThreshold;
            sprinting = speed >= LootopiaAvatarClips.SprintSpeedThreshold;
            crouched = _player.IsCrouchedNow;
            sliding = _player.IsSlidingNow;
            airborne = _player.IsAirborneNow;
            aiming = _player.IsAimingNow;

            if (_player.CurrentAimDirection.LengthSquared() > 1e-8f)
            {
                aimDirection = Vector3.Normalize(_player.CurrentAimDirection);
            }
        }
        else if (_bot is not null)
        {
            speed = _bot.CurrentSpeed;
            sector = _bot.MoveSector;
            moving = speed > WalkSpeedThreshold;
            sprinting = speed >= LootopiaAvatarClips.SprintSpeedThreshold;
            aiming = _bot.IsAiming;

            if (_aimComponent is not null && _aimComponent.AimDirection.LengthSquared() > 1e-8f)
            {
                // The AIAimTarget already damped the blackboard yaw/pitch into a direction;
                // aim the rig where it points.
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
        else if (_remote is not null)
        {
            // Another player, drawn from the snapshots this client was sent: the flags come from their state, and
            // the movement from the positions the avatar has been drawn at (LootopiaRemoteActor).
            speed = _remote.Speed;
            Vector2 direction = _remote.Direction;
            float yaw = MathF.Atan2(Transform.Forward.X, Transform.Forward.Z);
            sector = LootopiaAngles.SectorFromVelocity(direction.X, direction.Y, yaw);
            moving = speed > WalkSpeedThreshold;
            sprinting = speed >= LootopiaAvatarClips.SprintSpeedThreshold;
            crouched = _remote.Crouched;
            sliding = _remote.Sliding;
            airborne = _remote.Airborne;
            aiming = _remote.Aiming;
        }
        // No local driver: something else owns the Animator parameters and the ring below, and the pose still has to
        // come from somewhere — an idle is the honest default over a clip that was chosen by nobody.

        _airTime = airborne ? _airTime + MathF.Max(0f, deltaTime) : 0f;

        // A shot is a single-frame event here, so `Firing` is false: clips.ts withholds the sprint cycle while the
        // weapon is firing, and there is no window in this template in which that could be observed.
        _pose = LootopiaAvatarClips.Select(new LootopiaAvatarSituation(
            Airborne: airborne,
            AirTime: _airTime,
            Sliding: sliding,
            Crouched: crouched,
            Moving: moving,
            Speed: speed,
            Sprinting: sprinting,
            Firing: false,
            Sector: sector));

        if (_poseParameterHash != 0)
        {
            _animator.SetInt(_poseParameterHash, (int)_pose);
        }

        PublishRing(sector, speed, deltaTime);

        _animator.SetBool("Aiming", aiming);
        _animator.SetBool("Crouched", crouched);
        _animator.SetBool("Sliding", sliding);
        _animator.SetBool("Airborne", airborne);

        if (_aimRigBuilt)
        {
            DriveAimRig(aimDirection, aiming, deltaTime);
        }
    }

    /// <summary>Imports the model and puts it on, once: the work <see cref="Start"/> does unless the avatar is waiting.</summary>
    private void Dress()
    {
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

        _animator = BuildPoseMachine(model);
        if (_animator is null)
        {
            // The model imported but carries none of the clips the pose table names: an empty machine would stand
            // in a T-pose, which is worse than the capsule it replaced.
            return;
        }

        if (AimRig)
        {
            BuildAimRig();
        }

        _built = true;
        _capsuleHidden = DressCharacter();
    }

    /// <summary>Whether this avatar should wait for the viewer rather than importing now.</summary>
    private bool IsWaitingToDress()
    {
        if (DressWithin <= 0f)
        {
            return false;
        }

        Vector3? viewer = GameObject?.scene?.MainCamera?.GameObject?.Transform.WorldPosition;
        if (viewer is null)
        {
            // Nobody to show anything to: the capsule fallback would be the only thing drawn anyway, and waiting for a
            // camera that may never exist would leave the rig unbuilt for whoever reads its state.
            return false;
        }

        return !LootopiaAvatarDressing.IsNearEnough(
            Vector3.Distance(viewer.Value, Transform.WorldPosition), DressWithin);
    }

    /// <summary>
    /// The character's weapon, on the model's own socket.
    /// </summary>
    /// <remarks>
    /// The island builder gives the player a rifle-shaped box in the hand's rough position so the capsule body has
    /// something to hold. The model already says where a weapon goes — the <c>weapon_socket</c> bone sits at the grip
    /// of the baked hold — so the box is re-parented onto it with its world pose kept, and from then on follows the
    /// hand through every clip without anything positioning it per frame.
    /// <para>
    /// With no socket to attach to, the box is hidden: a weapon floating beside a rigged hand reads as a bug, while
    /// an armed character with empty hands reads as a character.
    /// </para>
    /// </remarks>
    private bool AttachWeaponToSocket()
    {
        GameObject? gun = FindDirectChild("Gun");
        if (gun is null)
        {
            return true;
        }

        GameObject? socket = string.IsNullOrWhiteSpace(WeaponSocketBone)
            ? null
            : FindBone(Transform, WeaponSocketBone);

        if (socket is null)
        {
            gun.SetActive(false);

            return true;
        }

        gun.Transform.SetParent(socket.Transform, worldPositionStays: true);
        gun.SetActive(true);

        return true;
    }

    private void ResolveDrivers()
    {
        _player ??= GameObject?.GetComponent<LootopiaPlayerController>();
        _bot ??= GameObject?.GetComponent<LootopiaBotController>();
        _remote ??= GameObject?.GetComponent<LootopiaRemoteActor>();
        _ai ??= GameObject?.GetComponent<AIController>();
        _aimComponent ??= GameObject?.GetComponent<AIAimTarget>();
    }

    /// <summary>Publishes the locomotion ring from a sector and a speed: the sector picks the direction, the speed
    /// picks how far the blend travels toward the idle at the ring's centre.</summary>
    private void PublishRing(int sector, float speed, float deltaTime)
    {
        float magnitude = speed > WalkSpeedThreshold ? Math.Clamp(speed / RingSpeed, 0f, 1f) : 0f;
        (float directionX, float directionY) = LootopiaAngles.DirectionFromSector(sector);
        _animator!.SetFloat("MoveX", directionX * magnitude, 0.12f, deltaTime);
        _animator.SetFloat("MoveY", directionY * magnitude, 0.12f, deltaTime);
    }

    /// <summary>Hides the island builder's capsule Body once the model is in place, and returns true only once the
    /// Body was found (the builder may Start after this component).</summary>
    private bool DressCharacter()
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
            if (childObject.Name == "Body" && childObject.GetComponent<MeshRenderer>() is not null)
            {
                // The model roots are parented by bone names, never "Body", so this only ever matches the
                // builder's capsule kit.
                foundBody = true;
                childObject.SetActive(false);
            }
        }

        return foundBody;
    }

    /// <summary>
    /// The pose machine: one state per pose the imported clip set carries, a freeform-directional
    /// <see cref="BlendTree2D"/> over the eight walk directions as the locomotion state, and a transition from every
    /// state to every other gated on the <see cref="PoseParameter"/> value and taking the fade its pair earns.
    /// </summary>
    /// <remarks>
    /// Every pair rather than a planned set, because the poses really are all reachable from all: sliding interrupts a
    /// sprint, a jump interrupts a slide, and a crouch lands out of a fall. A machine with hand-planned exits would
    /// need a state the player falls into and stays in. The self-transitions are the one pair left out — a transition
    /// to the state already playing would restart its clip every frame the parameter held.
    /// </remarks>
    private Animator? BuildPoseMachine(ImportedModel model)
    {
        AnimatorController controller = new();
        AnimatorParameter moveX = controller.AddParameter("MoveX", AnimatorParameterType.Float);
        AnimatorParameter moveY = controller.AddParameter("MoveY", AnimatorParameterType.Float);
        AnimatorParameter pose = controller.AddParameter(PoseParameter, AnimatorParameterType.Int);
        // The pose flags the drivers publish, declared so transitions can consume them from a script that would
        // rather gate on "crouched" than on the pose that crouching happened to select.
        controller.AddParameter("Aiming", AnimatorParameterType.Bool);
        controller.AddParameter("Crouched", AnimatorParameterType.Bool);
        controller.AddParameter("Sliding", AnimatorParameterType.Bool);
        controller.AddParameter("Airborne", AnimatorParameterType.Bool);

        BlendTree2D ring = new(moveX.Hash, moveY.Hash, BlendTree2DType.FreeformDirectional2D);
        for (int sector = 0; sector < LootopiaAvatarClips.DirectionalWalk.Count; sector++)
        {
            AnimationClip? clip = FindClip(model, LootopiaAvatarClips.SectorClipNames(sector));
            if (clip is null)
            {
                continue;
            }

            clip.WrapMode = AnimationWrapMode.Loop;
            (float x, float y) = LootopiaAngles.DirectionFromSector(sector);
            ring.Add(clip, x, y);
        }

        AnimatorLayer layer = controller.AddLayer("Base");
        Dictionary<LootopiaAvatarPose, AnimatorState> states = [];
        foreach (LootopiaAvatarPose candidate in Enum.GetValues<LootopiaAvatarPose>())
        {
            AnimatorMotion? motion = candidate == LootopiaAvatarPose.Locomotion
                ? (ring.IsEmpty ? null : ring)
                : FindClipMotion(model, candidate);

            if (motion is not null)
            {
                states[candidate] = layer.AddState(candidate.ToString(), motion);
            }
        }

        if (states.Count == 0)
        {
            return null;
        }

        layer.DefaultState = states.TryGetValue(LootopiaAvatarPose.Idle, out AnimatorState? idle)
            ? idle
            : states.Values.First();

        foreach ((LootopiaAvatarPose fromPose, AnimatorState from) in states)
        {
            foreach ((LootopiaAvatarPose toPose, AnimatorState to) in states)
            {
                if (ReferenceEquals(from, to))
                {
                    continue;
                }

                AnimatorTransition transition = from
                    .TransitionTo(to)
                    .When(pose.Hash, AnimatorConditionMode.Equals, (int)toPose);
                transition.Duration = LootopiaAvatarClips.FadeDuration(fromPose, toPose);
                transition.HasExitTime = false;
            }
        }

        Animator animator = GameObject!.AddComponent<Animator>();
        animator.Controller = controller;
        _poseParameterHash = pose.Hash;

        return animator;
    }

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

        _aimRigBuilt = _aimTarget is not null;
    }

    /// <summary>
    /// The opt-in aim rig, per frame: full aim while aiming and the hip-fire floor otherwise (aim.ts), the
    /// MultiAims at their fractions of that amount, and the support hand pinned to the forend.
    /// </summary>
    private void DriveAimRig(Vector3 aimDirection, bool aiming, float deltaTime)
    {
        if (_aimTarget is null)
        {
            return;
        }

        // Full aim while aiming, hip play keeps the partial floor (aim.ts).
        float aimGoal = aiming ? 1f : HipAimFloor;
        float dt = MathF.Max(0f, deltaTime);
        _aimAmount += (aimGoal - _aimAmount) * MathF.Min(1f, dt * 8f);

        // An AIAimTarget on this object owns the aim marker (and its damped direction); adopt its marker instead of
        // fighting it for the same job.
        if (_aimComponent is not null && _aimComponent.AimTarget is { } componentMarker)
        {
            _aimTarget = componentMarker;
        }
        else
        {
            Vector3 chest = Transform.WorldPosition + new Vector3(0f, 1.45f, 0f);
            _aimTarget.Transform.WorldPosition = chest + (aimDirection * 8f);
        }

        foreach ((MultiAimConstraint aim, float fraction) in _aims)
        {
            aim.Weight = fraction * _aimAmount;
        }

        // The support hand goes to the weapon's forend: 0.2 m ahead of the grip along the aim, dropped 0.045 m below
        // it (aim.ts), with the elbow poled down and back.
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

    private static AnimationClip? FindClip(ImportedModel model, IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            if (model.Clips.TryGetValue(name, out AnimationClip? clip))
            {
                return clip;
            }
        }

        return null;
    }

    private static ClipMotion? FindClipMotion(ImportedModel model, LootopiaAvatarPose pose)
    {
        AnimationClip? clip = FindClip(model, LootopiaAvatarClips.ClipNames(pose));
        if (clip is null)
        {
            return null;
        }

        clip.WrapMode = LootopiaAvatarClips.Loops(pose) ? AnimationWrapMode.Loop : AnimationWrapMode.Once;

        return new ClipMotion(clip);
    }

    private GameObject MakeMarker(string markerName)
    {
        GameObject marker = new(markerName);
        marker.Transform.SetParent(Transform, worldPositionStays: false);

        return marker;
    }

    private GameObject? FindDirectChild(string childName)
    {
        foreach (Transform child in Transform.Children)
        {
            if (child.GameObject is { } childObject && childObject.Name == childName)
            {
                return childObject;
            }
        }

        return null;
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
