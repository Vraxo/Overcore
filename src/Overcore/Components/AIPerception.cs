using Overcore.Core;
using Overcore.Core.Physics;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Sight perception — Unreal's <c>UAIPerceptionComponent</c> sight sense, scoped to what a
/// third-person shooter bot needs. Registered targets are sensed while they are in range, inside
/// the owner's facing cone, and visible (a physics raycast that nothing but the owner/target
/// themselves blocks). The nearest sensed target becomes <see cref="CurrentTarget"/>, is raised
/// through <see cref="TargetPerceived"/> on transitions, and is published to the owner's
/// <see cref="AIController"/> blackboard as <c>Target</c>/<c>TargetKnown</c> (plus
/// <c>LastKnownTargetPosition</c>, kept after the target is forgotten).
/// </summary>
/// <remarks>
/// Memory follows Unreal: a target that leaves sight stays sensed until <see cref="LoseSightTime"/>
/// passes without a fresh sense, and the acquire range is <see cref="SightRange"/> while the lose
/// range is <see cref="LoseSightRange"/> (hysteresis, so a target hovering at the edge does not
/// flicker). Scans are throttled by <see cref="PerceptionInterval"/>; tests and custom senses can
/// bypass the raycast through <see cref="LineOfSightOverride"/>, and other senses (sound, script
/// stimuli) enter through <see cref="ReportStimulus"/> — the same stimulus door Unreal senses use.
/// Hearing rides that door too: <see cref="ReportSound"/> (a gunshot, a footstep, a scripted noise)
/// senses its source inside <see cref="HearingRange"/> scaled by loudness, remembers it for
/// <see cref="HearingMemoryTime"/>, and publishes <c>HeardTarget</c>/<c>TargetHeard</c>/
/// <c>LastHeardPosition</c> beside the sight keys — heard targets count as perceived (the bot
/// investigates them), while the cover raycast still decides whether shots are fired. Hearing
/// has no occlusion: walls attenuate nothing today, range is the whole model.
/// </remarks>
public sealed class AIPerception : Script
{
    /// <summary>Acquisition range in metres (root to root).</summary>
    public float SightRange { get; set; } = 20f;

    /// <summary>Range past which an already-sensed target is dropped. Zero means "same as <see cref="SightRange"/>".</summary>
    public float LoseSightRange { get; set; }

    /// <summary>Half-angle of the sight cone, in degrees. The owner's facing is its flattened forward.</summary>
    public float SightHalfAngle { get; set; } = 60f;

    /// <summary>Seconds a target stays sensed after the last successful sense (stimulus memory).</summary>
    public float LoseSightTime { get; set; } = 3f;

    /// <summary>Height above the owner's origin the sight ray starts (the eyes).</summary>
    public float EyeHeight { get; set; } = 1.3f;

    /// <summary>Height above a target's origin the sight ray aims at (the chest).</summary>
    public float TargetHeight { get; set; } = 1.0f;

    /// <summary>Seconds between scans. Smaller is snappier and dearer; 0.1 is the usual budget.</summary>
    public float PerceptionInterval { get; set; } = 0.1f;

    /// <summary>
    /// Hearing range in metres at full loudness (<see cref="ReportSound"/> scales it by the sound's
    /// loudness). Zero disables hearing — the sense exists only when a game feeds it sounds.
    /// </summary>
    public float HearingRange { get; set; }

    /// <summary>
    /// Seconds a heard stimulus stays sensed after the last sound from that source. When it lapses
    /// the usual sight memory (<see cref="LoseSightTime"/>) still applies before the target clears.
    /// </summary>
    public float HearingMemoryTime { get; set; } = 4f;

    /// <summary>Whether the cone/range test must also pass an unblocked line-of-sight raycast.</summary>
    public bool UseLineOfSight { get; set; } = true;

    /// <summary>Layers the sight ray sees. Default: everything.</summary>
    public int LineOfSightLayerMask { get; set; } = ~0;

    /// <summary>
    /// Replaces the physics raycast: given eye and target-chest world positions, true when the
    /// target can be seen. Null (the default) casts a real ray. Headless tests inject a stub.
    /// </summary>
    [HideInInspector]
    public Func<Vector3, Vector3, bool>? LineOfSightOverride { get; set; }

    private readonly List<GameObject> _targets = [];
    private readonly HashSet<GameObject> _sensed = [];
    private readonly Dictionary<GameObject, float> _lastSensedAt = new();
    private readonly Dictionary<GameObject, Vector3> _lastSensedPositions = new();
    private readonly Dictionary<GameObject, float> _lastHeardAt = new();
    private readonly Dictionary<GameObject, Vector3> _heardPositions = new();
    private float _elapsed;
    private float _scanAccumulator;
    private AIController? _controller;
    private bool _controllerResolved;

    /// <summary>The nearest currently sensed target (memory included), or null.</summary>
    [HideInInspector]
    public GameObject? CurrentTarget { get; private set; }

    /// <summary>The nearest source heard within <see cref="HearingMemoryTime"/>, or null when nothing is ringing in the ears.</summary>
    [HideInInspector]
    public GameObject? CurrentHeardTarget { get; private set; }

    /// <summary>Raised on transitions only: (target, sensed). Memory expiry after it keeps the flicker down.</summary>
    public event Action<GameObject, bool>? TargetPerceived;

    /// <summary>Raised for every accepted sound: (source, position, loudness). Hearing-range misses raise nothing.</summary>
    public event Action<GameObject, Vector3, float>? SoundHeard;

    /// <summary>Registers an object for scanning (idempotent). Registration alone senses nothing until the next scan.</summary>
    public void RegisterTarget(GameObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!_targets.Contains(target))
        {
            _targets.Add(target);
        }
    }

    /// <summary>Stops scanning a target; if it was sensed, that loss is reported immediately.</summary>
    public void UnregisterTarget(GameObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _targets.Remove(target);
        _lastHeardAt.Remove(target);
        _heardPositions.Remove(target);
        if (_sensed.Remove(target))
        {
            _lastSensedAt.Remove(target);
            _lastSensedPositions.Remove(target);
            TargetPerceived?.Invoke(target, false);
            RefreshCurrentTarget();
        }
    }

    /// <summary>All registered scan targets, in registration order.</summary>
    public IReadOnlyList<GameObject> RegisteredTargets => _targets;

    public bool IsSensed(GameObject target) =>
        target is not null && _sensed.Contains(target);

    /// <summary>True while <paramref name="target"/> was heard within <see cref="HearingMemoryTime"/>.</summary>
    public bool IsHeard(GameObject target) =>
        target is not null && IsHeardFresh(target);

    private bool IsHeardFresh(GameObject target) =>
        _lastHeardAt.TryGetValue(target, out float heardAt) && _elapsed - heardAt <= HearingMemoryTime;

    /// <summary>
    /// Feeds a stimulus from outside the sight sense — a hearing event, a scripted reveal, a test.
    /// Sensed stimuli refresh the memory clock; losing one through here is immediate (no memory grace).
    /// </summary>
    public void ReportStimulus(GameObject target, bool sensed)
    {
        ArgumentNullException.ThrowIfNull(target);
        RegisterTarget(target);
        if (sensed)
        {
            _lastSensedAt[target] = _elapsed;
            _lastSensedPositions[target] = target.Transform.WorldPosition;
            if (_sensed.Add(target))
            {
                TargetPerceived?.Invoke(target, true);
            }
        }
        else if (_sensed.Remove(target))
        {
            _lastSensedAt.Remove(target);
            _lastSensedPositions.Remove(target);
            _lastHeardAt.Remove(target);
            _heardPositions.Remove(target);
            TargetPerceived?.Invoke(target, false);
        }

        RefreshCurrentTarget();
    }

    /// <summary>
    /// Feeds the hearing sense: a sound made by <paramref name="source"/> at <paramref name="position"/>
    /// with the given loudness (1 = full <see cref="HearingRange"/>, 0.25 = a quarter of it). An accepted
    /// sound registers the source for scanning, senses it (heard targets are perceived targets — the
    /// tree investigates, the cover check still gates fire), refreshes its hearing and sense memory,
    /// and raises <see cref="SoundHeard"/>. Returns whether the sound was inside earshot; with
    /// <see cref="HearingRange"/> at 0 the sense is off and every sound is refused.
    /// </summary>
    public bool ReportSound(GameObject source, Vector3 position, float loudness = 1f)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (HearingRange <= 0f)
        {
            return false;
        }

        float clampedLoudness = Math.Clamp(loudness, 0f, 1f);
        Vector3 ownerPosition = GameObject?.Transform.WorldPosition ?? Vector3.Zero;
        if (Vector3.Distance(ownerPosition, position) > HearingRange * clampedLoudness)
        {
            return false;
        }

        RegisterTarget(source);
        _lastHeardAt[source] = _elapsed;
        _heardPositions[source] = position;
        _lastSensedAt[source] = _elapsed;
        _lastSensedPositions[source] = position;
        if (_sensed.Add(source))
        {
            TargetPerceived?.Invoke(source, true);
        }

        SoundHeard?.Invoke(source, position, clampedLoudness);
        RefreshCurrentTarget();
        return true;
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        _elapsed += MathF.Max(0f, deltaTime);
        _scanAccumulator += MathF.Max(0f, deltaTime);
        float interval = MathF.Max(0.001f, PerceptionInterval);
        if (_scanAccumulator < interval)
        {
            return;
        }

        _scanAccumulator = 0f;
        Scan();
    }

    public override void OnDestroy()
    {
        _targets.Clear();
        _sensed.Clear();
        _lastSensedAt.Clear();
        _lastSensedPositions.Clear();
        _lastHeardAt.Clear();
        _heardPositions.Clear();
        CurrentTarget = null;
        CurrentHeardTarget = null;
        base.OnDestroy();
    }

    private void Scan()
    {
        if (GameObject is null || _targets.Count == 0)
        {
            return;
        }

        Vector3 ownerPosition = Transform.WorldPosition;
        Vector3 eye = ownerPosition + new Vector3(0f, EyeHeight, 0f);
        Vector3 forward = Transform.Forward;
        Vector3 flatForward = new(forward.X, 0f, forward.Z);
        bool hasFacing = flatForward.LengthSquared() > 1e-8f;
        if (hasFacing)
        {
            flatForward = Vector3.Normalize(flatForward);
        }

        float loseRange = LoseSightRange > 0f ? LoseSightRange : SightRange;

        foreach (GameObject target in _targets.ToArray())
        {
            Vector3 targetPosition = target.Transform.WorldPosition;
            float distance = Vector3.Distance(ownerPosition, targetPosition);
            bool wasSensed = _sensed.Contains(target);
            float rangeLimit = wasSensed ? loseRange : SightRange;

            bool inRange = distance <= rangeLimit;
            bool inCone = !inRange || !hasFacing || IsInsideCone(ownerPosition, targetPosition, flatForward);
            bool seenNow = inRange && inCone &&
                (!UseLineOfSight || HasLineOfSight(eye, targetPosition + new Vector3(0f, TargetHeight, 0f), target));

            // Hearing holds a target sensed while its memory is fresh — at any bearing, through
            // walls (range is the whole model today; occlusion is a documented gap, not a silent one).
            bool heardNow = IsHeardFresh(target);
            if (!heardNow)
            {
                _lastHeardAt.Remove(target);
                _heardPositions.Remove(target);
            }

            bool sensedNow = seenNow || heardNow;
            if (sensedNow)
            {
                _lastSensedAt[target] = _elapsed;
                // Where it was sensed, not where it is now: while memory holds a lost target,
                // LastKnownTargetPosition keeps pointing at the last actual sighting (or the
                // last heard position, for a target only ever heard).
                _lastSensedPositions[target] = seenNow
                    ? targetPosition
                    : _heardPositions.GetValueOrDefault(target, targetPosition);
                if (_sensed.Add(target))
                {
                    TargetPerceived?.Invoke(target, true);
                }
            }
            else if (wasSensed &&
                _elapsed - _lastSensedAt.GetValueOrDefault(target, _elapsed) > LoseSightTime)
            {
                _sensed.Remove(target);
                _lastSensedAt.Remove(target);
                _lastSensedPositions.Remove(target);
                TargetPerceived?.Invoke(target, false);
            }
        }

        RefreshCurrentTarget();
    }

    private bool IsInsideCone(Vector3 ownerPosition, Vector3 targetPosition, Vector3 flatForward)
    {
        Vector3 toTarget = targetPosition - ownerPosition;
        Vector3 flatToTarget = new(toTarget.X, 0f, toTarget.Z);
        if (flatToTarget.LengthSquared() < 1e-8f)
        {
            return true;
        }

        float dot = Math.Clamp(Vector3.Dot(flatForward, Vector3.Normalize(flatToTarget)), -1f, 1f);
        float angleDegrees = MathF.Acos(dot) * (180f / MathF.PI);
        return angleDegrees <= SightHalfAngle;
    }

    private bool HasLineOfSight(Vector3 eye, Vector3 targetChest, GameObject target)
    {
        if (LineOfSightOverride is not null)
        {
            return LineOfSightOverride(eye, targetChest);

        }

        Vector3 delta = targetChest - eye;
        float distance = delta.Length();
        if (distance <= 1e-3f)
        {
            return true;
        }

        RaycastHit[] hits = Physics.RaycastAll(
            eye, delta / distance, distance, LineOfSightLayerMask, QueryTriggerInteraction.Ignore);
        foreach (RaycastHit hit in hits)
        {
            GameObject? hitObject = hit.Collider?.GameObject;
            if (hitObject is null || ReferenceEquals(hitObject, GameObject) || ReferenceEquals(hitObject, target))
            {
                continue;
            }

            if (hit.Distance < distance - 0.05f)
            {
                return false;
            }
        }

        return true;
    }

    private void RefreshCurrentTarget()
    {
        GameObject? nearest = null;
        float nearestDistance = float.PositiveInfinity;
        Vector3 ownerPosition = GameObject?.Transform.WorldPosition ?? Vector3.Zero;
        foreach (GameObject candidate in _sensed)
        {
            float distance = Vector3.Distance(ownerPosition, candidate.Transform.WorldPosition);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = candidate;
            }
        }

        GameObject? nearestHeard = null;
        float nearestHeardDistance = float.PositiveInfinity;
        foreach (GameObject candidate in _lastHeardAt.Keys.ToArray())
        {
            if (!IsHeardFresh(candidate))
            {
                _lastHeardAt.Remove(candidate);
                _heardPositions.Remove(candidate);
                continue;
            }

            float distance = Vector3.Distance(ownerPosition, _heardPositions.GetValueOrDefault(candidate, candidate.Transform.WorldPosition));
            if (distance < nearestHeardDistance)
            {
                nearestHeardDistance = distance;
                nearestHeard = candidate;
            }
        }

        CurrentTarget = nearest;
        CurrentHeardTarget = nearestHeard;
        PublishToController(nearest, nearestHeard);
    }

    private void PublishToController(GameObject? target, GameObject? heardTarget)
    {
        if (!_controllerResolved)
        {
            _controllerResolved = true;
            _controller = GameObject?.GetComponent<AIController>()
                ?? GameObject?.GetComponentInParent<AIController>();
        }

        if (_controller is null)
        {
            return;
        }

        _controller.Blackboard.SetObject("Target", target);
        _controller.Blackboard.SetBool("TargetKnown", target is not null);
        if (target is not null)
        {
            // Kept (not cleared) when the target is forgotten: "where it was last seen" is the
            // whole point of the key — a tree investigating a lost target reads it after Target clears.
            Vector3 lastSensed = _lastSensedPositions.GetValueOrDefault(target, target.Transform.WorldPosition);
            _controller.Blackboard.SetVector("LastKnownTargetPosition", lastSensed);
        }

        _controller.Blackboard.SetObject("HeardTarget", heardTarget);
        _controller.Blackboard.SetBool("TargetHeard", heardTarget is not null);
        if (heardTarget is not null && _heardPositions.TryGetValue(heardTarget, out Vector3 heardPosition))
        {
            _controller.Blackboard.SetVector("LastHeardPosition", heardPosition);
        }
    }
}
