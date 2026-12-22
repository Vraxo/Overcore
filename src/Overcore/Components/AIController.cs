using Overcore.AI;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Utils;

namespace Overcore.Components;

/// <summary>
/// Owns and ticks one actor's behavior tree — Unreal's <c>AAIController</c> in component form.
/// The controller resolves its <see cref="NavMeshAgent"/> and <see cref="AIPerception"/> from its
/// own object (then its children), seeds a blackboard from the tree's schema, and ticks a cloned
/// tree instance per frame in <see cref="Update"/> — the same way a <c>NavMeshAgent</c> is simply
/// there for a tree to drive. Set <see cref="Tree"/> in code or <see cref="BehaviorTreePath"/> to a
/// <c>.behavior</c> asset; call <see cref="RunBehaviorTree"/> to (re)start, <see cref="StopBehaviorTree"/>
/// to halt until the next run.
/// </summary>
/// <remarks>
/// Scripts drive it through the blackboard (<see cref="SetTarget"/>, <see cref="Blackboard"/>):
/// perception senses into <c>Target</c>/<c>TargetKnown</c>, services and tasks read/write the rest,
/// and an avatar script reads the movement/aim values a driver publishes — the same division
/// Lootopia's <c>Actor</c> struct uses between its simulation and its character factory.
/// </remarks>
public sealed class AIController : Script
{
    /// <summary>Path to a <c>.behavior</c> asset, loaded in <see cref="Start"/> when <see cref="Tree"/> is unset.</summary>
    public string BehaviorTreePath { get; set; } = string.Empty;

    /// <summary>The tree to run, set in code. Wins over <see cref="BehaviorTreePath"/> when both are set.</summary>
    [HideInInspector]
    public BehaviorTree? Tree { get; set; }

    /// <summary>The nav agent tasks steer. Auto-resolved in <see cref="Start"/> when unset.</summary>
    public NavMeshAgent? Agent { get; set; }

    /// <summary>The perception component publishing this controller's <c>Target</c>. Auto-resolved when unset.</summary>
    public AIPerception? Perception { get; set; }

    private BehaviorTreeInstance? _instance;
    private BehaviorTree? _instanceTree;
    private BTContext? _context;
    private Blackboard? _fallbackBlackboard;
    private bool _stopped;

    /// <summary>The running instance's blackboard (or a scratch one, before any tree runs — writes to it are lost when a tree starts).</summary>
    [HideInInspector]
    public Blackboard Blackboard => _instance?.Blackboard ?? (_fallbackBlackboard ??= new Blackboard());

    /// <summary>What the root reported on its last tick, or null before the first.</summary>
    [HideInInspector]
    public BTStatus? LastStatus { get; private set; }

    /// <summary>True while a tree instance exists and has not been stopped.</summary>
    [HideInInspector]
    public bool IsRunningTree => _instance is not null && !_stopped;

    public override void Start()
    {
        base.Start();
        ResolveReferences();

        if (Tree is null && !string.IsNullOrWhiteSpace(BehaviorTreePath))
        {
            try
            {
                Tree = BehaviorTreeAsset.Load(BehaviorTreePath);
            }
            catch (Exception exception)
            {
                Logger.Error(
                    $"[{GameObject?.Name ?? "Unassigned"}:AIController] Could not load behavior tree " +
                    $"'{BehaviorTreePath}': {exception.Message}");
            }
        }

        // Create the instance now, not on the first tick: perception publishes into the blackboard
        // from its own Update, and writes that land before the first tick must reach the real,
        // schema-seeded blackboard rather than the scratch fallback.
        if (Tree is not null && !_stopped)
        {
            EnsureInstance();
        }
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (_stopped || Tree is null)
        {
            return;
        }

        BehaviorTreeInstance instance = EnsureInstance();
        LastStatus = instance.Tick(_context!, deltaTime);
    }

    /// <summary>Starts (or restarts) a tree now: fresh clone, fresh blackboard seeded from its schema, rewound clock.</summary>
    public void RunBehaviorTree(BehaviorTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        Tree = tree;
        _stopped = false;
        _instance = null;
        EnsureInstance();
    }

    /// <summary>Halts the current run (its running branch is aborted) until <see cref="RunBehaviorTree"/> or <see cref="StartTree"/>.</summary>
    public void StopBehaviorTree()
    {
        _stopped = true;
        _instance?.Abort();
        LastStatus = null;
    }

    /// <summary>Resumes the current tree after <see cref="StopBehaviorTree"/> (a stopped first run starts it fresh).</summary>
    public void StartTree()
    {
        _stopped = false;
        if (_instance is not null)
        {
            // A stopped instance had its branch aborted; its cursors are reset and it resumes cleanly.
            return;
        }

        EnsureInstance();
    }

    /// <summary>The conventional target key (<c>Target</c>) perception also writes — one call for driver scripts.</summary>
    public void SetTarget(GameObject? target) => Blackboard.SetObject("Target", target);

    public override void OnDestroy()
    {
        _instance?.Abort();
        base.OnDestroy();
    }

    private BehaviorTreeInstance EnsureInstance()
    {
        if (_instance is null || !ReferenceEquals(_instanceTree, Tree))
        {
            _instance?.Abort();
            _instanceTree = Tree!;
            _instance = Tree!.CreateInstance();
            _context = new BTContext(_instance.Blackboard, GameObject, ResolveAgent(), this);
            LastStatus = null;
        }
        else
        {
            _context!.Agent ??= ResolveAgent();
        }

        return _instance;
    }

    private NavMeshAgent? ResolveAgent() =>
        Agent ??= GameObject?.GetComponent<NavMeshAgent>()
            ?? GameObject?.GetComponentInChildren<NavMeshAgent>();

    private void ResolveReferences()
    {
        ResolveAgent();
        Perception ??= GameObject?.GetComponent<AIPerception>()
            ?? GameObject?.GetComponentInChildren<AIPerception>();
    }
}
