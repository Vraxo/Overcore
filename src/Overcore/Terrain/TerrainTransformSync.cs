using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Physics;
using System.Numerics;

namespace Overcore.Terrain;

internal sealed class TerrainTransformSync
{
    private readonly Terrain _terrain;
    internal TerrainTransformSync(Terrain terrain) { _terrain = terrain; }

    private bool Enabled => _terrain.Enabled;
    private bool IsDestroyed => _terrain.IsDestroyed;
    private bool HasAwoken => _terrain.HasAwoken;

    internal void SyncWorldTransform()
    {
        if (_terrain.GameObject is null)
        {
            return;
        }

        Matrix4x4 world = _terrain.Transform.GetModelMatrix();
        if (_terrain._hasWorldMatrix && world.Equals(_terrain._lastWorldMatrix))
        {
            return;
        }

        _terrain._lastWorldMatrix = world;
        _terrain._hasWorldMatrix = true;
        foreach (GameObject chunk in _terrain._chunks)
        {
            if (!chunk.IsDestroyed)
            {
                SyncChunkTransform(chunk);
            }
        }

        if (_terrain.IsActive)
        {
            TerrainRuntime.SyncPhysics();
        }
    }

    internal void SyncChunkTransform(GameObject chunk)
    {
        Transform transform = _terrain.Transform;
        transform.GetWorldTransform(out Vector3 position, out Quaternion rotation, out Vector3 scale);
        chunk.Transform.Position = position;
        chunk.Transform.Rotation = rotation;
        chunk.Transform.Scale = scale;
    }

    internal static BoundingBox TransformBounds(BoundingBox local, Matrix4x4 transform)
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
