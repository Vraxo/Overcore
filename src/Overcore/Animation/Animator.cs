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
public partial class Animator : Component
{
    private readonly AnimationPose _pose = new();
    private readonly AnimationPose _scratch = new();
    private readonly AnimationPose _sourceScratch = new();
    private readonly AnimationEventDispatch _events = new();
    private readonly List<LayerMachine> _machines = [];

    /// <summary>Per-parameter spring velocity, so a damped set continues the motion it started instead of restarting.</summary>
    private readonly Dictionary<string, float> _velocities = new(StringComparer.Ordinal);

    private readonly Dictionary<AvatarIKGoal, IKGoalState> _ikGoals = [];
    private readonly Dictionary<AvatarIKHint, IKHintState> _ikHints = [];

    private bool _hasRootHistory;
    private Vector3 _previousRootPosition;
    private Quaternion _previousRootRotation = Quaternion.Identity;

    private readonly Dictionary<AvatarIKGoal, PlantedFoot> _plantedFeet = [];
    private readonly List<IKFrameBone> _ikFrameBones = [];
    private Vector3 _warpTarget;
    private float _warpRemaining;

    private readonly record struct IKGoalState(Vector3 Position, Quaternion Rotation, float PositionWeight, float RotationWeight);

    private readonly record struct IKHintState(Vector3 Position, float Weight);

    private readonly record struct PlantedFoot(Vector3 Position);

    private readonly record struct IKFrameBone(Transform Bone, Vector3 Position, Quaternion Rotation, Vector3 Scale);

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

    private AnimatorController? _controller;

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
    public Vector3 DeltaPosition { get; private set; }

    /// <summary>
    /// The body-facing turn of this frame — Unity's <c>deltaRotation</c>. The same readability rules as
    /// <see cref="DeltaPosition"/>.
    /// </summary>
    [HideInInspector]
    public Quaternion DeltaRotation { get; private set; } = Quaternion.Identity;

    /// <summary>Which phase of the frame this evaluates in.</summary>
    public AnimatorUpdateMode UpdateMode { get; set; } = AnimatorUpdateMode.Normal;

    /// <summary>Scales every state's speed, for a global slow-motion without touching the controller.</summary>
    public float Speed { get; set; } = 1f;

    /// <summary>The state the machine is in on layer zero, or null before the controller has run.</summary>
    public AnimatorState? CurrentState => Machine(0)?.Current;

    /// <summary>Normalized position in the current state of layer zero, <c>0..1</c> for a looping state.</summary>
    public float NormalizedTime => Machine(0)?.NormalizedTime ?? 0f;

    /// <summary>True while a transition is in flight on any layer.</summary>
    public bool IsInTransition => _machines.Exists(machine => machine.IsInTransition);

    /// <summary>The pose the last evaluation produced, for a renderer or an inspector to read back.</summary>
    public AnimationPose Pose => _pose;

    /// <summary>Fires the clip events of the states being played.</summary>
    public AnimationEventDispatch Events => _events;

    /// <summary>Raised after a transition is taken, with the layer, the state it left and the one it entered.</summary>
    public event Action<int, AnimatorState?, AnimatorState>? StateChanged;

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
}
