using Overcore.Animation;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Core.Physics;
using Overcore.Utils;
using System.Numerics;
using System.Reflection;

namespace Overcore.Components;

/// <summary>
/// Plays an <see cref="AnimatorController"/>: the parameters scripts set, the state machine that picks a state from
/// them, and the pose it samples. This is Unity's <c>Animator</c>, and the layer above <see cref="AnimationPlayer"/>,
/// which plays a single clip with no decisions to make.
/// </summary>
/// <remarks>
/// <para>
/// A state machine is evaluated **once per frame**, after the pose has been sampled, and a frame can take at most one
/// transition — a chain of states that would fire in the same frame fires one per frame instead. That is Unity's rule,
/// and it is what stops a controller in a bad shape from spinning through its whole graph in a single tick.
/// </para>
/// <para>
/// A transition is not a cut: it has a duration, and during it both states are sampled and blended by how far through
/// the transition the frame is. The destination is faded in over the source rather than both being sampled at partial
/// weights against an empty pose, which is what makes a cross-fade land exactly on the destination at the end.
/// </para>
/// <para>
/// The component writes the pose onto its own object's hierarchy, the same way <see cref="AnimationPlayer"/> does, so a
/// rigged character's bone transforms animate whether or not anything is skinned to them.
/// </para>
/// </remarks>
public class Animator : Component
{
    internal readonly AnimationPose _pose = new();
    internal readonly AnimationPose _scratch = new();
    internal readonly AnimationPose _sourceScratch = new();
    internal readonly AnimationEventDispatch _events = new();
    internal readonly List<LayerMachine> _machines = [];

    /// <summary>Per-parameter spring velocity, so a damped set continues the motion it started instead of restarting.</summary>
    internal readonly Dictionary<string, float> _velocities = new(StringComparer.Ordinal);

    internal readonly Dictionary<AvatarIKGoal, IKGoalState> _ikGoals = [];
    internal readonly Dictionary<AvatarIKHint, IKHintState> _ikHints = [];

    internal bool _hasRootHistory;
    internal Vector3 _previousRootPosition;
    internal Quaternion _previousRootRotation = Quaternion.Identity;

    internal readonly Dictionary<AvatarIKGoal, PlantedFoot> _plantedFeet = [];
    internal readonly List<IKFrameBone> _ikFrameBones = [];
    internal Vector3 _warpTarget;
    internal float _warpRemaining;

    internal readonly record struct IKGoalState(Vector3 Position, Quaternion Rotation, float PositionWeight, float RotationWeight);

    internal readonly record struct IKHintState(Vector3 Position, float Weight);

    internal readonly record struct PlantedFoot(Vector3 Position);

    internal readonly record struct IKFrameBone(Transform Bone, Vector3 Position, Quaternion Rotation, Vector3 Scale);

    internal AnimatorParameters ParametersService { get; }
    internal AnimatorPlayback PlaybackService { get; }
    internal AnimatorIK IKService { get; }
    internal AnimatorRootMotion RootMotionService { get; }
    internal AnimatorScriptHooks ScriptHooksService { get; }

    public Animator()
    {
        ParametersService = new AnimatorParameters(this);
        PlaybackService = new AnimatorPlayback(this);
        IKService = new AnimatorIK(this);
        RootMotionService = new AnimatorRootMotion(this);
        ScriptHooksService = new AnimatorScriptHooks(this);
    }

    /// <summary>The controller to play, or null for an Animator that writes nothing.</summary>
    public AnimatorController? Controller
    {
        get => _controller;
        set
        {
            if (ReferenceEquals(_controller, value))
            {
                return;
            }

            _controller = value;
            _machines.Clear();
            _velocities.Clear();
        }
    }

    internal AnimatorController? _controller;

    /// <summary>
    /// The human mapping of the rig this animator drives. A layer's <see cref="AvatarMask"/> resolves against it
    /// at play time, which is what lets one controller drive several differently named rigs. A mask with no
    /// avatar to resolve against gates its layer to nothing rather than opening it to everything.
    /// </summary>
    public Avatar? Avatar { get; set; }

    /// <summary>
    /// Whether the frame's root motion moves the object instead of sliding the skeleton — Unity's
    /// <c>applyRootMotion</c>. On, the root-motion bone's travel is read out of the pose into
    /// <see cref="DeltaPosition"/>/<see cref="DeltaRotation"/>, the bone keeps the pose the frame started from,
    /// and the delta moves the object — unless a script's <c>OnAnimatorMove</c> takes over.
    /// </summary>
    public bool ApplyRootMotion { get; set; }

    /// <summary>
    /// The root motion of this frame, in the root-motion bone's parent space (the animator's own frame on the
    /// standard rig) — Unity's <c>deltaPosition</c>. Zero without <see cref="ApplyRootMotion"/>, and zero in the
    /// translation channel when <see cref="HumanDescription.HasTranslationDoF"/> keeps the translation on the
    /// skeleton. Readable whether or not an <c>OnAnimatorMove</c> consumed it.
    /// </summary>
    [HideInInspector]
    public Vector3 DeltaPosition { get; internal set; }

    /// <summary>
    /// The body-facing turn of this frame — Unity's <c>deltaRotation</c>. The same readability rules as
    /// <see cref="DeltaPosition"/>.
    /// </summary>
    [HideInInspector]
    public Quaternion DeltaRotation { get; internal set; } = Quaternion.Identity;

    /// <summary>Which phase of the frame this evaluates in.</summary>
    public AnimatorUpdateMode UpdateMode { get; set; } = AnimatorUpdateMode.Normal;

    /// <summary>Scales every state's speed, for a global slow-motion without touching the controller.</summary>
    public float Speed { get; set; } = 1f;

    /// <summary>The state the machine is in on layer zero, or null before the controller has run.</summary>
    public AnimatorState? CurrentState => PlaybackService.Machine(0)?.Current;

    /// <summary>Normalized position in the current state of layer zero, <c>0..1</c> for a looping state.</summary>
    public float NormalizedTime => PlaybackService.Machine(0)?.NormalizedTime ?? 0f;

    /// <summary>True while a transition is in flight on any layer.</summary>
    public bool IsInTransition => _machines.Exists(machine => machine.IsInTransition);

    /// <summary>The pose the last evaluation produced, for a renderer or an inspector to read back.</summary>
    public AnimationPose Pose => _pose;

    /// <summary>Fires the clip events of the states being played.</summary>
    public AnimationEventDispatch Events => _events;

    /// <summary>Raised after a transition is taken, with the layer, the state it left and the one it entered.</summary>
    public event Action<int, AnimatorState?, AnimatorState>? StateChanged;

    internal void RaiseStateChanged(int layer, AnimatorState? from, AnimatorState to) => StateChanged?.Invoke(layer, from, to);

    /// <summary>Gives the component a fresh machine when it is cloned, so two copies do not share a transition.</summary>
    internal override void OnInstantiated()
    {
        base.OnInstantiated();

        _machines.Clear();
        _velocities.Clear();
        _pose.Clear();
        _scratch.Clear();
        _sourceScratch.Clear();
        _ikGoals.Clear();
        _ikHints.Clear();
        _plantedFeet.Clear();
        _ikFrameBones.Clear();
        _warpRemaining = 0f;
        _hasRootHistory = false;
        DeltaPosition = Vector3.Zero;
        DeltaRotation = Quaternion.Identity;
    }

    // ---- Public API facade ------------------------------------------------------------------------------------

    public void Advance(float deltaTime) => PlaybackService.Advance(deltaTime);

    public void SetFloat(string name, float value) => ParametersService.SetFloat(name, value);
    public void SetFloat(int hash, float value) => ParametersService.SetFloat(hash, value);
    public void SetInt(string name, int value) => ParametersService.SetInt(name, value);
    public void SetInt(int hash, int value) => ParametersService.SetInt(hash, value);
    public void SetBool(string name, bool value) => ParametersService.SetBool(name, value);
    public void SetBool(int hash, bool value) => ParametersService.SetBool(hash, value);
    public void SetTrigger(string name) => ParametersService.SetTrigger(name);
    public void SetTrigger(int hash) => ParametersService.SetTrigger(hash);
    public void ResetTrigger(string name) => ParametersService.ResetTrigger(name);
    public float GetFloat(string name) => ParametersService.GetFloat(name);
    public int GetInt(string name) => ParametersService.GetInt(name);
    public bool GetBool(string name) => ParametersService.GetBool(name);
    public void SetFloat(string name, float target, float dampTime, float deltaTime) => ParametersService.SetFloat(name, target, dampTime, deltaTime);
    public bool IsInState(string stateName, int layer = 0) => ParametersService.IsInState(stateName, layer);
    public void Play(string stateName, int layer = 0, float normalizedTime = 0f) => ParametersService.Play(stateName, layer, normalizedTime);

    public void SetIKPosition(AvatarIKGoal goal, Vector3 position) => IKService.SetIKPosition(goal, position);
    public Vector3 GetIKPosition(AvatarIKGoal goal) => IKService.GetIKPosition(goal);
    public void SetIKRotation(AvatarIKGoal goal, Quaternion rotation) => IKService.SetIKRotation(goal, rotation);
    public Quaternion GetIKRotation(AvatarIKGoal goal) => IKService.GetIKRotation(goal);
    public void SetIKPositionWeight(AvatarIKGoal goal, float weight) => IKService.SetIKPositionWeight(goal, weight);
    public float GetIKPositionWeight(AvatarIKGoal goal) => IKService.GetIKPositionWeight(goal);
    public void SetIKRotationWeight(AvatarIKGoal goal, float weight) => IKService.SetIKRotationWeight(goal, weight);
    public float GetIKRotationWeight(AvatarIKGoal goal) => IKService.GetIKRotationWeight(goal);
    public void SetIKHintPosition(AvatarIKHint hint, Vector3 position) => IKService.SetIKHintPosition(hint, position);
    public Vector3 GetIKHintPosition(AvatarIKHint hint) => IKService.GetIKHintPosition(hint);
    public void SetIKHintPositionWeight(AvatarIKHint hint, float weight) => IKService.SetIKHintPositionWeight(hint, weight);
    public float GetIKHintPositionWeight(AvatarIKHint hint) => IKService.GetIKHintPositionWeight(hint);
    public void PlantFoot(AvatarIKGoal foot) => IKService.PlantFoot(foot);
    public void UnplantFoot(AvatarIKGoal foot) => IKService.UnplantFoot(foot);
    public bool IsFootPlanted(AvatarIKGoal foot) => IKService.IsFootPlanted(foot);
    public void WarpRootMotion(Vector3 target, float overSeconds) => IKService.WarpRootMotion(target, overSeconds);
    public void ClearMotionWarp() => IKService.ClearMotionWarp();
    public bool IsWarpingRootMotion => IKService.IsWarpingRootMotion;
}
