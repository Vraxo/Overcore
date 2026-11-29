using System.Numerics;

namespace Overcore.Rendering;

/// <summary>CPU-generated split-sum GGX BRDF integration LUT, stored as two half-float channels.</summary>
public static class BrdfIntegrationLut
{
    public const int Size = 64;
    private const uint SampleCount = 128;
    private static readonly Lazy<Half[]> Cached = new(Generate);

    /// <summary>Returns row-major RG values indexed by roughness row and NdotV column.</summary>
    public static ReadOnlyMemory<Half> Data => Cached.Value;

    private static Half[] Generate()
    {
        Half[] data = new Half[Size * Size * 2];
        for (int y = 0; y < Size; y++)
        {
            float roughness = (y + 0.5f) / Size;
            for (int x = 0; x < Size; x++)
            {
                float nDotV = Math.Max((x + 0.5f) / Size, 1e-4f);
                Vector3 n = Vector3.UnitZ;
                Vector3 v = new(MathF.Sqrt(Math.Max(0f, 1f - nDotV * nDotV)), 0f, nDotV);
                float a = 0f;
                float b = 0f;

                for (uint sample = 0; sample < SampleCount; sample++)
                {
                    Vector2 xi = Hammersley(sample, SampleCount);
                    Vector3 h = ImportanceSampleGgx(xi, roughness, n);
                    Vector3 l = Vector3.Normalize(2f * Vector3.Dot(v, h) * h - v);
                    float nDotL = Math.Max(l.Z, 0f);
                    float nDotH = Math.Max(h.Z, 0f);
                    float vDotH = Math.Max(Vector3.Dot(v, h), 0f);
                    if (nDotL <= 0f || nDotH <= 0f || vDotH <= 0f)
                        continue;

                    float geometry = GeometrySchlickIbl(nDotV, roughness) * GeometrySchlickIbl(nDotL, roughness);
                    float visibility = geometry * vDotH / Math.Max(nDotH * nDotV, 1e-5f);
                    float fresnel = MathF.Pow(1f - vDotH, 5f);
                    a += (1f - fresnel) * visibility;
                    b += fresnel * visibility;
                }

                int offset = (y * Size + x) * 2;
                data[offset] = (Half)(a / SampleCount);
                data[offset + 1] = (Half)(b / SampleCount);
            }
        }
        return data;
    }

    private static Vector2 Hammersley(uint index, uint count) =>
        new((float)index / count, RadicalInverseVdC(index));

    private static float RadicalInverseVdC(uint bits)
    {
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        return bits * 2.3283064365386963e-10f;
    }

    private static Vector3 ImportanceSampleGgx(Vector2 xi, float roughness, Vector3 n)
    {
        float alpha = roughness * roughness;
        float phi = 2f * MathF.PI * xi.X;
        float cosTheta = MathF.Sqrt((1f - xi.Y) / (1f + (alpha * alpha - 1f) * xi.Y));
        float sinTheta = MathF.Sqrt(Math.Max(0f, 1f - cosTheta * cosTheta));
        Vector3 h = new(MathF.Cos(phi) * sinTheta, MathF.Sin(phi) * sinTheta, cosTheta);
        Vector3 up = MathF.Abs(n.Z) < 0.999f ? Vector3.UnitZ : Vector3.UnitX;
        Vector3 tangent = Vector3.Normalize(Vector3.Cross(up, n));
        Vector3 bitangent = Vector3.Cross(n, tangent);
        return Vector3.Normalize(tangent * h.X + bitangent * h.Y + n * h.Z);
    }

    private static float GeometrySchlickIbl(float nDotV, float roughness)
    {
        float k = roughness * roughness * 0.5f;
        return nDotV / Math.Max(nDotV * (1f - k) + k, 1e-5f);
    }
}
