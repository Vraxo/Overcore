using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>
/// The physics queries every script reaches for, Unity's static <c>Physics</c>: fire a ray, cast a shape, ask what
/// is inside a volume — and the few switches that decide what the answers mean.
/// </summary>
/// <remarks>
/// <para>
/// A query looks at the colliders of the running world (<see cref="PhysicsSystem.Active"/>) as they are posed at
/// the moment it is asked: right after the physics step for a moving body, and wherever the object is otherwise.
/// With no world running — a test, an editor that has not pressed play — every query answers "nothing", which is
/// safer than throwing at the caller.
/// </para>
/// <para>
/// Casts are exact for boxes and spheres. A capsule is a line with a radius, so a ray that grazes its round end is
/// reported a fraction early; a sphere cast at a box is measured against the box grown by the cast's radius, so its
/// corners read a little far.
/// </para>
/// </remarks>
public static partial class Physics
{
    private static readonly bool[,] IgnoredLayers = new bool[Layers.Count, Layers.Count];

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
