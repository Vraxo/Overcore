using Overcore.Animation;
using Overcore.Core;
using System.Collections.Generic;
using System.Numerics;

namespace Overcore.Components;

/// <summary>Where a <see cref="MultiAimConstraint"/>'s up direction comes from — Unity's <c>WorldUpType</c>.</summary>
public enum RigWorldUpType
{
    /// <summary>The constraint's <see cref="MultiAimConstraint.WorldUp"/> direction, in world space.</summary>
    Scene,

    /// <summary>The target object's own up: its local +Y carried into world space each frame.</summary>
    Target,

    /// <summary>The driven bone's parent's up axis: the aim rolls with the body that carries the bone.</summary>
    Object,

    /// <summary>No roll correction: the bone aims, and its twist is whatever the shortest swing leaves.</summary>
    None,
}

/// <summary>
/// Turns one bone so an axis of its own points at a target — Unity Animation Rigging's
/// <c>MultiAimConstraint</c>. A rifle aim is its textbook case: the spine, neck and head each take a
/// share of the swing onto the crosshair direction (through their weights, over the builder's
/// iterations), and the weapon socket hanging under the hand follows whatever the chain decided.
/// </summary>
/// <remarks>
/// <see cref="AimAxis"/> and <see cref="UpAxis"/> are directions in the driven bone's local space —
/// the engine's forward, <c>-Z</c>, and up, <c>+Y</c>, by default, matching a bone modelled facing
/// down its -Z. The target is an object read live each evaluation: a script that parks an empty
/// object on the aim point every frame (where the crosshair looks, where a gun's forend sits) drives
/// the constraint without touching the solver. At weight one the aim axis lands on the target
/// exactly; the up axis lands in the plane the world up defines, as a roll about the aim direction.
/// </remarks>
public sealed class MultiAimConstraint : RigConstraint
{
    /// <summary>The bone that turns.</summary>
    public GameObject? DrivenBone { get; set; }

    /// <summary>The object whose world position the aim axis points at. Null aims nowhere.</summary>
    public GameObject? Target { get; set; }

    /// <summary>World-space offset added to the target's position.</summary>
    public Vector3 TargetOffset { get; set; }

    /// <summary>The driven bone's local axis that points at the target. Defaults to the engine forward, -Z.</summary>
    public Vector3 AimAxis { get; set; } = new(0f, 0f, -1f);

    /// <summary>The driven bone's local axis that the up correction rolls toward the world up. Defaults to +Y.</summary>
    public Vector3 UpAxis { get; set; } = Vector3.UnitY;

    /// <summary>Where the desired up direction comes from. Defaults to the scene direction below.</summary>
    public RigWorldUpType WorldUpType { get; set; } = RigWorldUpType.Scene;

    /// <summary>The world up direction for <see cref="RigWorldUpType.Scene"/>. Defaults to +Y.</summary>
    public Vector3 WorldUp { get; set; } = Vector3.UnitY;

    internal override IEnumerable<Transform> DrivenTransforms()
    {
        if (DrivenBone is not null)
        {
            yield return DrivenBone.Transform;
        }
    }

    internal override void ApplyConstraint(RigBuilder builder, float effectiveWeight)
    {
        if (DrivenBone is null || Target is null)
        {
            return;
        }

        Transform bone = DrivenBone.Transform;
        Vector3 targetPos = Target.Transform.WorldPosition + TargetOffset;

        Vector3? worldUp = WorldUpType switch
        {
            RigWorldUpType.Scene => WorldUp,
            RigWorldUpType.Target => Vector3.Transform(Vector3.UnitY, Target.Transform.WorldRotation),
            RigWorldUpType.Object => bone.Parent is { } parent
                ? Vector3.Transform(UpAxis, parent.WorldRotation)
                : WorldUp,
            _ => null,
        };

        RigMath.AimAt(bone, targetPos, AimAxis, UpAxis, worldUp, effectiveWeight);
    }
}
