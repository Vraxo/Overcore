using Overcore.Attributes;
using Overcore.Components;
using Overcore.Utils;
using System.Numerics;

namespace Overcore.Terrain;

/// <summary>
/// The world extents a heightfield covers, in the terrain object's own space. Unity's <c>TerrainData.size</c>.
/// </summary>
public readonly record struct TerrainSize(float Width, float Length, float Height)
{
    public static TerrainSize Default { get; } = new(100f, 100f, 50f);

    public Vector3 ToVector3() => new(
        MathF.Max(0.001f, Width),
        MathF.Max(0.001f, Height),
        MathF.Max(0.001f, Length));
}

/// <summary>
/// An editable heightfield asset, Unity's <c>TerrainData</c>: the heights terrain meshes, queries and physics are
/// built from, stored as a <c>.asset</c> alongside the scene.
/// </summary>
/// <remarks>
/// <para>
/// Heights are normalized to 0..1, laid out row-major with X fastest, and multiplied by
/// <see cref="WorldSize"/>'s vertical extent plus the terrain object's own transform. The grid carries
/// <c>Width × Length</c> samples and one fewer cell per axis, so neighbouring chunks meet exactly at their edges.
/// </para>
/// <para>
/// The asset is the source of truth. A <see cref="Terrain"/> component turns a region of it into a chunk mesh;
/// queries sample the same grid, so what is drawn, what is hit and what a script reads agree.
/// </para>
/// </remarks>
[CreateAssetMenu("Terrain/Terrain Data", "NewTerrainData", 0)]
public class TerrainData : ScriptableObject
{
    private int _width = 65;
    private int _length = 65;
    private Vector3 _worldSize = DefaultWorldSize;
    private float[] _heights = CreateDefaultHeights(65, 65);
    private float[]? _pendingHeights;

    /// <summary>The default terrain extents: 100 x 50 x 100 local units.</summary>
    public static Vector3 DefaultWorldSize { get; } = new(100f, 50f, 100f);

    /// <summary>Number of height samples along X. The playable cells are one fewer.</summary>
    [Range(2, 4097, 1)]
    public int Width
    {
        get => _width;
        set
        {
            int width = Math.Max(2, value);
            if (_width == width)
            {
                return;
            }

            int previousWidth = _width;
            int previousLength = _length;
            _width = width;
            _heights = TakePendingOrResample(previousWidth, previousLength);
            BumpRevision();
            OnValidate();
        }
    }

    /// <summary>Number of height samples along Z. The playable cells are one fewer.</summary>
    [Range(2, 4097, 1)]
    public int Length
    {
        get => _length;
        set
        {
            int length = Math.Max(2, value);
            if (_length == length)
            {
                return;
            }

            int previousWidth = _width;
            int previousLength = _length;
            _length = length;
            _heights = TakePendingOrResample(previousWidth, previousLength);
            BumpRevision();
            OnValidate();
        }
    }

    /// <summary>Horizontal and vertical extents in terrain-local units: X is width, Y is height, Z is length.</summary>
    public Vector3 WorldSize
    {
        get => _worldSize;
        set
        {
            Vector3 sanitized = SanitizeSize(value);
            if (_worldSize == sanitized)
            {
                return;
            }

            _worldSize = sanitized;
            BumpRevision();
            OnValidate();
        }
    }

    /// <summary>
    /// Normalized heights, row-major with X fastest: <c>z * Width + x</c>. Values outside 0..1 are clamped.
    /// </summary>
    /// <remarks>
    /// Deliberately serializable so the asset loader can restore the heightfield. The asset serializer writes a
    /// single sequence together with Width/Length, and the properties are restored in ordinal name order
    /// (Heights before Length before Width), so the setter validates against the dimensions the file just wrote.
    /// </remarks>
    public float[] Heights
    {
        get => _heights;
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            if (value.Length == _width * _length)
            {
                _pendingHeights = null;
                _heights = Sanitize(value);
            }
            else
            {
                // The serializer writes Heights alongside Width and Length, and a load may hand it over before
                // the dimensions. Hold the payload until the matching dimensions arrive instead of throwing away
                // a saved heightfield because of property order.
                _pendingHeights = Sanitize(value);
            }

            BumpRevision();
            OnValidate();
        }
    }

    /// <summary>Number of playable cells along X.</summary>
    public int CellCountX => Math.Max(1, _width - 1);

    /// <summary>Number of playable cells along Z.</summary>
    public int CellCountZ => Math.Max(1, _length - 1);

    /// <summary>Distance between two samples along X.</summary>
    public float CellSizeX => WorldSize.X / CellCountX;

    /// <summary>Distance between two samples along Z.</summary>
    public float CellSizeZ => WorldSize.Z / CellCountZ;

    /// <summary>Creates a fresh asset whose samples all sit at normalized height zero.</summary>
    public TerrainData()
    {
        Name = "Terrain Data";
        Reset();
    }

    /// <summary>Restores a flat heightfield with the default extents.</summary>
    public override void Reset()
    {
        _worldSize = DefaultWorldSize;
        _width = 65;
        _length = 65;
        _heights = CreateDefaultHeights(_width, _length);
        BumpRevision();
    }

    /// <summary>Returns the normalized height at a sample, clamping the indices to the grid.</summary>
    public float GetSample(int x, int z)
    {
        x = Math.Clamp(x, 0, _width - 1);
        z = Math.Clamp(z, 0, _length - 1);
        return _heights[(z * _width) + x];
    }

    /// <summary>Sets one normalized sample, clamping the indices and height.</summary>
    public void SetSample(int x, int z, float normalizedHeight)
    {
        if (x < 0 || x >= _width || z < 0 || z >= _length)
        {
            return;
        }

        _heights[(z * _width) + x] = Math.Clamp(normalizedHeight, 0f, 1f);
        BumpRevision();
    }

    /// <summary>
    /// The terrain's height at a local-space point, bilinearly filtered between samples. X/Z outside the
    /// heightfield clamp to its edge, the same rule samples and chunks use.
    /// </summary>
    public float GetHeightLocal(float x, float z)
    {
        float normalizedX = Math.Clamp(x / MathF.Max(0.001f, WorldSize.X), 0f, 1f) * CellCountX;
        float normalizedZ = Math.Clamp(z / MathF.Max(0.001f, WorldSize.Z), 0f, 1f) * CellCountZ;
        int x0 = Math.Min((int)MathF.Floor(normalizedX), CellCountX - 1);
        int z0 = Math.Min((int)MathF.Floor(normalizedZ), CellCountZ - 1);
        int x1 = Math.Min(x0 + 1, _width - 1);
        int z1 = Math.Min(z0 + 1, _length - 1);
        float tx = normalizedX - x0;
        float tz = normalizedZ - z0;

        float lower = Lerp(GetSample(x0, z0), GetSample(x1, z0), tx);
        float upper = Lerp(GetSample(x0, z1), GetSample(x1, z1), tx);
        return MathF.Max(0.001f, WorldSize.Y) * Lerp(lower, upper, tz);
    }

    /// <summary>The heightfield's local-space bounds, including the full vertical range.</summary>
    public BoundingBox LocalBounds => new()
    {
        Min = Vector3.Zero,
        Max = new Vector3(WorldSize.X, WorldSize.Y, WorldSize.Z)
    };

    /// <summary>Returns a copy of the normalized samples.</summary>
    public float[] CopyHeights() => (float[])_heights.Clone();

    /// <summary>Replaces every sample from a row-major array, validating the count.</summary>
    public void SetHeights(float[] heights)
    {
        ArgumentNullException.ThrowIfNull(heights);
        Heights = heights;
    }

    /// <summary>Incremented whenever the samples or their placement change, so runtime chunks can rebuild.</summary>
    public int Revision { get; private set; }

    private static Vector3 SanitizeSize(Vector3 value) => new(
        float.IsFinite(value.X) ? MathF.Max(0.001f, value.X) : 100f,
        float.IsFinite(value.Y) ? MathF.Max(0.001f, value.Y) : 50f,
        float.IsFinite(value.Z) ? MathF.Max(0.001f, value.Z) : 100f);

    private float[] TakePendingOrResample(int oldWidth, int oldLength)
    {
        if (_pendingHeights is { } pending && pending.Length == _width * _length)
        {
            _pendingHeights = null;
            return pending;
        }

        return Resample(_heights, oldWidth, oldLength, _width, _length);
    }

    private static float[] CreateDefaultHeights(int width, int length) => new float[width * length];

    private static float[] Resample(float[] source, int oldWidth, int oldLength, int newWidth, int newLength)
    {
        float[] result = new float[newWidth * newLength];
        for (int z = 0; z < newLength; z++)
        {
            float oldZ = oldLength <= 1 ? 0f : z / (float)(newLength - 1) * (oldLength - 1);
            int z0 = Math.Min((int)MathF.Floor(oldZ), oldLength - 1);
            int z1 = Math.Min(z0 + 1, oldLength - 1);
            float tz = oldZ - z0;

            for (int x = 0; x < newWidth; x++)
            {
                float oldX = oldWidth <= 1 ? 0f : x / (float)(newWidth - 1) * (oldWidth - 1);
                int x0 = Math.Min((int)MathF.Floor(oldX), oldWidth - 1);
                int x1 = Math.Min(x0 + 1, oldWidth - 1);
                float tx = oldX - x0;
                float lower = Lerp(Sample(source, oldWidth, oldLength, x0, z0),
                    Sample(source, oldWidth, oldLength, x1, z0), tx);
                float upper = Lerp(Sample(source, oldWidth, oldLength, x0, z1),
                    Sample(source, oldWidth, oldLength, x1, z1), tx);
                result[(z * newWidth) + x] = Math.Clamp(Lerp(lower, upper, tz), 0f, 1f);
            }
        }

        return result;
    }

    private static float Sample(float[] source, int width, int length, int x, int z) =>
        source[(Math.Clamp(z, 0, length - 1) * width) + Math.Clamp(x, 0, width - 1)];

    private static float[] Sanitize(float[] source)
    {
        float[] result = new float[source.Length];
        for (int index = 0; index < source.Length; index++)
        {
            float value = source[index];
            result[index] = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
        }

        return result;
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * Math.Clamp(t, 0f, 1f));

    private void BumpRevision()
    {
        unchecked
        {
            Revision++;
        }
    }
}
