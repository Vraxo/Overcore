using Overcore.AI;
using Overcore.Core;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Poses the aim marker a <c>MultiAimConstraint</c> rig reads, from the aim angles an
/// <see cref="AIController"/> blackboard already carries — the script-side half of the
/// Lootopia aim port in <c>docs/rigging.md</c> §5 ("a script parks an empty object on the aim
/// point every frame"). Each tick it reads the yaw/pitch keys (Unreal-style world angles in
/// radians, <c>atan2(x, z)</c> yaw — the convention <c>LootopiaBotController</c> publishes
/// as <c>AimYaw</c>/<c>AimPitch</c>) and parks <see cref="AimTarget"/> at
/// <c>owner + AimHeight + direction × AimDistance</c>, optionally damped. Rig constraints aimed
/// at that marker then bend spine/neck/head/arm exactly as the hand-driven prototype does;
/// this component knows nothing about bones, which is the point.
/// </summary>
/// <remarks>
/// When the blackboard's aiming flag is false (or no controller is found), the marker parks
/// ahead of the owner's facing at level pitch — the hip-fire rest pose the rig settles into
/// between engagements. Leave <see cref="AimTarget"/> unset to auto-create a child marker named
/// "AimTarget" in <see cref="Start"/>; assign one when the rig's constraints already point at a
/// specific object (a scene-level crosshair, say). Put this on the same object as the
/// <see cref="AIController"/> and the <see cref="RigBuilder"/>-driven rig, or set
/// <see cref="Controller"/> explicitly.
/// </remarks>
public sealed class AIAimTarget : Script
{
    /// <summary>The controller whose blackboard is read. Auto-resolved on this object (then its parent) in <see cref="Start"/>.</summary>
    public AIController? Controller { get; set; }

    /// <summary>The marker the rig aims at. Auto-created as a child named "AimTarget" in <see cref="Start"/> when unset.</summary>
    public GameObject? AimTarget { get; set; }

    /// <summary>Blackboard float key holding the world aim yaw, radians (<c>atan2(x, z)</c>).</summary>
    public string YawKey { get; set; } = "AimYaw";

    /// <summary>Blackboard float key holding the aim pitch, radians (positive aims up).</summary>
    public string PitchKey { get; set; } = "AimPitch";

    /// <summary>Blackboard bool key saying whether the actor currently considers itself aiming.</summary>
    public string AimingKey { get; set; } = "Aiming";

    /// <summary>Height above the owner's origin the aim ray starts (the chest/eyes).</summary>
    public float AimHeight { get; set; } = 1.3f;

    /// <summary>How far ahead of the owner the marker parks, metres.</summary>
    public float AimDistance { get; set; } = 8f;

    /// <summary>Exponential damping rate toward the commanded direction (0 = snap). Lootopia steadies its ADS reference the same way.</summary>
    public float Smoothing { get; set; } = 10f;

    /// <summary>The (possibly damped) world aim direction currently posed, unit length.</summary>
    [HideInInspector]
    public Vector3 AimDirection { get; private set; } = new(0f, 0f, -1f);

    /// <summary>Whether the last tick read a true aiming flag from the blackboard.</summary>
    [HideInInspector]
    public bool IsAiming { get; private set; }

    private Vector3 _direction = new(0f, 0f, -1f);

    public override void Start()
    {
        base.Start();
        Controller ??= GameObject?.GetComponent<AIController>()
            ?? GameObject?.GetComponentInParent<AIController>();

        if (GameObject is not null)
        {
            Vector3 forward = Transform.Forward;
            if (forward.LengthSquared() > 1e-8f)
            {
                _direction = Vector3.Normalize(forward);
                AimDirection = _direction;
            }
        }

        AimTarget ??= CreateMarker();
    }

    public override void Update(float deltaTime)
    {
        base.Update(deltaTime);
        if (GameObject is null)
        {
            return;
        }

        AimTarget ??= CreateMarker();
        if (AimTarget is null)
        {
            return;
        }

        Controller ??= GameObject.GetComponent<AIController>()
            ?? GameObject.GetComponentInParent<AIController>();

        float yaw;
        float pitch;
        IsAiming = false;
        if (Controller is not null && TryGetBool(AimingKey, out bool aiming) && aiming)
        {
            Blackboard blackboard = Controller.Blackboard;
            yaw = GetFloatOr(blackboard, YawKey, 0f);
            pitch = GetFloatOr(blackboard, PitchKey, 0f);
            IsAiming = true;
        }
        else
        {
            Vector3 forward = Transform.Forward;
            yaw = MathF.Atan2(forward.X, forward.Z);
            pitch = 0f;
        }

        float cosPitch = MathF.Cos(pitch);
        Vector3 desired = new(
            MathF.Sin(yaw) * cosPitch,
            MathF.Sin(pitch),
            MathF.Cos(yaw) * cosPitch);

        float dt = MathF.Max(0f, deltaTime);
        if (Smoothing > 0f && dt > 0f)
        {
            float blend = 1f - MathF.Exp(-Smoothing * dt);
            Vector3 next = Vector3.Lerp(_direction, desired, blend);
            if (next.LengthSquared() > 1e-8f)
            {
                _direction = Vector3.Normalize(next);
            }
        }
        else
        {
            _direction = desired;
        }

        AimDirection = _direction;
        Vector3 origin = Transform.WorldPosition + new Vector3(0f, AimHeight, 0f);
        AimTarget.Transform.WorldPosition = origin + (_direction * AimDistance);
    }

    private GameObject? CreateMarker()
    {
        if (GameObject is null)
        {
            return null;
        }

        GameObject marker = new("AimTarget");
        marker.Transform.SetParent(Transform, worldPositionStays: false);
        return marker;
    }

    private bool TryGetBool(string key, out bool value)
    {
        value = false;
        if (Controller is null || string.IsNullOrWhiteSpace(key) || !Controller.Blackboard.Has(key))
        {
            return false;
        }

        value = Controller.Blackboard.GetBool(key);
        return true;
    }

    private static float GetFloatOr(Blackboard blackboard, string key, float fallback) =>
        !string.IsNullOrWhiteSpace(key) && blackboard.Has(key)
            ? blackboard.GetFloat(key)
            : fallback;
}
