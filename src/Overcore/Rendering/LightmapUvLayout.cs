using Overcore.Components;
using System.Buffers.Binary;
using System.Numerics;

namespace Overcore.Rendering;

/// <summary>Per-index lightmap UV data for seams that cannot be represented on a shared indexed vertex.</summary>
public static class LightmapUvLayout
{
    public static string Encode(IEnumerable<Vector2> coordinates)
    {
        ArgumentNullException.ThrowIfNull(coordinates);
        Vector2[] uv = coordinates.ToArray();
        byte[] bytes = new byte[checked(uv.Length * 8)];
        for (int i = 0; i < uv.Length; i++)
        {
            if (!IsValid(uv[i]))
                throw new ArgumentException("Lightmap UV coordinates must be finite and inside [0, 1].", nameof(coordinates));
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8, 4), uv[i].X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 4, 4), uv[i].Y);
        }
        return Convert.ToBase64String(bytes);
    }

    public static bool TryDecode(string? encoded, int expectedCount, out Vector2[] coordinates)
    {
        coordinates = [];
        if (string.IsNullOrWhiteSpace(encoded) || expectedCount < 0)
            return false;
        try
        {
            byte[] bytes = Convert.FromBase64String(encoded);
            if (bytes.Length != checked(expectedCount * 8))
                return false;
            Vector2[] decoded = new Vector2[expectedCount];
            for (int i = 0; i < decoded.Length; i++)
            {
                decoded[i] = new Vector2(
                    BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 8, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 8 + 4, 4)));
                if (!IsValid(decoded[i]))
                    return false;
            }
            coordinates = decoded;
            return true;
        }
        catch (FormatException) { return false; }
        catch (OverflowException) { return false; }
    }

    /// <summary>Duplicates indexed corners and installs a UV per index while retaining submesh ranges and morph data.</summary>
    public static Mesh Expand(Mesh source, IReadOnlyList<Vector2> coordinates)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(coordinates);
        if (coordinates.Count != source.Indices.Length)
            throw new ArgumentException("Lightmap UV count must match the source index count.", nameof(coordinates));

        Vertex[] vertices = new Vertex[source.Indices.Length];
        uint[] indices = new uint[source.Indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            uint sourceIndex = source.Indices[i];
            if (sourceIndex >= source.Vertices.Length)
                throw new InvalidDataException("Mesh contains an out-of-range index.");
            Vertex vertex = source.Vertices[(int)sourceIndex];
            if (!IsValid(coordinates[i]))
                throw new ArgumentException("Lightmap UV coordinates must be finite and inside [0, 1].", nameof(coordinates));
            vertex.TexCoord1 = coordinates[i];
            vertices[i] = vertex;
            indices[i] = (uint)i;
        }

        var expanded = new Mesh(vertices, indices, source.Submeshes);
        foreach (MorphTarget morphTarget in source.MorphTargets)
        {
            Vector3[] deltas = new Vector3[source.Indices.Length];
            for (int i = 0; i < deltas.Length; i++)
            {
                int sourceIndex = (int)source.Indices[i];
                if (sourceIndex < morphTarget.PositionDeltas.Length)
                    deltas[i] = morphTarget.PositionDeltas[sourceIndex];
            }
            expanded.AddMorphTarget(new MorphTarget(morphTarget.Name, deltas));
        }
        return expanded;
    }

    private static bool IsValid(Vector2 uv) =>
        float.IsFinite(uv.X) && float.IsFinite(uv.Y) && uv.X >= 0f && uv.X <= 1f && uv.Y >= 0f && uv.Y <= 1f;
}
