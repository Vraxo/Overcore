using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>
/// The shape arithmetic behind physics queries: rays and swept capsules against boxes, spheres and capsules;
/// sphere and box overlaps; and the shape-against-shape tests trigger colliders use.
/// </summary>
/// <remarks>
/// Every test works from a <see cref="ShapeInstance"/>, so a query does not care whether the shape came from a
/// collider on a moving body or from one that never moves. Rays and casts are exact for boxes and spheres; a
/// capsule is treated as its line plus its radius, so a ray grazing the round cap is reported a little early.
/// </remarks>
internal static class ColliderShape
{
    internal const float Epsilon = 1.0e-6f;

    /// <summary>Poses a collider's shape in the world.</summary>
    /// <param name="collider">The collider to pose.</param>
    public static ShapeInstance From(Collider collider)
    {
        collider.GetWorldPose(out Vector3 position, out Quaternion rotation, out Vector3 scale);
        Vector3 absoluteScale = Vector3.Abs(scale);

        switch (collider)
        {
            case BoxCollider box:
            {
                Vector3 size = Vector3.Abs(box.Size) * absoluteScale;
                return new ShapeInstance
                {
                    Kind = ShapeKind.Box,
                    Center = position,
                    Rotation = rotation,
                    HalfExtents = size * 0.5f
                };
            }

            case SphereCollider sphere:
            {
                float uniform = MaxComponent(absoluteScale);
                return new ShapeInstance
                {
                    Kind = ShapeKind.Sphere,
                    Center = position,
                    Rotation = rotation,
                    Radius = MathF.Max(sphere.Radius * uniform, Epsilon)
                };
            }

            case MeshCollider mesh:
            {
                return new ShapeInstance
                {
                    Kind = ShapeKind.Mesh,
                    Center = position,
                    Rotation = rotation,
                    MeshScale = MeshCollider.SafeScale(scale),
                    CollisionMesh = mesh.GetCookedMesh()
                };
            }

            case CharacterController controller:
            {
                controller.GetCapsule(out Vector3 lower, out Vector3 upper, out float radius);
                return new ShapeInstance
                {
                    Kind = ShapeKind.Capsule,
                    Center = (lower + upper) * 0.5f,
                    Rotation = rotation,
                    Radius = radius,
                    SegmentA = lower,
                    SegmentB = upper
                };
            }

            case CapsuleCollider capsule:
            {
                float radius = MathF.Max(capsule.Radius * MathF.Max(absoluteScale.X, absoluteScale.Z), Epsilon);
                float height = MathF.Max(capsule.Height * absoluteScale.Y, radius * 2.0f);
                float halfLine = MathF.Max((height * 0.5f) - radius, 0.0f);
                Vector3 axis = Vector3.Transform(Vector3.UnitY, rotation) * halfLine;

                return new ShapeInstance
                {
                    Kind = ShapeKind.Capsule,
                    Center = position,
                    Rotation = rotation,
                    Radius = radius,
                    SegmentA = position - axis,
                    SegmentB = position + axis
                };
            }

            default:
                return new ShapeInstance
                {
                    Kind = ShapeKind.Sphere,
                    Center = position,
                    Rotation = rotation,
                    Radius = Epsilon
                };
        }
    }

    /// <summary>The smallest box, in world space, that holds the shape.</summary>
    /// <param name="shape">The shape to bound.</param>
    public static BoundingBox Bounds(in ShapeInstance shape)
    {
        switch (shape.Kind)
        {
            case ShapeKind.Mesh:
                return MeshColliderGeometry.Bounds(shape);

            case ShapeKind.Box:
            {
                Vector3 x = shape.AxisX * shape.HalfExtents.X;
                Vector3 y = shape.AxisY * shape.HalfExtents.Y;
                Vector3 z = shape.AxisZ * shape.HalfExtents.Z;
                Vector3 extent = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);

                return new BoundingBox { Min = shape.Center - extent, Max = shape.Center + extent };
            }

            case ShapeKind.Capsule:
            {
                Vector3 radius = new(shape.Radius);
                return new BoundingBox
                {
                    Min = Vector3.Min(shape.SegmentA, shape.SegmentB) - radius,
                    Max = Vector3.Max(shape.SegmentA, shape.SegmentB) + radius
                };
            }

            default:
            {
                Vector3 radius = new(shape.Radius);
                return new BoundingBox { Min = shape.Center - radius, Max = shape.Center + radius };
            }
        }
    }

    /// <summary>True when a point is inside the shape.</summary>
    /// <param name="shape">The shape to test.</param>
    /// <param name="point">The point, in world space.</param>
    public static bool Contains(in ShapeInstance shape, Vector3 point)
    {
        switch (shape.Kind)
        {
            case ShapeKind.Mesh:
                return MeshColliderGeometry.Contains(shape, point);

            case ShapeKind.Box:
            {
                Vector3 local = ToLocal(shape, point);
                return MathF.Abs(local.X) <= shape.HalfExtents.X + Epsilon
                    && MathF.Abs(local.Y) <= shape.HalfExtents.Y + Epsilon
                    && MathF.Abs(local.Z) <= shape.HalfExtents.Z + Epsilon;
            }

            case ShapeKind.Capsule:
                return ColliderOverlapQueries.DistanceToSegment(shape.SegmentA, shape.SegmentB, point) <= shape.Radius + Epsilon;

            default:
                return Vector3.Distance(point, shape.Center) <= shape.Radius + Epsilon;
        }
    }

    /// <summary>The point of the shape closest to a place in the world.</summary>
    /// <param name="shape">The shape to measure to.</param>
    /// <param name="point">The place, in world space.</param>
    public static Vector3 ClosestPoint(in ShapeInstance shape, Vector3 point)
    {
        switch (shape.Kind)
        {
            case ShapeKind.Mesh:
                return MeshColliderGeometry.ClosestPoint(shape, point);

            case ShapeKind.Box:
            {
                Vector3 local = ToLocal(shape, point);
                Vector3 clamped = Vector3.Clamp(local, -shape.HalfExtents, shape.HalfExtents);
                return shape.Center + Vector3.Transform(clamped, shape.Rotation);
            }

            case ShapeKind.Capsule:
            {
                Vector3 onLine = ColliderOverlapQueries.ClosestPointOnSegment(shape.SegmentA, shape.SegmentB, point);
                Vector3 offset = point - onLine;
                float length = offset.Length();
                return length <= shape.Radius || length < Epsilon
                    ? point
                    : onLine + (offset / length * shape.Radius);
            }

            default:
            {
                Vector3 offset = point - shape.Center;
                float length = offset.Length();
                return length <= shape.Radius || length < Epsilon
                    ? point
                    : shape.Center + (offset / length * shape.Radius);
            }
        }
    }

    /// <summary>The offset from the shape's centre to a place in the shape's own axes.</summary>
    internal static Vector3 ToLocal(in ShapeInstance shape, Vector3 point) =>
        Vector3.Transform(point - shape.Center, Quaternion.Inverse(shape.Rotation));
    internal static float MaxComponent(Vector3 value) => MathF.Max(value.X, MathF.Max(value.Y, value.Z));
}
