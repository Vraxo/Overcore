using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

public sealed partial class Terrain : Component
{
    private void SyncWorldTransform()
    {
        if (GameObject is null)
        {
            return;
        }

        Matrix4x4 world = Transform.GetModelMatrix();
        if (_hasWorldMatrix && world.Equals(_lastWorldMatrix))
        {
            return;
        }

        _lastWorldMatrix = world;
        _hasWorldMatrix = true;
        foreach (GameObject chunk in _chunks)
        {
            if (!chunk.IsDestroyed)
            {
                SyncChunkTransform(chunk);
            }
        }

        if (IsActive)
        {
            TerrainRuntime.SyncPhysics();
        }
    }

    private void SyncChunkTransform(GameObject chunk)
    {
        Transform transform = Transform;
        transform.GetWorldTransform(out Vector3 position, out Quaternion rotation, out Vector3 scale);
        chunk.Transform.Position = position;
        chunk.Transform.Rotation = rotation;
        chunk.Transform.Scale = scale;
    }

    private static BoundingBox TransformBounds(BoundingBox local, Matrix4x4 transform)
    {
        Vector3[] corners =
        [
            new(local.Min.X, local.Min.Y, local.Min.Z),
            new(local.Max.X, local.Min.Y, local.Min.Z),
            new(local.Min.X, local.Max.Y, local.Min.Z),
            new(local.Min.X, local.Min.Y, local.Max.Z),
            new(local.Max.X, local.Max.Y, local.Min.Z),
            new(local.Max.X, local.Max.Y, local.Max.Z),
            new(local.Min.X, local.Max.Y, local.Max.Z),
            new(local.Max.X, local.Max.Y, local.Max.Z)
        ];
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Vector3 corner in corners)
        {
            Vector3 world = Vector3.Transform(corner, transform);
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
        }

        return new BoundingBox { Min = min, Max = max };
    }
}
