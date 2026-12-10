using Overcore.Components;
using System.Numerics;

namespace Overcore.Core.Physics;

/// <summary>
/// A collider's shape, posed in the world and ready to be tested: the one description every query and every
/// overlap test works from, whatever component it came from.
/// </summary>
internal readonly struct ShapeInstance
{
    public ShapeKind Kind { get; init; }

    /// <summary>Centre of the shape in world space; for a capsule, the middle of its line.</summary>
    public Vector3 Center { get; init; }

    public Quaternion Rotation { get; init; }

    /// <summary>The unscaled cooking result when <see cref="Kind"/> is <see cref="ShapeKind.Mesh"/>.</summary>
    public CookedCollisionMesh? CollisionMesh { get; init; }

    /// <summary>Signed mesh scale. Other shape kinds bake scale into their primitive dimensions.</summary>
    public Vector3 MeshScale { get; init; }

    /// <summary>Half the box's size along its own axes.</summary>
    public Vector3 HalfExtents { get; init; }

    /// <summary>The sphere's radius, or the capsule's.</summary>
    public float Radius { get; init; }

    /// <summary>One end of the capsule's line.</summary>
    public Vector3 SegmentA { get; init; }

    /// <summary>The other end of the capsule's line.</summary>
    public Vector3 SegmentB { get; init; }

    /// <summary>The box's own X axis in world space.</summary>
    public Vector3 AxisX => Vector3.Transform(Vector3.UnitX, Rotation);

    /// <summary>The box's own Y axis in world space.</summary>
    public Vector3 AxisY => Vector3.Transform(Vector3.UnitY, Rotation);

    /// <summary>The box's own Z axis in world space.</summary>
    public Vector3 AxisZ => Vector3.Transform(Vector3.UnitZ, Rotation);
}
