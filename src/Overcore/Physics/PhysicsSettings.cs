using Overcore.Core;
using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>
/// Global physics settings: gravity, fixed-step timing, and query defaults.
/// </summary>
internal static class PhysicsSettings
{
    private static Vector3 _gravity = PhysicsSystem.DefaultGravity;
    private static bool _queriesHitTriggers = true;

    /// <summary>
    /// Gravity, in metres per second squared, applied to every dynamic body. Setting it reaches the running world
    /// on its next step.
    /// </summary>
    public static Vector3 Gravity
    {
        get => PhysicsSystem.Active?.Gravity ?? _gravity;
        set
        {
            _gravity = value;

            if (PhysicsSystem.Active is { } world)
            {
                world.Gravity = value;
            }
        }
    }

    /// <summary>True when queries report colliders marked <see cref="Collider.IsTrigger"/>; true by default, as in Unity.</summary>
    public static bool QueriesHitTriggers
    {
        get => _queriesHitTriggers;
        set => _queriesHitTriggers = value;
    }

    /// <summary>The layers a query looks at unless it is told otherwise: everything but <see cref="Layers.IgnoreRaycast"/>.</summary>
    public static int DefaultRaycastLayers => ~(1 << Layers.IgnoreRaycast);

    /// <summary>Every layer.</summary>
    public static int AllLayers => ~0;

    /// <summary>Where the physics world keeps its fixed step, in seconds. Shorthand for <see cref="PhysicsSystem.FixedTimeStep"/>.</summary>
    public static float FixedDeltaTime
    {
        get => Time.FixedDeltaTime;
        set => Time.FixedDeltaTime = value;
    }
}
