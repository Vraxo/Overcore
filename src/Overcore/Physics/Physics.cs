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
public static class Physics
{
    /// <summary>
    /// Gravity, in metres per second squared, applied to every dynamic body. Setting it reaches the running world
    /// on its next step.
    /// </summary>
    public static Vector3 Gravity
    {
        get => PhysicsSettings.Gravity;
        set => PhysicsSettings.Gravity = value;
    }

    /// <summary>True when queries report colliders marked <see cref="Collider.IsTrigger"/>; true by default, as in Unity.</summary>
    public static bool QueriesHitTriggers
    {
        get => PhysicsSettings.QueriesHitTriggers;
        set => PhysicsSettings.QueriesHitTriggers = value;
    }

    /// <summary>The layers a query looks at unless it is told otherwise: everything but <see cref="Layers.IgnoreRaycast"/>.</summary>
    public static int DefaultRaycastLayers => PhysicsSettings.DefaultRaycastLayers;

    /// <summary>Every layer.</summary>
    public static int AllLayers => PhysicsSettings.AllLayers;

    /// <summary>Where the physics world keeps its fixed step, in seconds. Shorthand for <see cref="PhysicsSystem.FixedTimeStep"/>.</summary>
    public static float FixedDeltaTime
    {
        get => PhysicsSettings.FixedDeltaTime;
        set => PhysicsSettings.FixedDeltaTime = value;
    }

    // ---- Rays -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Casts a ray and reports the closest collider it meets, Unity's <c>Physics.Raycast</c>.
    /// </summary>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes; it is normalized, so its length does not matter.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    /// <returns>True when the ray met something.</returns>
    public static bool Raycast(
        Vector3 origin,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsRaycast.Raycast(origin, direction, out hit, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Casts a ray and reports the closest collider it meets.</summary>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask = ~0) =>
        PhysicsRaycast.Raycast(origin, direction, maxDistance, layerMask);

    /// <summary>Casts a prepared ray and reports the closest collider it meets.</summary>
    /// <param name="ray">The ray to cast.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool Raycast(
        Ray ray,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsRaycast.Raycast(ray, out hit, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Every collider a ray meets, nearest first, Unity's <c>Physics.RaycastAll</c>.</summary>
    /// <param name="origin">Where the ray starts, in world space.</param>
    /// <param name="direction">Which way it goes.</param>
    /// <param name="maxDistance">How far the ray reaches.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static RaycastHit[] RaycastAll(
        Vector3 origin,
        Vector3 direction,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsRaycast.RaycastAll(origin, direction, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Casts a ray between two points and reports the first collider it meets, Unity's <c>Physics.Linecast</c>.</summary>
    /// <param name="start">Where the line starts, in world space.</param>
    /// <param name="end">Where the line ends, in world space.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool Linecast(
        Vector3 start,
        Vector3 end,
        out RaycastHit hit,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsRaycast.Linecast(start, end, out hit, layerMask, queryTriggerInteraction);

    /// <summary>Casts a ray between two points and reports whether it met anything.</summary>
    /// <param name="start">Where the line starts, in world space.</param>
    /// <param name="end">Where the line ends, in world space.</param>
    /// <param name="layerMask">The layers to look at.</param>
    public static bool Linecast(Vector3 start, Vector3 end, int layerMask = ~0) =>
        PhysicsRaycast.Linecast(start, end, layerMask);

    // ---- Casts ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sweeps a sphere along a ray and reports the first collider it would touch, Unity's <c>Physics.SphereCast</c>.
    /// </summary>
    /// <param name="origin">Where the sphere starts, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the sphere is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool SphereCast(
        Vector3 origin,
        float radius,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsCast.SphereCast(origin, radius, direction, out hit, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Every collider a swept sphere would touch, nearest first, Unity's <c>Physics.SphereCastAll</c>.</summary>
    /// <param name="origin">Where the sphere starts, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="maxDistance">How far the sphere is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static RaycastHit[] SphereCastAll(
        Vector3 origin,
        float radius,
        Vector3 direction,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsCast.SphereCastAll(origin, radius, direction, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Sweeps a capsule along a direction and reports the first collider it would touch, Unity's <c>Physics.CapsuleCast</c>.</summary>
    /// <param name="point1">The centre of one end cap of the capsule, in world space.</param>
    /// <param name="point2">The centre of the other end cap, in world space.</param>
    /// <param name="radius">The capsule's radius.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="maxDistance">How far the capsule is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool CapsuleCast(
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 direction,
        out RaycastHit hit,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsCast.CapsuleCast(point1, point2, radius, direction, out hit, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Sweeps a box along a direction and reports the first collider it would touch, Unity's <c>Physics.BoxCast</c>.</summary>
    /// <param name="center">The centre of the box, in world space.</param>
    /// <param name="halfExtents">Half the size of the box along each local axis.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="hit">Receives what was hit, when something was.</param>
    /// <param name="orientation">The box's rotation.</param>
    /// <param name="maxDistance">How far the box is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static bool BoxCast(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 direction,
        out RaycastHit hit,
        Quaternion orientation = default,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsCast.BoxCast(center, halfExtents, direction, out hit, orientation, maxDistance, layerMask, queryTriggerInteraction);

    /// <summary>Every collider a swept box would touch, nearest first, Unity's <c>Physics.BoxCastAll</c>.</summary>
    /// <param name="center">The centre of the box, in world space.</param>
    /// <param name="halfExtents">Half the size of the box along each local axis.</param>
    /// <param name="direction">Which way it is swept.</param>
    /// <param name="orientation">The box's rotation.</param>
    /// <param name="maxDistance">How far the box is swept.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count as hits.</param>
    public static RaycastHit[] BoxCastAll(
        Vector3 center,
        Vector3 halfExtents,
        Vector3 direction,
        Quaternion orientation = default,
        float maxDistance = float.PositiveInfinity,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsCast.BoxCastAll(center, halfExtents, direction, orientation, maxDistance, layerMask, queryTriggerInteraction);

    // ---- Overlaps ---------------------------------------------------------------------------------------------

    /// <summary>Every collider that touches a sphere, Unity's <c>Physics.OverlapSphere</c>.</summary>
    /// <param name="position">The centre of the sphere, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count.</param>
    public static Collider[] OverlapSphere(
        Vector3 position,
        float radius,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsOverlap.OverlapSphere(position, radius, layerMask, queryTriggerInteraction);

    /// <summary>True when any collider touches a sphere, Unity's <c>Physics.CheckSphere</c>.</summary>
    /// <param name="position">The centre of the sphere, in world space.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count.</param>
    public static bool CheckSphere(
        Vector3 position,
        float radius,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsOverlap.CheckSphere(position, radius, layerMask, queryTriggerInteraction);

    /// <summary>Every collider that touches a box, Unity's <c>Physics.OverlapBox</c>.</summary>
    /// <param name="center">The centre of the box, in world space.</param>
    /// <param name="halfExtents">Half the size of the box along each local axis.</param>
    /// <param name="orientation">The box's rotation.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count.</param>
    public static Collider[] OverlapBox(
        Vector3 center,
        Vector3 halfExtents,
        Quaternion orientation = default,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsOverlap.OverlapBox(center, halfExtents, orientation, layerMask, queryTriggerInteraction);

    /// <summary>True when any collider touches a box, Unity's <c>Physics.CheckBox</c>.</summary>
    /// <param name="center">The centre of the box, in world space.</param>
    /// <param name="halfExtents">Half the size of the box along each local axis.</param>
    /// <param name="orientation">The box's rotation.</param>
    /// <param name="layerMask">The layers to look at.</param>
    /// <param name="queryTriggerInteraction">Whether triggers count.</param>
    public static bool CheckBox(
        Vector3 center,
        Vector3 halfExtents,
        Quaternion orientation = default,
        int layerMask = ~0,
        QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
        PhysicsOverlap.CheckBox(center, halfExtents, orientation, layerMask, queryTriggerInteraction);

    // ---- Baking -----------------------------------------------------------------------------------------------

    public static bool BakeMesh(
        Mesh mesh,
        bool convex,
        MeshColliderCookingOptions cookingOptions = MeshColliderCookingOptions.Everything,
        int submeshMask = ~0) =>
        PhysicsBaking.BakeMesh(mesh, convex, cookingOptions, submeshMask);

    // ---- Character controller helpers -------------------------------------------------------------------------

    internal static bool CapsuleCastForController(
        Vector3 point1, Vector3 point2, float radius, Vector3 displacement, GameObject owner, out RaycastHit hit,
        IReadOnlyList<Collider>? candidates = null) =>
        CharacterControllerPhysics.CapsuleCastForController(
            point1, point2, radius, displacement, owner, out hit, candidates);

    internal static void CollectCollidersForController(Vector3 min, Vector3 max, List<Collider> results) =>
        CharacterControllerPhysics.CollectColliders(min, max, results);

    internal static Collider[] ControllerTriggerColliders(GameObject owner) =>
        CharacterControllerPhysics.ControllerTriggerColliders(owner);

    internal static bool CapsuleCastTriggerForController(
        Collider trigger,
        Vector3 point1,
        Vector3 point2,
        float radius,
        Vector3 displacement,
        GameObject owner) =>
        CharacterControllerPhysics.CapsuleCastTriggerForController(trigger, point1, point2, radius, displacement, owner);

    internal static Collider[] OverlapTriggersForController(
        Vector3 point1, Vector3 point2, float radius, GameObject owner) =>
        CharacterControllerPhysics.OverlapTriggersForController(point1, point2, radius, owner);

    internal static bool TryGetCapsulePenetration(
        Vector3 point1, Vector3 point2, float radius, GameObject owner, out Vector3 correction, out float depth,
        IReadOnlyList<Collider>? candidates = null) =>
        CharacterControllerPhysics.TryGetCapsulePenetration(
            point1, point2, radius, owner, out correction, out depth, candidates);

    // ---- Layers -----------------------------------------------------------------------------------------------

    public static void IgnoreLayerCollision(int layer1, int layer2, bool ignore = true) =>
        PhysicsLayerMatrix.IgnoreLayerCollision(layer1, layer2, ignore);

    public static bool GetIgnoreLayerCollision(int layer1, int layer2) =>
        PhysicsLayerMatrix.GetIgnoreLayerCollision(layer1, layer2);

    public static void ResetLayers() => PhysicsLayerMatrix.ResetLayers();
}
