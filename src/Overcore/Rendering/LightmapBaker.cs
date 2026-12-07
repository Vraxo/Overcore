using System.Buffers.Binary;
using System.IO.Compression;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Rendering;

/// <summary>One triangle mesh participating in a CPU lightmap bake. UV1 must be a non-overlapping lightmap chart.</summary>
public sealed record LightmapBakeMesh(string Name, Vertex[] Vertices, uint[] Indices, Matrix4x4 WorldTransform,
    int Layer = 0, Vector3[]? AlbedoByIndex = null);

/// <summary>A snapshot of a scene light used by the deterministic CPU lightmapper.</summary>
public readonly record struct BakedLight(LightmapLightType Type, Vector3 Position, Vector3 Direction,
    Vector3 Color, float Intensity, float Range, int CullingMask = -1,
    float InnerConeAngle = 12.5f, float OuterConeAngle = 17.5f);

public enum LightmapLightType { Directional, Point, Spot }

/// <summary>Controls the deliberately small first-generation CPU lightmap baker.</summary>
public sealed record LightmapBakeSettings
{
    public int Resolution { get; init; } = 128;
    public int Padding { get; init; } = 2;
    public float AmbientStrength { get; init; } = 0.08f;
    public float AmbientOcclusionStrength { get; init; } = 0.5f;
    public int AmbientOcclusionSamples { get; init; } = 8;
    public float AmbientOcclusionDistance { get; init; } = 2f;
    public float IndirectBounceStrength { get; init; } = 0.35f;
    public int IndirectBounceSamples { get; init; } = 4;
    public float IndirectBounceDistance { get; init; } = 8f;
    public float RayBias { get; init; } = 0.002f;
    public float MaxDistance { get; init; } = 1000f;

    public void Validate()
    {
        if (Resolution is < 8 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(Resolution), "Lightmap resolution must be between 8 and 1024 in this CPU implementation.");
        if (Padding < 0 || Padding > Resolution / 4)
            throw new ArgumentOutOfRangeException(nameof(Padding), "Padding must be non-negative and at most one quarter of the resolution.");
        if (!float.IsFinite(AmbientStrength) || AmbientStrength < 0f ||
            !float.IsFinite(AmbientOcclusionStrength) || AmbientOcclusionStrength is < 0f or > 1f ||
            AmbientOcclusionSamples is < 0 or > 128 ||
            !float.IsFinite(AmbientOcclusionDistance) || AmbientOcclusionDistance <= 0f ||
            !float.IsFinite(IndirectBounceStrength) || IndirectBounceStrength is < 0f or > 1f ||
            IndirectBounceSamples is < 0 or > 64 ||
            !float.IsFinite(IndirectBounceDistance) || IndirectBounceDistance <= 0f ||
            !float.IsFinite(RayBias) || RayBias < 0f ||
            !float.IsFinite(MaxDistance) || MaxDistance <= 0f)
            throw new ArgumentOutOfRangeException(nameof(LightmapBakeSettings), "Ambient settings, ray bias, and max distance must be finite and in their documented ranges.");
    }
}

/// <summary>One renderer's baked, linear-RGB irradiance texture. Pixels are RGBA8; alpha is chart coverage.</summary>
public sealed record BakedLightmap(string Name, int Width, int Height, byte[] Rgba, int CoveredTexels, int OverlappedTexels)
{
    public ReadOnlyMemory<byte> Pixels => Rgba;

    /// <summary>Encodes this map as a non-interlaced RGBA8 PNG. The stored RGB values remain linear.</summary>
    public byte[] EncodePng()
    {
        if (Width <= 0 || Height <= 0 || Rgba.Length != checked(Width * Height * 4))
            throw new InvalidDataException("Lightmap dimensions do not match its RGBA pixel buffer.");

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)Width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)Height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        header[10] = header[11] = header[12] = 0;
        WritePngChunk(png, "IHDR", header);

        using var raw = new MemoryStream(checked((Width * 4 + 1) * Height));
        for (int y = 0; y < Height; y++)
        {
            raw.WriteByte(0); // PNG filter: None
            // The baker's row zero is UV v=0 (bottom). PNG row zero is top, while the engine loader flips on upload.
            int sourceRow = Height - 1 - y;
            raw.Write(Rgba, sourceRow * Width * 4, Width * 4);
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw.ToArray());
        WritePngChunk(png, "IDAT", compressed.ToArray());
        WritePngChunk(png, "IEND", ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }

    private static void WritePngChunk(Stream stream, string name, ReadOnlySpan<byte> payload)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)payload.Length);
        stream.Write(length);
        Span<byte> type = stackalloc byte[4];
        System.Text.Encoding.ASCII.GetBytes(name, type);
        stream.Write(type);
        stream.Write(payload);
        uint crc = 0xffffffff;
        foreach (byte value in type) crc = UpdateCrc(crc, value);
        foreach (byte value in payload) crc = UpdateCrc(crc, value);
        BinaryPrimitives.WriteUInt32BigEndian(length, ~crc);
        stream.Write(length);
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
        return crc;
    }
}

/// <summary>
/// Deterministic CPU lightmapper. It rasterizes each receiver's UV1 charts, evaluates directional/point/spot
/// Lambert lighting and an optional single diffuse bounce, and traces triangle visibility against supplied meshes. It intentionally does not mutate
/// source meshes or scene objects, so a caller can validate and persist the results transactionally.
/// </summary>
public static class LightmapBaker
{
    private readonly record struct TexelSample(Vector3 Position, Vector3 Normal);

    public static IReadOnlyList<BakedLightmap> Bake(IReadOnlyList<LightmapBakeMesh> meshes,
        IReadOnlyList<BakedLight> lights, LightmapBakeSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meshes);
        ArgumentNullException.ThrowIfNull(lights);
        settings ??= new LightmapBakeSettings();
        ValidateSettings(settings);
        ValidateMeshes(meshes);

        LightmapTriangleBvh triangles = CollectTriangles(meshes);
        var results = new BakedLightmap[meshes.Count];
        for (int meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LightmapBakeMesh mesh = meshes[meshIndex];
            int pixelCount = checked(settings.Resolution * settings.Resolution);
            var samples = new TexelSample?[pixelCount];
            int overlapped = Rasterize(mesh, settings.Resolution, samples);

            var pixels = new byte[checked(pixelCount * 4)];
            int covered = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                if ((i & 1023) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (samples[i] is not { } sample)
                    continue;
                Vector3 irradiance = Evaluate(sample, mesh.Layer, i, lights, triangles, settings);
                int p = i * 4;
                pixels[p] = ToByte(irradiance.X);
                pixels[p + 1] = ToByte(irradiance.Y);
                pixels[p + 2] = ToByte(irradiance.Z);
                pixels[p + 3] = 255;
                covered++;
            }

            Dilate(pixels, samples, settings.Resolution, settings.Padding);
            results[meshIndex] = new BakedLightmap(mesh.Name, settings.Resolution, settings.Resolution, pixels, covered, overlapped);
        }
        return results;
    }

    private static void ValidateSettings(LightmapBakeSettings settings) => settings.Validate();

    private static void ValidateMeshes(IReadOnlyList<LightmapBakeMesh> meshes)
    {
        for (int m = 0; m < meshes.Count; m++)
        {
            LightmapBakeMesh mesh = meshes[m] ?? throw new ArgumentException($"Mesh {m} is null.", nameof(meshes));
            if (mesh.Vertices is null || mesh.Indices is null || mesh.Indices.Length % 3 != 0)
                throw new ArgumentException($"Mesh '{mesh.Name}' must have vertices and a triangle index list.", nameof(meshes));
            if (!IsFinite(mesh.WorldTransform))
                throw new ArgumentException($"Mesh '{mesh.Name}' has a non-finite world transform.", nameof(meshes));
            if (!Matrix4x4.Invert(mesh.WorldTransform, out _))
                throw new ArgumentException($"Mesh '{mesh.Name}' has a singular world transform.", nameof(meshes));
            if (mesh.Layer is < 0 or >= 32)
                throw new ArgumentException($"Mesh '{mesh.Name}' has an invalid layer.", nameof(meshes));
            if (mesh.AlbedoByIndex is not null && mesh.AlbedoByIndex.Length != mesh.Indices.Length)
                throw new ArgumentException($"Mesh '{mesh.Name}' albedo-by-index array must match its index count.", nameof(meshes));
            foreach (uint index in mesh.Indices)
                if (index >= (uint)mesh.Vertices.Length)
                    throw new ArgumentException($"Mesh '{mesh.Name}' contains an out-of-range index.", nameof(meshes));
            if (mesh.AlbedoByIndex is not null && mesh.AlbedoByIndex.Any(color => !IsFinite(color)))
                throw new ArgumentException($"Mesh '{mesh.Name}' contains non-finite surface albedo values.", nameof(meshes));
            foreach (Vertex vertex in mesh.Vertices)
            {
                Vector2 uv = vertex.TexCoord1;
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y) || uv.X < 0f || uv.X > 1f || uv.Y < 0f || uv.Y > 1f)
                    throw new ArgumentException($"Mesh '{mesh.Name}' has invalid lightmap UV1 coordinates; every coordinate must be finite and in [0, 1].", nameof(meshes));
                if (!IsFinite(vertex.Position) || !IsFinite(vertex.Normal))
                    throw new ArgumentException($"Mesh '{mesh.Name}' contains non-finite vertex positions or normals.", nameof(meshes));
            }
        }
    }

    private static LightmapTriangleBvh CollectTriangles(IReadOnlyList<LightmapBakeMesh> meshes)
    {
        var triangles = new List<LightmapTriangle>();
        foreach (LightmapBakeMesh mesh in meshes)
        {
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                Vertex va = mesh.Vertices[(int)mesh.Indices[i]];
                Vertex vb = mesh.Vertices[(int)mesh.Indices[i + 1]];
                Vertex vc = mesh.Vertices[(int)mesh.Indices[i + 2]];
                Vector3 a = Vector3.Transform(va.Position, mesh.WorldTransform);
                Vector3 b = Vector3.Transform(vb.Position, mesh.WorldTransform);
                Vector3 c = Vector3.Transform(vc.Position, mesh.WorldTransform);
                Vector3 colorA = mesh.AlbedoByIndex is null ? new Vector3(va.Color.R, va.Color.G, va.Color.B) : mesh.AlbedoByIndex[i];
                Vector3 colorB = mesh.AlbedoByIndex is null ? new Vector3(vb.Color.R, vb.Color.G, vb.Color.B) : mesh.AlbedoByIndex[i + 1];
                Vector3 colorC = mesh.AlbedoByIndex is null ? new Vector3(vc.Color.R, vc.Color.G, vc.Color.B) : mesh.AlbedoByIndex[i + 2];
                triangles.Add(new LightmapTriangle(a, b, c, colorA, colorB, colorC, mesh.Layer));
            }
        }
        return LightmapTriangleBvh.Build(triangles.ToArray());
    }

    private static int Rasterize(LightmapBakeMesh mesh, int resolution, TexelSample?[] samples)
    {
        int overlapped = 0;
        Matrix4x4.Invert(mesh.WorldTransform, out Matrix4x4 inverse);
        Matrix4x4 normalTransform = Matrix4x4.Transpose(inverse);
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            int ia = checked((int)mesh.Indices[i]);
            int ib = checked((int)mesh.Indices[i + 1]);
            int ic = checked((int)mesh.Indices[i + 2]);
            Vertex va = mesh.Vertices[ia], vb = mesh.Vertices[ib], vc = mesh.Vertices[ic];
            Vector2 a = va.TexCoord1 * resolution;
            Vector2 b = vb.TexCoord1 * resolution;
            Vector2 c = vc.TexCoord1 * resolution;
            float area = Edge(a, b, c);
            if (MathF.Abs(area) < 1e-7f)
                continue;
            int minX = Math.Clamp((int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))), 0, resolution - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) - 1, 0, resolution - 1);
            int minY = Math.Clamp((int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))), 0, resolution - 1);
            int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) - 1, 0, resolution - 1);
            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                Vector2 p = new(x + 0.5f, y + 0.5f);
                float wa = Edge(b, c, p) / area;
                float wb = Edge(c, a, p) / area;
                float wc = 1f - wa - wb;
                if (wa < -1e-5f || wb < -1e-5f || wc < -1e-5f)
                    continue;
                // UV overlaps are invalid for lightmaps. Keep first deterministic owner rather than making output order-dependent.
                int index = y * resolution + x;
                if (samples[index].HasValue)
                {
                    overlapped++;
                    continue;
                }
                Vector3 localPosition = va.Position * wa + vb.Position * wb + vc.Position * wc;
                Vector3 localNormal = va.Normal * wa + vb.Normal * wb + vc.Normal * wc;
                Vector3 position = Vector3.Transform(localPosition, mesh.WorldTransform);
                Vector3 transformedNormal = Vector3.TransformNormal(localNormal, normalTransform);
                if (transformedNormal.LengthSquared() < 1e-12f)
                    continue;
                Vector3 normal = Vector3.Normalize(transformedNormal);
                samples[index] = new TexelSample(position, normal);
            }
        }
        return overlapped;
    }

    private static Vector3 Evaluate(TexelSample sample, int layer, int pixelIndex, IReadOnlyList<BakedLight> lights,
        LightmapTriangleBvh triangles, LightmapBakeSettings settings)
    {
        float visibility = AmbientVisibility(sample, pixelIndex, triangles, settings);
        float ambientFactor = 1f - settings.AmbientOcclusionStrength * (1f - visibility);
        Vector3 result = new Vector3(settings.AmbientStrength) * ambientFactor;
        result += EvaluateDirect(sample, layer, lights, triangles, settings);
        result += EvaluateOneBounce(sample, pixelIndex, lights, triangles, settings) * settings.IndirectBounceStrength;
        return Vector3.Max(result, Vector3.Zero);
    }

    private static Vector3 EvaluateDirect(TexelSample sample, int layer, IReadOnlyList<BakedLight> lights,
        LightmapTriangleBvh triangles, LightmapBakeSettings settings)
    {
        Vector3 result = Vector3.Zero;
        foreach (BakedLight light in lights)
        {
            if ((light.CullingMask & LayerMask.ToMask(layer)) == 0 ||
                !float.IsFinite(light.Intensity) || light.Intensity <= 0f || !IsFinite(light.Color) ||
                ((light.Type == LightmapLightType.Directional || light.Type == LightmapLightType.Spot) &&
                    (!IsFinite(light.Direction) || light.Direction.LengthSquared() < 1e-12f)) ||
                ((light.Type == LightmapLightType.Point || light.Type == LightmapLightType.Spot) &&
                    (!IsFinite(light.Position) || !float.IsFinite(light.Range) || light.Range <= 0f)) ||
                (light.Type == LightmapLightType.Spot &&
                    (!float.IsFinite(light.InnerConeAngle) || !float.IsFinite(light.OuterConeAngle) ||
                     light.InnerConeAngle < 0f || light.OuterConeAngle < light.InnerConeAngle || light.OuterConeAngle >= 90f)) ||
                (light.Type != LightmapLightType.Directional && light.Type != LightmapLightType.Point && light.Type != LightmapLightType.Spot))
                continue;
            Vector3 direction;
            float attenuation = 1f;
            float maxDistance = settings.MaxDistance;
            if (light.Type == LightmapLightType.Directional)
            {
                direction = Vector3.Normalize(-light.Direction);
            }
            else
            {
                Vector3 delta = light.Position - sample.Position;
                float distance = delta.Length();
                if (distance <= 1e-6f || distance > Math.Min(settings.MaxDistance, light.Range))
                    continue;
                direction = delta / distance;
                maxDistance = distance - settings.RayBias;
                float normalized = distance / Math.Max(light.Range, 1e-5f);
                attenuation = MathF.Pow(Math.Clamp(1f - normalized, 0f, 1f), 2f);
                if (light.Type == LightmapLightType.Spot)
                {
                    float theta = Vector3.Dot(-direction, Vector3.Normalize(light.Direction));
                    float innerCos = MathF.Cos(light.InnerConeAngle * (MathF.PI / 180f));
                    float outerCos = MathF.Cos(light.OuterConeAngle * (MathF.PI / 180f));
                    float cone = innerCos <= outerCos
                        ? theta >= outerCos ? 1f : 0f
                        : Math.Clamp((theta - outerCos) / (innerCos - outerCos), 0f, 1f);
                    attenuation *= cone;
                }
            }
            float ndotl = Math.Max(Vector3.Dot(sample.Normal, direction), 0f);
            if (attenuation <= 0f || ndotl <= 0f || triangles.IsOccluded(sample.Position + sample.Normal * settings.RayBias,
                    direction, maxDistance, light.CullingMask))
                continue;
            result += light.Color * (light.Intensity * attenuation * ndotl);
        }
        return result;
    }

    private static Vector3 EvaluateOneBounce(TexelSample sample, int pixelIndex,
        IReadOnlyList<BakedLight> lights, LightmapTriangleBvh triangles, LightmapBakeSettings settings)
    {
        int count = settings.IndirectBounceSamples;
        if (count == 0 || settings.IndirectBounceStrength <= 0f || lights.Count == 0)
            return Vector3.Zero;
        Vector3 total = Vector3.Zero;
        for (int i = 0; i < count; i++)
        {
            Vector3 direction = CosineHemisphereDirection(sample.Normal, pixelIndex, i, count, 0.31415927f);
            Vector3 origin = sample.Position + sample.Normal * settings.RayBias;
            if (!triangles.TryIntersect(origin, direction, settings.IndirectBounceDistance, int.MaxValue, out LightmapRayHit hit))
                continue;
            Vector3 directAtHit = EvaluateDirect(new TexelSample(hit.Position, hit.Normal), hit.Layer, lights, triangles, settings);
            // Cosine-weighted sampling absorbs the receiver's cosine / pi term; multiplying by pi
            // cancels the Lambertian 1 / pi at the hit surface, leaving albedo * incident irradiance.
            total += hit.Albedo * directAtHit;
        }
        return total / count;
    }

    private static float AmbientVisibility(TexelSample sample, int pixelIndex,
        LightmapTriangleBvh triangles, LightmapBakeSettings settings)
    {
        int count = settings.AmbientOcclusionSamples;
        if (count == 0 || settings.AmbientOcclusionStrength <= 0f || settings.AmbientStrength <= 0f)
            return 1f;

        int visible = 0;
        for (int i = 0; i < count; i++)
        {
            Vector3 direction = CosineHemisphereDirection(sample.Normal, pixelIndex, i, count, 0.731f);
            if (!triangles.IsOccluded(sample.Position + sample.Normal * settings.RayBias,
                    direction, settings.AmbientOcclusionDistance, int.MaxValue))
                visible++;
        }
        return visible / (float)count;
    }

    private static Vector3 CosineHemisphereDirection(Vector3 normal, int pixelIndex, int sampleIndex, int count, float salt)
    {
        Vector3 reference = MathF.Abs(normal.Z) < 0.999f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 tangent = Vector3.Normalize(Vector3.Cross(reference, normal));
        Vector3 bitangent = Vector3.Cross(normal, tangent);
        float rotation = Fract(pixelIndex * 0.754877666f + salt);
        float u = (sampleIndex + 0.5f) / count;
        float v = Fract((sampleIndex + 0.5f) * 0.618033989f + rotation);
        float radius = MathF.Sqrt(u);
        float angle = 2f * MathF.PI * v;
        float z = MathF.Sqrt(1f - u);
        return Vector3.Normalize(
            tangent * (radius * MathF.Cos(angle)) +
            bitangent * (radius * MathF.Sin(angle)) + normal * z);
    }

    private static float Fract(float value) => value - MathF.Floor(value);

    private static void Dilate(byte[] pixels, TexelSample?[] samples, int resolution, int padding)
    {
        // A few nearest-neighbour dilation passes prevent filtering from pulling black atlas gaps into chart edges.
        for (int pass = 0; pass < padding; pass++)
        {
            var copy = (byte[])pixels.Clone();
            for (int y = 0; y < resolution; y++)
            for (int x = 0; x < resolution; x++)
            {
                int i = y * resolution + x;
                if (samples[i].HasValue || pixels[i * 4 + 3] != 0)
                    continue;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((uint)nx >= (uint)resolution || (uint)ny >= (uint)resolution)
                        continue;
                    int n = (ny * resolution + nx) * 4;
                    if (pixels[n + 3] == 0)
                        continue;
                    Array.Copy(pixels, n, copy, i * 4, 4);
                    goto nextPixel;
                }
                nextPixel:;
            }
            Buffer.BlockCopy(copy, 0, pixels, 0, copy.Length);
        }
    }

    private static float Edge(Vector2 a, Vector2 b, Vector2 p) => (p.X - a.X) * (b.Y - a.Y) - (p.Y - a.Y) * (b.X - a.X);
    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f), 0, 255);
    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool IsFinite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
}
