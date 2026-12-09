using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>
/// Stable facade for collider shape construction and geometry queries.
/// </summary>
internal static class ColliderGeometry
{
    public static ShapeInstance From(Collider collider) => ColliderShape.From(collider);

    public static BoundingBox Bounds(in ShapeInstance shape) => ColliderShape.Bounds(shape);

    public static bool Contains(in ShapeInstance shape, Vector3 point) => ColliderShape.Contains(shape, point);

    public static Vector3 ClosestPoint(in ShapeInstance shape, Vector3 point) => ColliderShape.ClosestPoint(shape, point);

    public static bool Raycast(
        in ShapeInstance shape,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal,
        out int triangleIndex) =>
        ColliderRayQueries.Raycast(shape, origin, direction, maxDistance, out distance, out point, out normal, out triangleIndex);

    public static bool Raycast(
        in ShapeInstance shape,
        Vector3 origin,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal) =>
        ColliderRayQueries.Raycast(shape, origin, direction, maxDistance, out distance, out point, out normal);

    public static bool CapsuleCast(
        in ShapeInstance shape,
        Vector3 segmentStart,
        Vector3 segmentEnd,
        float radius,
        float maxDistance,
        out float distance,
        out Vector3 point,
        out Vector3 normal) =>
        ColliderRayQueries.CapsuleCast(shape, segmentStart, segmentEnd, radius, maxDistance, out distance, out point, out normal);

    public static bool CapsuleCast(
        in ShapeInstance shape,
        Vector3 segmentStart,
        Vector3 segmentEnd,
        float radius,
        float maxDistance,
        out float distance) =>
        ColliderRayQueries.CapsuleCast(shape, segmentStart, segmentEnd, radius, maxDistance, out distance);

    public static bool BoxCast(
        in ShapeInstance shape,
        Vector3 center,
        Quaternion rotation,
        Vector3 halfExtents,
        Vector3 direction,
        float maxDistance,
        out float distance,
        out Vector3 normal) =>
        ColliderRayQueries.BoxCast(shape, center, rotation, halfExtents, direction, maxDistance, out distance, out normal);

    public static bool OverlapsSphere(in ShapeInstance shape, Vector3 center, float radius) =>
        ColliderOverlapQueries.OverlapsSphere(shape, center, radius);

    public static bool OverlapsBox(in ShapeInstance shape, Vector3 center, Quaternion rotation, Vector3 halfExtents) =>
        ColliderOverlapQueries.OverlapsBox(shape, center, rotation, halfExtents);

    public static bool Overlaps(in ShapeInstance shape, in ShapeInstance other) =>
        ColliderOverlapQueries.Overlaps(shape, other);

    public static float CapsuleSeparation(
        Vector3 point1,
        Vector3 point2,
        float radius,
        in ShapeInstance shape,
        out Vector3 direction) =>
        ColliderOverlapQueries.CapsuleSeparation(point1, point2, radius, shape, out direction);
}
