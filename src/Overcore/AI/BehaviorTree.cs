using Overcore.Components;
using Overcore.Core;
using Overcore.Navigation;
using System.Numerics;

namespace Overcore.AI;

/// <summary>What a ticked node reports — Unreal's <c>EBTNodeResult</c>, with the same three outcomes.</summary>
public enum BTStatus
{
    Success,
    Failure,
    Running,
}

/// <summary>Comparison operators for <see cref="BlackboardCompareDecorator"/>.</summary>
public enum BTCompareOp
{
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    Equal,
    NotEqual,
}

/// <summary>
/// Everything a node needs to tick: the owner's blackboard and object, its nav agent, and the
/// tree clock. One context is reused per <see cref="AIController"/> for its whole run (the
/// instance stamps <see cref="Elapsed"/>/<see cref="DeltaTime"/> before every tick); tests build
/// one directly. Nodes keep no per-bot state on the context — running state lives on the cloned
/// node instance (see <see cref="BehaviorTree.CreateInstance"/>), shared memory on the blackboard.
/// </summary>
public sealed class BTContext
{
    public BTContext(Blackboard blackboard, GameObject? owner = null, NavMeshAgent? agent = null, AIController? controller = null)
    {
        Blackboard = blackboard ?? throw new ArgumentNullException(nameof(blackboard));
        Owner = owner;
        Agent = agent;
        Controller = controller;
    }

    public Blackboard Blackboard { get; }

    public GameObject? Owner { get; }

    /// <summary>The owner's nav agent. Settable by the owning controller when the agent resolves late.</summary>
    public NavMeshAgent? Agent { get; internal set; }

    public AIController? Controller { get; }

    /// <summary>Seconds since this tree instance started. Stamped by the instance tick, never by nodes.</summary>
    public float Elapsed { get; internal set; }

    /// <summary>The delta of the tick currently running.</summary>
    public float DeltaTime { get; internal set; }

    public Vector3 OwnerPosition => Owner?.Transform.WorldPosition ?? Vector3.Zero;
}

/// <summary>
/// The base of every behavior-tree element — Unreal's <c>UBTNode</c>. A node is *configuration*
/// (children, keys, durations) plus the running state of one run; the asset's nodes are never
/// ticked directly, only the clones <see cref="BehaviorTree.CreateInstance"/> makes per actor.
/// <see cref="Tick"/> is the template method: decorators gate entry, the node's own logic runs,
/// and a finished node resets itself for its next entry.
/// </summary>
public abstract class BTNode
{
    protected BTNode()
    {
    }

    protected BTNode(string? name)
    {
        Name = name;
    }

    public string? Name { get; set; }

    /// <summary>Entry gates, evaluated outermost-first on every tick before the node itself runs.</summary>
    public List<BTDecorator> Decorators { get; } = [];

    private bool _running;

    /// <summary>True between the tick that returned <see cref="BTStatus.Running"/> and the finish/abort that follows.</summary>
    public bool IsRunning => _running;

    /// <summary>Attaches a decorator and returns this node, for fluent tree building.</summary>
    public BTNode WithDecorator(BTDecorator decorator)
    {
        ArgumentNullException.ThrowIfNull(decorator);
        Decorators.Add(decorator);
        return this;
    }

    /// <summary>Ticks the node once. Decorators that fail return <see cref="BTStatus.Failure"/> without running it.</summary>
    public BTStatus Tick(BTContext context, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dt = MathF.Max(0f, deltaTime);

        foreach (BTDecorator decorator in Decorators)
        {
            if (!decorator.CanExecute(context))
            {
                if (_running && decorator.AbortRunning)
                {
                    Abort();
                }

                return BTStatus.Failure;
            }
        }

        BTStatus status = TickInner(context, dt);
        _running = status == BTStatus.Running;
        if (status != BTStatus.Running)
        {
            OnFinished(context, status);
            foreach (BTDecorator decorator in Decorators)
            {
                decorator.OnNodeFinished(context, status);
            }
        }

        return status;
    }

    /// <summary>Stops a running node (its parent switched away, or a decorator aborted it) and resets its state.</summary>
    public void Abort()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        OnAbort();
    }

    /// <summary>A fresh copy of this node — same configuration, no running state, cloned decorators.</summary>
    public BTNode Clone()
    {
        BTNode copy = CloneNode();
        copy.Name = Name;
        foreach (BTDecorator decorator in Decorators)
        {
            copy.Decorators.Add(decorator.Clone());
        }

        return copy;
    }

    protected abstract BTStatus TickInner(BTContext context, float deltaTime);

    protected abstract BTNode CloneNode();

    /// <summary>Reset running state after a Success/Failure. The template calls this exactly once per finish.</summary>
    protected virtual void OnFinished(BTContext context, BTStatus status)
    {
    }

    /// <summary>Reset running state after an <see cref="Abort"/>. Composites abort their running child here.</summary>
    protected virtual void OnAbort()
    {
    }
}

/// <summary>
/// An entry gate on a node — Unreal's <c>UBTDecorator</c>. Evaluated before the node runs, on
/// every tick while it runs (which is why <see cref="AbortRunning"/> exists: a decorator whose
/// condition goes false mid-run either silently fails next entry, or aborts the running node now).
/// </summary>
public abstract class BTDecorator
{
    /// <summary>Flips the evaluation — Unreal's Invert decorator, folded into the base.</summary>
    public bool Invert { get; set; }

    /// <summary>When the condition goes false while the decorated node is running, abort it (and reset its state).</summary>
    public bool AbortRunning { get; set; }

    public bool CanExecute(BTContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        bool result = Evaluate(context);
        return Invert ? !result : result;
    }

    /// <summary>Called when the decorated node finishes (Success, Failure, or abort-by-decorator).</summary>
    public virtual void OnNodeFinished(BTContext context, BTStatus status)
    {
    }

    public BTDecorator Clone()
    {
        BTDecorator copy = CloneDecorator();
        copy.Invert = Invert;
        copy.AbortRunning = AbortRunning;
        return copy;
    }

    protected abstract bool Evaluate(BTContext context);

    protected abstract BTDecorator CloneDecorator();
}

/// <summary>
/// A periodic tick attached to a composite — Unreal's <c>UBTService</c>. Services run on every
/// tick of their composite, before its children, for as long as the composite is being ticked:
/// the place continuous concerns live (tracking a moving target, aiming each frame) while tasks
/// own the discrete steps.
/// </summary>
public abstract class BTService
{
    protected BTService(string? name = null)
    {
        Name = name;
    }

    public string? Name { get; set; }

    public void TickService(BTContext context, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(context);
        OnServiceTick(context, MathF.Max(0f, deltaTime));
    }

    public BTService Clone()
    {
        BTService copy = CloneService();
        copy.Name = Name;
        return copy;
    }

    protected abstract void OnServiceTick(BTContext context, float deltaTime);

    protected abstract BTService CloneService();
}

/// <summary>A node with children and services — the branch of the tree.</summary>
public abstract class BTComposite : BTNode
{
    protected BTComposite()
    {
    }

    protected BTComposite(string? name) : base(name)
    {
    }

    public List<BTNode> Children { get; } = [];

    public List<BTService> Services { get; } = [];

    /// <summary>Attaches a service and returns this composite, for fluent tree building.</summary>
    public BTComposite WithService(BTService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        Services.Add(service);
        return this;
    }

    /// <summary>Attaches a child and returns this composite, for fluent tree building.</summary>
    public BTComposite WithChild(BTNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        Children.Add(child);
        return this;
    }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        foreach (BTService service in Services)
        {
            service.TickService(context, deltaTime);
        }

        return TickChildren(context, deltaTime);
    }

    protected abstract BTStatus TickChildren(BTContext context, float deltaTime);

    protected void CopyChildrenAndServicesTo(BTComposite copy)
    {
        foreach (BTNode child in Children)
        {
            copy.Children.Add(child.Clone());
        }

        foreach (BTService service in Services)
        {
            copy.Services.Add(service.Clone());
        }
    }
}

/// <summary>Runs children in order; the first Failure fails the sequence, all Success succeeds it.</summary>
public sealed class BTSequence : BTComposite
{
    private int _index;

    public BTSequence()
    {
    }

    public BTSequence(params BTNode[] children)
    {
        foreach (BTNode child in children)
        {
            Children.Add(child);
        }
    }

    protected override BTStatus TickChildren(BTContext context, float deltaTime)
    {
        while (_index < Children.Count)
        {
            BTStatus status = Children[_index].Tick(context, deltaTime);
            if (status == BTStatus.Running)
            {
                return BTStatus.Running;
            }

            if (status == BTStatus.Failure)
            {
                return BTStatus.Failure;
            }

            _index++;
        }

        return BTStatus.Success;
    }

    protected override void OnFinished(BTContext context, BTStatus status) => _index = 0;

    protected override void OnAbort()
    {
        if (_index < Children.Count)
        {
            Children[_index].Abort();
        }

        _index = 0;
    }

    protected override BTNode CloneNode()
    {
        BTSequence copy = new();
        CopyChildrenAndServicesTo(copy);
        return copy;
    }
}

/// <summary>Runs children in order; the first Success succeeds the selector, all Failure fails it.</summary>
public sealed class BTSelector : BTComposite
{
    private int _index;

    public BTSelector()
    {
    }

    public BTSelector(params BTNode[] children)
    {
        foreach (BTNode child in children)
        {
            Children.Add(child);
        }
    }

    protected override BTStatus TickChildren(BTContext context, float deltaTime)
    {
        while (_index < Children.Count)
        {
            BTStatus status = Children[_index].Tick(context, deltaTime);
            if (status == BTStatus.Running)
            {
                return BTStatus.Running;
            }

            if (status == BTStatus.Success)
            {
                return BTStatus.Success;
            }

            _index++;
        }

        return BTStatus.Failure;
    }

    protected override void OnFinished(BTContext context, BTStatus status) => _index = 0;

    protected override void OnAbort()
    {
        if (_index < Children.Count)
        {
            Children[_index].Abort();
        }

        _index = 0;
    }

    protected override BTNode CloneNode()
    {
        BTSelector copy = new();
        CopyChildrenAndServicesTo(copy);
        return copy;
    }
}

/// <summary>The leaf of the tree — Unreal's <c>UBTTaskNode</c>.</summary>
public abstract class BTTask : BTNode
{
    protected BTTask(string? name = null) : base(name)
    {
    }
}

/// <summary>Succeeds once <paramref name="duration"/> seconds of ticks have passed; Running until then.</summary>
public sealed class WaitTask : BTTask
{
    private float _elapsed;

    public WaitTask(float duration)
    {
        Duration = MathF.Max(0f, duration);
    }

    public float Duration { get; }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        _elapsed += deltaTime;
        return _elapsed >= Duration ? BTStatus.Success : BTStatus.Running;
    }

    protected override void OnFinished(BTContext context, BTStatus status) => _elapsed = 0f;

    protected override void OnAbort() => _elapsed = 0f;

    protected override BTNode CloneNode() => new WaitTask(Duration);
}

/// <summary>
/// Drives the owner's <see cref="NavMeshAgent"/> to a blackboard point (a Vector3 key, or an
/// Object key's world position) — Unreal's MoveTo task on Unity's agent. Re-destinations only
/// when the goal moved, succeeds inside <see cref="AcceptRadius"/>, fails when no agent exists,
/// no goal is set, or the navmesh reports no path. The agent keeps steering between ticks (the
/// scene steps it), which is what makes a live-updated destination work.
/// </summary>
public sealed class MoveToTask : BTTask
{
    private bool _started;
    private Vector3 _destination;

    public MoveToTask(string? vectorKey = null, string? objectKey = null, float acceptRadius = 0.5f)
    {
        VectorKey = vectorKey;
        ObjectKey = objectKey;
        AcceptRadius = MathF.Max(0f, acceptRadius);
    }

    /// <summary>Blackboard Vector3 key naming the goal. Used when <see cref="ObjectKey"/> is unset.</summary>
    public string? VectorKey { get; set; }

    /// <summary>Blackboard Object key whose owner's world position is the goal. Wins over <see cref="VectorKey"/>.</summary>
    public string? ObjectKey { get; set; }

    public float AcceptRadius { get; set; }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        if (context.Agent is null || context.Owner is null)
        {
            return BTStatus.Failure;
        }

        Vector3? destination = ResolveDestination(context);
        if (destination is null)
        {
            return BTStatus.Failure;
        }

        NavMeshAgent agent = context.Agent;
        if (!_started || (destination.Value - _destination).LengthSquared() > 0.01f)
        {
            if (!agent.SetDestination(destination.Value))
            {
                return BTStatus.Failure;
            }

            _destination = destination.Value;
            _started = true;
        }

        if (Vector3.Distance(context.OwnerPosition, destination.Value) <= AcceptRadius)
        {
            agent.IsStopped = true;
            return BTStatus.Success;
        }

        return agent.PathStatus == NavMeshPathStatus.PathInvalid
            ? BTStatus.Failure
            : BTStatus.Running;
    }

    private Vector3? ResolveDestination(BTContext context)
    {
        Blackboard blackboard = context.Blackboard;
        if (!string.IsNullOrWhiteSpace(ObjectKey))
        {
            GameObject? target = blackboard.GetObject(ObjectKey);
            return target?.Transform.WorldPosition;
        }

        if (!string.IsNullOrWhiteSpace(VectorKey) && blackboard.Has(VectorKey))
        {
            return blackboard.GetVector(VectorKey);
        }

        return null;
    }

    protected override void OnFinished(BTContext context, BTStatus status) => _started = false;

    protected override void OnAbort() => _started = false;

    protected override BTNode CloneNode() => new MoveToTask(VectorKey, ObjectKey, AcceptRadius);
}

/// <summary>Writes a bool blackboard key, then succeeds — the tree's way to publish driver state.</summary>
public sealed class SetBoolTask : BTTask
{
    public SetBoolTask(string key, bool value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Value = value;
    }

    public string Key { get; }

    public bool Value { get; }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        context.Blackboard.SetBool(Key, Value);
        return BTStatus.Success;
    }

    protected override BTNode CloneNode() => new SetBoolTask(Key, Value);
}

/// <summary>Writes a float blackboard key, then succeeds.</summary>
public sealed class SetFloatTask : BTTask
{
    public SetFloatTask(string key, float value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Value = value;
    }

    public string Key { get; }

    public float Value { get; }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        context.Blackboard.SetFloat(Key, Value);
        return BTStatus.Success;
    }

    protected override BTNode CloneNode() => new SetFloatTask(Key, Value);
}

/// <summary>Writes an int blackboard key, then succeeds.</summary>
public sealed class SetIntTask : BTTask
{
    public SetIntTask(string key, int value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Value = value;
    }

    public string Key { get; }

    public int Value { get; }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        context.Blackboard.SetInt(Key, Value);
        return BTStatus.Success;
    }

    protected override BTNode CloneNode() => new SetIntTask(Key, Value);
}

/// <summary>
/// A task defined by a delegate — the seam where game code (aim, fire, loot) plugs into a tree
/// built in C#. The delegate is shared by clones, so it must be stateless: keep per-actor state
/// on the blackboard, not in a captured variable (the Lootopia bot behavior does this).
/// Code-built only; a saved <c>.behavior</c> asset cannot serialize a delegate.
/// </summary>
public sealed class CustomTask : BTTask
{
    private readonly Func<BTContext, float, BTStatus> _tick;
    private readonly Action<BTContext>? _abort;
    private BTContext? _lastContext;

    public CustomTask(string name, Func<BTContext, float, BTStatus> tick, Action<BTContext>? abort = null) : base(name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _tick = tick ?? throw new ArgumentNullException(nameof(tick));
        _abort = abort;
    }

    protected override BTStatus TickInner(BTContext context, float deltaTime)
    {
        _lastContext = context;
        return _tick(context, deltaTime);
    }

    protected override void OnAbort()
    {
        if (_abort is not null && _lastContext is not null)
        {
            _abort(_lastContext);
        }
    }

    protected override BTNode CloneNode() => new CustomTask(Name ?? "Custom", _tick, _abort);
}

/// <summary>A service defined by a delegate. Same statelessness rule as <see cref="CustomTask"/>.</summary>
public sealed class CustomService : BTService
{
    private readonly Action<BTContext, float> _tick;

    public CustomService(string name, Action<BTContext, float> tick) : base(name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _tick = tick ?? throw new ArgumentNullException(nameof(tick));
    }

    protected override void OnServiceTick(BTContext context, float deltaTime) => _tick(context, deltaTime);

    protected override BTService CloneService() => new CustomService(Name ?? "Custom", _tick);
}

/// <summary>
/// Copies an Object key's world position into a Vector3 key every service tick (the owner's
/// position when the object is unset) — Unreal's common "update move target" service, and the
/// bridge that lets a <see cref="MoveToTask"/> chase a live target through a Vector3 key.
/// </summary>
public sealed class MoveTargetService : BTService
{
    public MoveTargetService(string objectKey, string vectorKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(vectorKey);
        ObjectKey = objectKey;
        VectorKey = vectorKey;
    }

    public string ObjectKey { get; }

    public string VectorKey { get; }

    protected override void OnServiceTick(BTContext context, float deltaTime)
    {
        GameObject? target = context.Blackboard.GetObject(ObjectKey);
        context.Blackboard.SetVector(VectorKey, target?.Transform.WorldPosition ?? context.OwnerPosition);
    }

    protected override BTService CloneService() => new MoveTargetService(ObjectKey, VectorKey);
}

/// <summary>Passes while a blackboard bool equals the expected value.</summary>
public sealed class BlackboardBoolDecorator : BTDecorator
{
    public BlackboardBoolDecorator(string key, bool expected = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Expected = expected;
    }

    public string Key { get; }

    public bool Expected { get; }

    protected override bool Evaluate(BTContext context) =>
        context.Blackboard.GetBool(Key) == Expected;

    protected override BTDecorator CloneDecorator() => new BlackboardBoolDecorator(Key, Expected);
}

/// <summary>Passes while a blackboard float compares true against a constant.</summary>
public sealed class BlackboardCompareDecorator : BTDecorator
{
    public BlackboardCompareDecorator(string key, BTCompareOp op, float value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Op = op;
        Value = value;
    }

    public string Key { get; }

    public BTCompareOp Op { get; }

    public float Value { get; }

    protected override bool Evaluate(BTContext context)
    {
        float actual = context.Blackboard.GetFloat(Key);
        return Op switch
        {
            BTCompareOp.Less => actual < Value,
            BTCompareOp.LessEqual => actual <= Value,
            BTCompareOp.Greater => actual > Value,
            BTCompareOp.GreaterEqual => actual >= Value,
            BTCompareOp.Equal => actual == Value,
            BTCompareOp.NotEqual => actual != Value,
            _ => false,
        };
    }

    protected override BTDecorator CloneDecorator() => new BlackboardCompareDecorator(Key, Op, Value);
}

/// <summary>Passes while the owner is within a distance band of an Object key's owner.</summary>
public sealed class InRangeDecorator : BTDecorator
{
    public InRangeDecorator(string objectKey, float maxDistance, float minDistance = 0f)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);
        ObjectKey = objectKey;
        MaxDistance = MathF.Max(0f, maxDistance);
        MinDistance = MathF.Max(0f, minDistance);
    }

    public string ObjectKey { get; }

    public float MaxDistance { get; }

    public float MinDistance { get; }

    protected override bool Evaluate(BTContext context)
    {
        GameObject? target = context.Blackboard.GetObject(ObjectKey);
        if (target is null)
        {
            return false;
        }

        float distance = Vector3.Distance(context.OwnerPosition, target.Transform.WorldPosition);
        return distance >= MinDistance && distance <= MaxDistance;
    }

    protected override BTDecorator CloneDecorator() => new InRangeDecorator(ObjectKey, MaxDistance, MinDistance);
}

/// <summary>
/// Passes only when at least <see cref="Duration"/> seconds (tree clock) have passed since the
/// decorated node last finished. The first entry always passes — seed an initial delay through
/// the blackboard instead (Lootopia bots seed their first-shot cooldown that way).
/// </summary>
public sealed class CooldownDecorator : BTDecorator
{
    private float _readyAt = float.NegativeInfinity;

    public CooldownDecorator(float duration)
    {
        Duration = MathF.Max(0f, duration);
    }

    public float Duration { get; }

    protected override bool Evaluate(BTContext context) => context.Elapsed >= _readyAt;

    public override void OnNodeFinished(BTContext context, BTStatus status)
    {
        _readyAt = context.Elapsed + Duration;
    }

    protected override BTDecorator CloneDecorator() => new CooldownDecorator(Duration);
}

/// <summary>
/// A behavior tree asset: a root node, the blackboard schema its instances seed from, and —
/// when loaded or saved from disk — its file identity. The asset is configuration only; running
/// it means <see cref="CreateInstance"/>, which clones the node graph (running state must never
/// be shared between two actors ticking the same tree at different cursors).
/// </summary>
public sealed class BehaviorTree
{
    private string _name;

    public BehaviorTree(string name, BTNode root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
        Root = root ?? throw new ArgumentNullException(nameof(root));
    }

    /// <summary>The tree's asset name. Settable so an editor (or a rename in code) can retitle the asset in place.</summary>
    public string Name
    {
        get => _name;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _name = value;
        }
    }

    /// <summary>Free-text notes carried into the <c>.behavior</c> file beside the graph — what the tree is for, in the author's words.</summary>
    public string Description { get; set; } = string.Empty;

    public BTNode Root { get; set; }

    /// <summary>The blackboard schema every instance seeds from, in declaration order.</summary>
    public List<BlackboardEntryDefinition> BlackboardSchema { get; } = [];

    /// <summary>Where this tree was loaded from / saved to (<c>.behavior</c> file), or empty for a code-built tree.</summary>
    public string AssetPath { get; set; } = string.Empty;

    public string AssetGuid { get; set; } = string.Empty;

    /// <summary>Declares a blackboard key on this tree's schema and returns the tree, for fluent building.</summary>
    public BehaviorTree WithBlackboardEntry(BlackboardEntryDefinition entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        BlackboardSchema.Add(entry);
        return this;
    }

    /// <summary>A runnable copy: cloned nodes, a blackboard seeded from the schema, a zeroed clock.</summary>
    public BehaviorTreeInstance CreateInstance() => new(this);
}

/// <summary>One actor's run of a <see cref="BehaviorTree"/>: the cloned graph, its blackboard, its clock.</summary>
public sealed class BehaviorTreeInstance
{
    internal BehaviorTreeInstance(BehaviorTree tree)
    {
        Tree = tree;
        Root = tree.Root.Clone();
        Blackboard = new Blackboard(tree.BlackboardSchema);
    }

    public BehaviorTree Tree { get; }

    public BTNode Root { get; }

    public Blackboard Blackboard { get; }

    /// <summary>Tree-clock seconds since this instance started ticking.</summary>
    public float Elapsed { get; private set; }

    public BTStatus? LastStatus { get; private set; }

    /// <summary>Advances the clock and ticks the root once.</summary>
    public BTStatus Tick(BTContext context, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dt = MathF.Max(0f, deltaTime);
        Elapsed += dt;
        context.Elapsed = Elapsed;
        context.DeltaTime = dt;
        LastStatus = Root.Tick(context, dt);
        return LastStatus.Value;
    }

    /// <summary>Aborts whatever branch is running (resetting node cursors/timers). The clock keeps running.</summary>
    public void Abort() => Root.Abort();
}

/// <summary>Small factories for the common shapes, so code-built trees read like the assets they mirror.</summary>
public static class BT
{
    public static BTSequence Sequence(params BTNode[] children) => new(children);

    public static BTSelector Selector(params BTNode[] children) => new(children);

    public static WaitTask Wait(float seconds) => new(seconds);

    public static MoveToTask MoveToVector(string vectorKey, float acceptRadius = 0.5f) =>
        new(vectorKey: vectorKey, acceptRadius: acceptRadius);

    public static MoveToTask MoveToObject(string objectKey, float acceptRadius = 0.5f) =>
        new(objectKey: objectKey, acceptRadius: acceptRadius);

    public static CustomTask Custom(string name, Func<BTContext, float, BTStatus> tick, Action<BTContext>? abort = null) =>
        new(name, tick, abort);

    public static CustomService Service(string name, Action<BTContext, float> tick) =>
        new(name, tick);
}
