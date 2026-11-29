using System.Numerics;
using StbImageSharp;

namespace Overcore.Rendering;

/// <summary>Linear half-float cube faces produced by diffuse irradiance and GGX specular convolution.</summary>
public sealed record EnvironmentMapBakeResult(Half[][] IrradianceFaces, Half[][][] SpecularMips)
{
    public int IrradianceSize { get; init; }
    public int SpecularSize { get; init; }
    public int SpecularMipCount => SpecularMips.Length;
    public float SpecularMaxLod => Math.Max(0, SpecularMipCount - 1);
}

/// <summary>
/// CPU convolution for static six-face environments. The source skybox remains untouched for the background pass;
/// renderers upload these linear maps for diffuse irradiance and GGX roughness levels.
/// </summary>
public static class EnvironmentMapBaker
{
    private static readonly float[] SrgbToLinearLut = Enumerable.Range(0, 256)
        .Select(value => value / 255f)
        .Select(SrgbToLinear)
        .ToArray();

    public const int DefaultSpecularSize = 64;
    public const int DefaultIrradianceSize = 16;
    public const int DefaultSamples = 64;

    public static EnvironmentMapBakeResult Bake(ImageResult[] faces, int specularSize = DefaultSpecularSize,
        int irradianceSize = DefaultIrradianceSize, int sampleCount = DefaultSamples)
    {
        ArgumentNullException.ThrowIfNull(faces);
        if (faces.Length != 6 || faces.Any(face => face is null))
            throw new ArgumentException("Environment baking requires six non-null faces.", nameof(faces));
        ImageResult[] source = faces.Select(face => face!).ToArray();
        if (source.Any(face => face.Width != face.Height || face.Width != source[0].Width || face.Height != source[0].Height))
            throw new ArgumentException("Environment baking requires square faces with identical dimensions.", nameof(faces));
        if (source.Any(face => face.Data.Length != checked(face.Width * face.Height * 4)))
            throw new ArgumentException("Environment baking requires RGBA8 source faces.", nameof(faces));
        if (specularSize < 1 || irradianceSize < 1 || sampleCount < 1)
            throw new ArgumentOutOfRangeException(nameof(specularSize), "Bake dimensions and sample count must be positive.");

        Half[][] irradiance = BakeDiffuse(source, source[0].Width, irradianceSize, sampleCount);
        List<Half[][]> specular = [];
        int size = specularSize;
        while (true)
        {
            float roughness = specular.Count == 0 ? 0f : (float)specular.Count / Math.Max(1, (int)MathF.Floor(MathF.Log2(specularSize)));
            specular.Add(BakeSpecularLevel(source, source[0].Width, size, roughness, sampleCount));
            if (size == 1)
                break;
            size = Math.Max(1, size / 2);
        }

        return new EnvironmentMapBakeResult(irradiance, [.. specular])
        {
            IrradianceSize = irradianceSize,
            SpecularSize = specularSize
        };
    }

    private static Half[][] BakeDiffuse(ImageResult[] source, int sourceSize, int size, int sampleCount)
    {
        Half[][] faces = new Half[6][];
        for (int face = 0; face < 6; face++)
        {
            Half[] output = new Half[size * size * 4];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Vector3 n = FaceDirection(face, TexelCoordinate(x, size), TexelCoordinate(y, size));
                BuildBasis(n, out Vector3 tangent, out Vector3 bitangent);
                Vector3 sum = Vector3.Zero;
                for (int sample = 0; sample < sampleCount; sample++)
                {
                    Vector2 xi = Hammersley((uint)sample, (uint)sampleCount);
                    float radius = MathF.Sqrt(xi.X);
                    float phi = 2f * MathF.PI * xi.Y;
                    Vector3 local = new(radius * MathF.Cos(phi), radius * MathF.Sin(phi), MathF.Sqrt(Math.Max(0f, 1f - xi.X)));
                    Vector3 direction = Vector3.Normalize(tangent * local.X + bitangent * local.Y + n * local.Z);
                    sum += SampleCube(source, sourceSize, direction);
                }
                // The cosine-weighted hemisphere average estimates the Lambertian convolution divided by pi.
                // Store irradiance (integral L * cos(theta) d omega) so shaders can multiply by albedo directly.
                WriteHalf(output, (y * size + x) * 4, sum * (MathF.PI / sampleCount));
            }
            faces[face] = output;
        }
        return faces;
    }

    private static Half[][] BakeSpecularLevel(ImageResult[] source, int sourceSize, int size, float roughness, int sampleCount)
    {
        Half[][] faces = new Half[6][];
        for (int face = 0; face < 6; face++)
        {
            Half[] output = new Half[size * size * 4];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Vector3 n = FaceDirection(face, TexelCoordinate(x, size), TexelCoordinate(y, size));
                if (roughness < 1e-4f)
                {
                    WriteHalf(output, (y * size + x) * 4, SampleCube(source, sourceSize, n));
                    continue;
                }

                BuildBasis(n, out Vector3 tangent, out Vector3 bitangent);
                Vector3 sum = Vector3.Zero;
                float weight = 0f;
                for (int sample = 0; sample < sampleCount; sample++)
                {
                    Vector2 xi = Hammersley((uint)sample, (uint)sampleCount);
                    Vector3 hLocal = ImportanceSampleGgx(xi, roughness);
                    Vector3 h = Vector3.Normalize(tangent * hLocal.X + bitangent * hLocal.Y + n * hLocal.Z);
                    Vector3 l = Vector3.Normalize(2f * Vector3.Dot(n, h) * h - n);
                    float nDotL = Math.Max(Vector3.Dot(n, l), 0f);
                    if (nDotL <= 0f)
                        continue;
                    sum += SampleCube(source, sourceSize, l) * nDotL;
                    weight += nDotL;
                }
                WriteHalf(output, (y * size + x) * 4, weight > 1e-6f ? sum / weight : SampleCube(source, sourceSize, n));
            }
            faces[face] = output;
        }
        return faces;
    }

    private static Vector3 SampleCube(ImageResult[] faces, int size, Vector3 direction)
    {
        MapDirection(direction, out int face, out float s, out float t);
        float px = (s * 0.5f + 0.5f) * size - 0.5f;
        float py = (t * 0.5f + 0.5f) * size - 0.5f;
        int x0 = (int)MathF.Floor(px), y0 = (int)MathF.Floor(py), x1 = x0 + 1, y1 = y0 + 1;
        float fx = px - x0, fy = py - y0;
        Vector3 c00 = SampleCubeTexel(faces, size, face, x0, y0);
        Vector3 c10 = SampleCubeTexel(faces, size, face, x1, y0);
        Vector3 c01 = SampleCubeTexel(faces, size, face, x0, y1);
        Vector3 c11 = SampleCubeTexel(faces, size, face, x1, y1);
        return Vector3.Lerp(Vector3.Lerp(c00, c10, fx), Vector3.Lerp(c01, c11, fx), fy);
    }

    private static Vector3 SampleCubeTexel(ImageResult[] faces, int size, int face, int x, int y)
    {
        if ((uint)x < (uint)size && (uint)y < (uint)size)
            return ReadRgb(faces[face].Data, (y * size + x) * 4);

        // Reproject taps beyond an edge onto the neighboring face instead of clamping, which avoids visible seams.
        Vector3 direction = FaceDirection(face, ((x + 0.5f) / size) * 2f - 1f, ((y + 0.5f) / size) * 2f - 1f);
        MapDirection(direction, out int adjacentFace, out float s, out float t);
        int adjacentX = Math.Clamp((int)MathF.Floor((s * 0.5f + 0.5f) * size), 0, size - 1);
        int adjacentY = Math.Clamp((int)MathF.Floor((t * 0.5f + 0.5f) * size), 0, size - 1);
        return ReadRgb(faces[adjacentFace].Data, (adjacentY * size + adjacentX) * 4);
    }

    private static void MapDirection(Vector3 direction, out int face, out float s, out float t)
    {
        float ax = MathF.Abs(direction.X), ay = MathF.Abs(direction.Y), az = MathF.Abs(direction.Z);
        float major;
        if (ax >= ay && ax >= az)
        {
            major = ax;
            if (direction.X >= 0) { face = 0; s = -direction.Z / major; t = -direction.Y / major; }
            else { face = 1; s = direction.Z / major; t = -direction.Y / major; }
        }
        else if (ay >= ax && ay >= az)
        {
            major = ay;
            if (direction.Y >= 0) { face = 2; s = direction.X / major; t = direction.Z / major; }
            else { face = 3; s = direction.X / major; t = -direction.Z / major; }
        }
        else
        {
            major = az;
            if (direction.Z >= 0) { face = 4; s = direction.X / major; t = -direction.Y / major; }
            else { face = 5; s = -direction.X / major; t = -direction.Y / major; }
        }
    }

    private static Vector3 FaceDirection(int face, float s, float t) => Vector3.Normalize(face switch
    {
        0 => new Vector3(1, -t, -s), 1 => new Vector3(-1, -t, s),
        2 => new Vector3(s, 1, t), 3 => new Vector3(s, -1, -t),
        4 => new Vector3(s, -t, 1), _ => new Vector3(-s, -t, -1)
    });

    private static float TexelCoordinate(int texel, int size) => ((texel + 0.5f) / size) * 2f - 1f;
    private static Vector3 ReadRgb(byte[] data, int offset) => new(
        SrgbToLinearLut[data[offset]], SrgbToLinearLut[data[offset + 1]], SrgbToLinearLut[data[offset + 2]]);
    private static float SrgbToLinear(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    private static void WriteHalf(Half[] target, int offset, Vector3 color)
    {
        target[offset] = (Half)color.X; target[offset + 1] = (Half)color.Y; target[offset + 2] = (Half)color.Z; target[offset + 3] = (Half)1f;
    }
    private static void BuildBasis(Vector3 n, out Vector3 tangent, out Vector3 bitangent)
    {
        Vector3 up = MathF.Abs(n.Z) < 0.999f ? Vector3.UnitZ : Vector3.UnitX;
        tangent = Vector3.Normalize(Vector3.Cross(up, n));
        bitangent = Vector3.Cross(n, tangent);
    }
    private static Vector2 Hammersley(uint i, uint count) => new((float)i / count, RadicalInverse(i));
    private static float RadicalInverse(uint bits)
    {
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        return bits * 2.3283064365386963e-10f;
    }
    private static Vector3 ImportanceSampleGgx(Vector2 xi, float roughness)
    {
        float alpha = roughness * roughness;
        float phi = 2f * MathF.PI * xi.X;
        float cosTheta = MathF.Sqrt((1f - xi.Y) / (1f + (alpha * alpha - 1f) * xi.Y));
        float sinTheta = MathF.Sqrt(Math.Max(0f, 1f - cosTheta * cosTheta));
        return new Vector3(MathF.Cos(phi) * sinTheta, MathF.Sin(phi) * sinTheta, cosTheta);
    }
}
