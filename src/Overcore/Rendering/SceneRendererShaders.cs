using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

internal static class SceneRendererShaders
{
    internal static (Shader, Shader, Shader, Shader) LoadShaders(ResourceFactory factory)
    {
        const string vertexCode = @"
                #version 450
                layout(location = 0) in vec3 Position;
                layout(location = 1) in vec3 Normal;
                layout(location = 2) in vec4 Color;
                layout(location = 3) in vec2 TexCoord;
                layout(location = 4) in vec2 TexCoord1;
                layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; mat4 model; };
                layout(location = 0) out vec4 fsin_Color;
                layout(location = 1) out vec2 fsin_Uv0;
                layout(location = 2) out vec2 fsin_Uv1;
                layout(location = 3) out vec3 fsin_WorldPosition;
                layout(location = 4) out vec3 fsin_WorldNormal;
                void main()
                {
                    vec4 worldPosition = model * vec4(Position, 1.0);
                    gl_Position = mvp * vec4(Position, 1.0);
                    fsin_Color = Color;
                    fsin_Uv0 = TexCoord;
                    fsin_Uv1 = TexCoord1;
                    fsin_WorldPosition = worldPosition.xyz;
                    fsin_WorldNormal = normalize(mat3(transpose(inverse(model))) * Normal);
                }";

        const string fragmentCode = @"
                #version 450
                #define PI 3.14159265359
                layout(location = 0) in vec4 fsin_Color;
                layout(location = 1) in vec2 fsin_Uv0;
                layout(location = 2) in vec2 fsin_Uv1;
                layout(location = 3) in vec3 fsin_WorldPosition;
                layout(location = 4) in vec3 fsin_WorldNormal;
                layout(set = 0, binding = 1) uniform LightingProperties
                {
                    vec4 CameraPosition;
                    vec4 DirectionalDirectionIntensity;
                    vec4 DirectionalColorAmbient;
                    vec4 DirectionalFlags;
                    vec4 TiledLightsHeader;
                    vec4 FogColorDensity;
                    vec4 FogParameters;
                    // The debug channel, by value from Overcore.Rendering.DebugView (docs/render-diagnostics.md):
                    // one uniform compare per fragment when off, and the input it names written out when on.
                    vec4 DebugSettings;
                    vec4 StormColorDensity;
                    vec4 StormCenterRadius;
                    vec4 StormTime;
                };
                // Forward+ locals (docs/render-pipeline.md §4.3): table rows, per-tile (offset, count) entries
                // and flattened tile lists in one structured buffer. TiledLightsHeader is (tile cols, tile rows,
                // table entries); entries address [table][tile table][lists] linearly like the OpenGL texture.
                layout(set = 0, binding = 4) buffer TiledLightData
                {
                    vec4 Entries[];
                };
                layout(set = 0, binding = 2) uniform ShadowProperties
                {
                    mat4 ShadowMatrices[4];
                    vec4 CascadeSplits;
                    vec4 ShadowParameters;
                    vec4 ShadowInfo;
                    vec4 CascadeTexels;
                    vec4 ShadowCameraForward;
                    vec4 ShadowFilter;
                };
                layout(set = 0, binding = 3) uniform LocalShadowProperties
                {
                    mat4 LocalShadowMatrices[64];
                    vec4 LocalShadowInfo[16];
                    vec4 LocalShadowParameters[16];
                    vec4 LocalShadowRects[64];
                    vec4 LocalShadowMeta;
                };
                layout(set = 1, binding = 0) uniform texture2D BaseColorTexture;
                layout(set = 1, binding = 1) uniform sampler BaseColorSampler;
                layout(set = 1, binding = 2) uniform texture2D MetallicRoughnessTexture;
                layout(set = 1, binding = 3) uniform sampler MetallicRoughnessSampler;
                layout(set = 1, binding = 4) uniform texture2D NormalTexture;
                layout(set = 1, binding = 5) uniform sampler NormalSampler;
                layout(set = 1, binding = 6) uniform texture2D OcclusionTexture;
                layout(set = 1, binding = 7) uniform sampler OcclusionSampler;
                layout(set = 1, binding = 8) uniform texture2D EmissiveTexture;
                layout(set = 1, binding = 9) uniform sampler EmissiveSampler;
                layout(set = 1, binding = 10) uniform texture2D LightmapTexture;
                layout(set = 1, binding = 11) uniform sampler LightmapSampler;
                layout(set = 3, binding = 0) uniform textureCube IrradianceTexture;
                layout(set = 3, binding = 1) uniform sampler IrradianceSampler;
                layout(set = 3, binding = 2) uniform textureCube PrefilteredEnvironment;
                layout(set = 3, binding = 3) uniform sampler PrefilteredSampler;
                layout(set = 3, binding = 4) uniform texture2D BrdfLutTexture;
                layout(set = 3, binding = 5) uniform sampler BrdfLutSampler;
                layout(set = 3, binding = 6) uniform textureCube SecondaryIrradianceTexture;
                layout(set = 3, binding = 7) uniform sampler SecondaryIrradianceSampler;
                layout(set = 3, binding = 8) uniform textureCube SecondaryPrefilteredEnvironment;
                layout(set = 3, binding = 9) uniform sampler SecondaryPrefilteredSampler;
                layout(set = 3, binding = 10) uniform textureCube GlobalIrradianceTexture;
                layout(set = 3, binding = 11) uniform sampler GlobalIrradianceSampler;
                layout(set = 3, binding = 12) uniform textureCube GlobalPrefilteredEnvironment;
                layout(set = 3, binding = 13) uniform sampler GlobalPrefilteredSampler;
                layout(set = 4, binding = 0) uniform texture2DArray ShadowTexture;
                layout(set = 4, binding = 1) uniform sampler ShadowSampler;
                layout(set = 4, binding = 2) uniform texture2D LocalShadowTexture;
                layout(set = 4, binding = 3) uniform sampler LocalShadowSampler;
                layout(set = 2, binding = 0) uniform MaterialProperties
                {
                    vec4 BaseColorFactor;
                    vec4 PbrFactors;
                    vec4 EmissiveColorStrength;
                    vec4 BaseUvScaleOffset;
                    vec4 BaseUvSettings;
                    vec4 MrUvScaleOffset;
                    vec4 MrUvSettings;
                    vec4 NormalUvScaleOffset;
                    vec4 NormalUvSettings;
                    vec4 OcclusionUvScaleOffset;
                    vec4 OcclusionUvSettings;
                    vec4 EmissiveUvScaleOffset;
                    vec4 EmissiveUvSettings;
                    vec4 AlphaSettings;
                    vec4 EnvironmentSettings;
                    vec4 ProbeCenter;
                    vec4 ProbeBoxMin;
                    vec4 ProbeBoxMax;
                    vec4 SecondaryProbeCenter;
                    vec4 SecondaryProbeBoxMin;
                    vec4 SecondaryProbeBoxMax;
                    vec4 ProbeWeights;
                    vec4 SecondaryProbeLod;
                    vec4 LightmapSettings;
                };
                layout(location = 0) out vec4 fsout_Color;

                vec2 SelectUv(float setIndex)
                {
                    return int(setIndex + 0.5) == 1 ? fsin_Uv1 : fsin_Uv0;
                }
                vec2 MaterialUv(vec2 uv, vec4 scaleOffset, vec4 settings)
                {
                    vec2 scaled = uv * scaleOffset.xy;
                    float c = cos(settings.x);
                    float s = sin(settings.x);
                    return vec2(c * scaled.x + s * scaled.y, -s * scaled.x + c * scaled.y) + scaleOffset.zw;
                }
                float DistributionGGX(vec3 n, vec3 h, float roughness)
                {
                    float a = roughness * roughness;
                    float a2 = a * a;
                    float nDotH = max(dot(n, h), 0.0);
                    float d = nDotH * nDotH * (a2 - 1.0) + 1.0;
                    return a2 / max(PI * d * d, 0.0001);
                }
                float GeometrySchlickGGX(float nDotV, float roughness)
                {
                    float r = roughness + 1.0;
                    float k = r * r / 8.0;
                    return nDotV / max(nDotV * (1.0 - k) + k, 0.0001);
                }
                vec3 FresnelSchlick(float cosine, vec3 f0)
                {
                    return f0 + (1.0 - f0) * pow(clamp(1.0 - cosine, 0.0, 1.0), 5.0);
                }
                vec3 BoxProjectedReflection(vec3 worldPosition, vec3 reflectionDirection,
                                            vec3 probeCenter, vec3 probeMin, vec3 probeMax)
                {
                    if (any(lessThan(worldPosition, probeMin)) || any(greaterThan(worldPosition, probeMax)))
                        return reflectionDirection;
                    vec3 d = reflectionDirection;
                    vec3 safeD = vec3(abs(d.x) < 1e-5 ? (d.x < 0.0 ? -1e-5 : 1e-5) : d.x,
                                      abs(d.y) < 1e-5 ? (d.y < 0.0 ? -1e-5 : 1e-5) : d.y,
                                      abs(d.z) < 1e-5 ? (d.z < 0.0 ? -1e-5 : 1e-5) : d.z);
                    vec3 boundary = vec3(d.x >= 0.0 ? probeMax.x : probeMin.x,
                                         d.y >= 0.0 ? probeMax.y : probeMin.y,
                                         d.z >= 0.0 ? probeMax.z : probeMin.z);
                    vec3 distances = (boundary - worldPosition) / safeD;
                    float distance = min(distances.x, min(distances.y, distances.z));
                    if (distance <= 0.0) return reflectionDirection;
                    return normalize(worldPosition + reflectionDirection * distance - probeCenter);
                }
                float CascadeVisibility(int cascade, vec3 worldPosition, vec3 normal, float nDotL)
                {
                    vec3 biasedPosition = worldPosition + normal * ShadowParameters.w * CascadeTexels[cascade];
                    vec4 clip = ShadowMatrices[cascade] * vec4(biasedPosition, 1.0);
                    vec3 projected = clip.xyz / max(clip.w, 1e-6);
                    vec2 uv = projected.xy * 0.5 + 0.5;
                    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 ||
                        projected.z < 0.0 || projected.z > 1.0)
                        return 1.0;
                    float slope = min(tan(acos(clamp(nDotL, 0.0, 1.0))), 6.0);
                    // The bias is in world units; the matrix's depth row is the depth one unit towards the light covers.
                    float depthPerUnit = length(vec3(ShadowMatrices[cascade][0][2], ShadowMatrices[cascade][1][2],
                        ShadowMatrices[cascade][2][2]));
                    float bias = ShadowParameters.z * max(slope, 0.2) * depthPerUnit;
                    vec3 coord = vec3(uv, float(cascade));
                    if (ShadowFilter.y <= 0.0)
                        return step(projected.z - bias, texture(sampler2DArray(ShadowTexture, ShadowSampler), coord).r);
                    float sum = 0.0;
                    float total = 0.0;
                    for (int y = -1; y <= 1; ++y)
                        for (int x = -1; x <= 1; ++x)
                        {
                            float weight = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
                            float storedDepth = texture(sampler2DArray(ShadowTexture, ShadowSampler),
                                coord + vec3(vec2(x, y) * ShadowInfo.x * ShadowFilter.y, 0.0)).r;
                            sum += weight * step(projected.z - bias, storedDepth);
                            total += weight;
                        }
                    return sum / total;
                }
                float LocalShadowFactor(int type, int lightIndex, vec3 worldPosition, vec3 normal,
                                        vec3 lightPosition, float lightRange, float nDotL)
                {
                    if (AlphaSettings.y < 0.5 || LocalShadowMeta.x < 0.5) return 1.0;
                    for (int i = 0; i < int(LocalShadowMeta.x); ++i)
                    {
                        vec4 info = LocalShadowInfo[i];
                        if (int(info.x + 0.5) != type || int(info.y + 0.5) != lightIndex) continue;
                        vec4 parameters = LocalShadowParameters[i];
                        vec3 offsetPosition = worldPosition + normal * parameters.z * lightRange * info.w;
                        int face = 0;
                        if (type == 0)
                        {
                            vec3 d = offsetPosition - lightPosition;
                            vec3 a = abs(d);
                            if (a.x >= a.y && a.x >= a.z) face = d.x >= 0.0 ? 0 : 1;
                            else if (a.y >= a.x && a.y >= a.z) face = d.y >= 0.0 ? 2 : 3;
                            else face = d.z >= 0.0 ? 4 : 5;
                        }
                        int slot = int(info.z + 0.5) + face;
                        // The bias is in world units: a point moved towards the light lands on the same texel, nearer.
                        float slope = min(tan(acos(clamp(nDotL, 0.0, 1.0))), 6.0);
                        vec3 toLight = lightPosition - offsetPosition;
                        vec3 biasedPosition = offsetPosition
                            + toLight / max(length(toLight), 0.0001) * parameters.y * max(slope, 0.2);
                        vec4 clip = LocalShadowMatrices[slot] * vec4(biasedPosition, 1.0);
                        if (clip.w <= 0.0) return 1.0;
                        vec3 projected = clip.xyz / clip.w;
                        vec2 uv = projected.xy * 0.5 + 0.5;
                        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 ||
                            projected.z < 0.0 || projected.z > 1.0) return 1.0;
                        // The face was rendered into a tile of the one atlas texture. Rects are packed in
                        // texture space (v from the top, where Veldrid viewports start); projected v runs the
                        // other way, hence the flip. PCF taps clamp into the rect, so a tap at the frustum's
                        // rim repeats the edge texel instead of reading the neighbouring tile.
                        vec4 rect = LocalShadowRects[slot];
                        vec2 atlasUv = vec2(rect.x + uv.x * rect.z, rect.y + (1.0 - uv.y) * rect.w);
                        vec2 halfTexel = vec2(LocalShadowMeta.y) * 0.5;
                        float visibility = 1.0;
                        if (parameters.w > 0.5)
                        {
                            float sum = 0.0;
                            float total = 0.0;
                            for (int y = -1; y <= 1; ++y)
                                for (int x = -1; x <= 1; ++x)
                                {
                                    float weight = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
                                    float stored = texture(sampler2D(LocalShadowTexture, LocalShadowSampler),
                                        clamp(atlasUv + vec2(x, y) * LocalShadowMeta.y, rect.xy + halfTexel, rect.xy + rect.zw - halfTexel)).r;
                                    sum += weight * step(projected.z, stored);
                                    total += weight;
                                }
                            visibility = sum / total;
                        }
                        else
                        {
                            float stored = texture(sampler2D(LocalShadowTexture, LocalShadowSampler), atlasUv).r;
                            visibility = step(projected.z, stored);
                        }
                        return mix(1.0, visibility, clamp(parameters.x, 0.0, 1.0));
                    }
                    return 1.0;
                }
                float ShadowFactor(vec3 worldPosition, vec3 normal)
                {
                    int cascadeCount = int(ShadowInfo.y + 0.5);
                    if (cascadeCount <= 0 || AlphaSettings.y < 0.5) return 1.0;
                    float viewDepth = dot(worldPosition - CameraPosition.xyz, normalize(ShadowCameraForward.xyz));
                    if (viewDepth < ShadowFilter.x || viewDepth > ShadowParameters.x) return 1.0;
                    int cascade = 0;
                    if (cascadeCount > 1 && viewDepth > CascadeSplits.x) cascade = 1;
                    if (cascadeCount > 2 && viewDepth > CascadeSplits.y) cascade = 2;
                    if (cascadeCount > 3 && viewDepth > CascadeSplits.z) cascade = 3;
                    float nDotL = max(dot(normal, normalize(DirectionalDirectionIntensity.xyz)), 0.0);
                    float visibility = CascadeVisibility(cascade, worldPosition, normal, nDotL);
                    float inner = cascade == 0 ? ShadowFilter.x : CascadeSplits[cascade - 1];
                    float outer = CascadeSplits[cascade];
                    float band = (outer - inner) * ShadowFilter.z;
                    if (cascade + 1 < cascadeCount && band > 0.0 && viewDepth > outer - band)
                    {
                        float blend = smoothstep(outer - band, outer, viewDepth);
                        float nextVisibility = CascadeVisibility(cascade + 1, worldPosition, normal, nDotL);
                        visibility = mix(visibility, nextVisibility, blend);
                    }
                    return mix(1.0, visibility, clamp(ShadowParameters.y, 0.0, 1.0));
                }
                vec3 DirectPbr(vec3 lightColor, float intensity, vec3 n, vec3 v, vec3 l,
                               vec3 albedo, float metallic, float roughness)
                {
                    float nDotL = max(dot(n, l), 0.0);
                    float nDotV = max(dot(n, v), 0.0);
                    if (nDotL <= 0.0 || nDotV <= 0.0) return vec3(0.0);
                    vec3 h = normalize(v + l);
                    vec3 f0 = mix(vec3(0.04), albedo, metallic);
                    vec3 f = FresnelSchlick(max(dot(h, v), 0.0), f0);
                    float d = DistributionGGX(n, h, roughness);
                    float g = GeometrySchlickGGX(nDotV, roughness) * GeometrySchlickGGX(nDotL, roughness);
                    vec3 specular = d * g * f / max(4.0 * nDotV * nDotL, 0.001);
                    vec3 diffuse = (1.0 - f) * (1.0 - metallic) * albedo / PI;
                    return (diffuse + specular) * lightColor * intensity * nDotL;
                }
                vec3 ApplyNormalMap(vec3 normal, vec2 uv)
                {
                    if (NormalUvSettings.z < 0.5) return normalize(normal);
                    vec3 dp1 = dFdx(fsin_WorldPosition);
                    vec3 dp2 = dFdy(fsin_WorldPosition);
                    vec2 duv1 = dFdx(uv);
                    vec2 duv2 = dFdy(uv);
                    float determinant = duv1.x * duv2.y - duv1.y * duv2.x;
                    if (abs(determinant) < 1e-8) return normalize(normal);
                    vec3 tangent = (dp1 * duv2.y - dp2 * duv1.y) / determinant;
                    tangent -= normal * dot(normal, tangent);
                    float tangentLengthSquared = dot(tangent, tangent);
                    if (tangentLengthSquared < 1e-12) return normalize(normal);
                    tangent *= inversesqrt(tangentLengthSquared);
                    vec3 bitangent = normalize(cross(normal, tangent)) * (determinant < 0.0 ? -1.0 : 1.0);
                    vec3 mapNormal = texture(sampler2D(NormalTexture, NormalSampler), uv).xyz * 2.0 - 1.0;
                    mapNormal.xy *= PbrFactors.z;
                    return normalize(mat3(tangent, bitangent, normal) * mapNormal);
                }
                float StormPath(vec2 from, vec2 ray, float radius)
                {
                    float a = max(dot(ray, ray), 1e-4);
                    float b = dot(from, ray);
                    float d = b * b - a * (dot(from, from) - radius * radius);
                    float inside = 0.0;
                    if (d > 0.0)
                    {
                        float q = sqrt(d);
                        inside = max(0.0, min(1.0, (q - b) / a) - max(0.0, (-b - q) / a));
                    }
                    return length(ray) * (1.0 - inside);
                }
                vec3 ApplyStorm(vec3 color)
                {
                    float eyeRadius = StormCenterRadius.z;
                    if (eyeRadius <= 0.0)
                    {
                        return color;
                    }
                    vec3 ray = fsin_WorldPosition - CameraPosition.xyz;
                    vec2 center = StormCenterRadius.xy;
                    vec2 at = fsin_WorldPosition.xz - center;
                    float past = length(at) - eyeRadius;
                    vec2 camRel = CameraPosition.xz - center;
                    if (past < -2.5 && dot(camRel, camRel) < eyeRadius * eyeRadius)
                    {
                        return color;
                    }
                    float shade = smoothstep(0.0, 6.0, past);
                    float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
                    color = mix(color, mix(vec3(luma), color, 0.55) * vec3(0.44, 0.45, 0.70), shade * 0.85);
                    color = mix(color, StormColorDensity.rgb, StormCenterRadius.w * (1.0 - exp(-StormPath(CameraPosition.xz - center, ray.xz, eyeRadius) * StormColorDensity.w)));
                    float turn = atan(at.y, at.x);
                    float crackle = 0.72 + 0.28 * sin(turn * 41.0 + StormTime.x * 2.3) * sin(turn * 97.0 - StormTime.x * 3.7);
                    float line = exp(-past * past * 26.0) * 1.7 + exp(-abs(past) * 1.5) * 0.36;
                    return color + vec3(0.42, 0.36, 1.0) * line * crackle;
                }
                vec3 ApplyFog(vec3 color)
                {
                    if (FogParameters.w < 0.5)
                    {
                        return ApplyStorm(color);
                    }

                    float depth = distance(fsin_WorldPosition, CameraPosition.xyz);
                    float factor;
                    if (FogParameters.z < 0.5)
                    {
                        float d = FogColorDensity.w * depth;
                        factor = 1.0 - exp(-d * d);
                    }
                    else if (FogParameters.z < 1.5)
                    {
                        factor = 1.0 - exp(-FogColorDensity.w * depth);
                    }
                    else
                    {
                        factor = clamp((depth - FogParameters.x) / max(FogParameters.y - FogParameters.x, 0.001), 0.0, 1.0);
                    }

                    return ApplyStorm(mix(color, FogColorDensity.rgb, clamp(factor, 0.0, 1.0)));
                }
                void main()
                {
                    bool doubleSided = MrUvSettings.w > 0.5;
                    if (!gl_FrontFacing && !doubleSided) discard;
                    vec2 baseUv = MaterialUv(SelectUv(BaseUvSettings.y), BaseUvScaleOffset, BaseUvSettings);
                    vec4 base = texture(sampler2D(BaseColorTexture, BaseColorSampler), baseUv) * fsin_Color * BaseColorFactor;
                    int alphaMode = int(BaseUvSettings.w + 0.5);
                    if ((alphaMode == 1 || (alphaMode == 0 && BaseUvSettings.z > 0.0)) && base.a < BaseUvSettings.z) discard;
                    float metallic = clamp(PbrFactors.x, 0.0, 1.0);
                    float roughness = clamp(PbrFactors.y, 0.04, 1.0);
                    if (MrUvSettings.z > 0.5)
                    {
                        vec2 uv = MaterialUv(SelectUv(MrUvSettings.y), MrUvScaleOffset, MrUvSettings);
                        vec4 packed = texture(sampler2D(MetallicRoughnessTexture, MetallicRoughnessSampler), uv);
                        roughness = clamp(roughness * packed.g, 0.04, 1.0);
                        metallic = clamp(metallic * packed.b, 0.0, 1.0);
                    }
                    vec3 n = normalize(fsin_WorldNormal);
                    if (!gl_FrontFacing && doubleSided) n = -n;
                    vec2 normalUv = MaterialUv(SelectUv(NormalUvSettings.y), NormalUvScaleOffset, NormalUvSettings);
                    n = ApplyNormalMap(n, normalUv);
                    // Debug channels replace the final colour rather than tinting it, and skip fog, because a fogged
                    // albedo view is a lie about the albedo (the OpenGL stage's rule, byte for byte in meaning). They
                    // sit ahead of the lightmap's early return so a lightmapped surface answers the same question a
                    // lit one does. 9 is the wireframe view: both backends switch the fill to lines for it — OpenGL
                    // with a polygon mode, this one with a twin of every colour-pass pipeline — and the shading is
                    // left alone, so the channel shows where the edges are without hiding what the fragments cost.
                    if (DebugSettings.x > 0.5)
                    {
                        int channel = int(DebugSettings.x + 0.5);
                        vec3 debugColor = base.rgb;
                        if (channel == 2) debugColor = n * 0.5 + 0.5;
                        else if (channel == 3) debugColor = vec3(roughness);
                        else if (channel == 4) debugColor = vec3(metallic);
                        else if (channel == 5)
                        {
                            vec2 aoUv = MaterialUv(SelectUv(OcclusionUvSettings.y), OcclusionUvScaleOffset, OcclusionUvSettings);
                            debugColor = vec3(OcclusionUvSettings.z > 0.5
                                ? texture(sampler2D(OcclusionTexture, OcclusionSampler), aoUv).r : 1.0);
                        }
                        else if (channel == 6) debugColor = vec3(ShadowFactor(fsin_WorldPosition, n));
                        else if (channel == 7)
                        {
                            vec3 emissive = EmissiveColorStrength.rgb;
                            if (EmissiveUvSettings.z > 0.5)
                            {
                                vec2 emissiveUv = MaterialUv(SelectUv(EmissiveUvSettings.y), EmissiveUvScaleOffset, EmissiveUvSettings);
                                emissive *= texture(sampler2D(EmissiveTexture, EmissiveSampler), emissiveUv).rgb;
                            }
                            debugColor = emissive * EmissiveColorStrength.w;
                        }
                        else if (channel == 8)
                        {
                            // The probe field as irradiance. This backend reads environment cubes rather than a
                            // spherical-harmonic pair, so the global probe stands in for the field the OpenGL
                            // channel evaluates from uProbeSH; both answer whether anything bounces here.
                            debugColor = EnvironmentSettings.w > 0.5
                                ? texture(samplerCube(GlobalIrradianceTexture, GlobalIrradianceSampler), n).rgb
                                : vec3(0.0);
                        }

                        fsout_Color = vec4(debugColor, base.a);
                        return;
                    }

                    bool hasLightmap = LightmapSettings.x > 0.5;
                    bool mixedLightmap = hasLightmap && LightmapSettings.y > 0.5;
                    vec3 bakedContribution = vec3(0.0);
                    if (hasLightmap)
                    {
                        vec3 baked = texture(sampler2D(LightmapTexture, LightmapSampler), fsin_Uv1).rgb;
                        vec2 aoUv = MaterialUv(SelectUv(OcclusionUvSettings.y), OcclusionUvScaleOffset, OcclusionUvSettings);
                        float aoSample = OcclusionUvSettings.z > 0.5
                            ? texture(sampler2D(OcclusionTexture, OcclusionSampler), aoUv).r : 1.0;
                        baked *= mix(1.0, aoSample, clamp(PbrFactors.w, 0.0, 1.0));
                        if (!mixedLightmap)
                        {
                            vec2 emissiveUv = MaterialUv(SelectUv(EmissiveUvSettings.y), EmissiveUvScaleOffset, EmissiveUvSettings);
                            vec3 emissive = EmissiveColorStrength.rgb;
                            if (EmissiveUvSettings.z > 0.5)
                                emissive *= texture(sampler2D(EmissiveTexture, EmissiveSampler), emissiveUv).rgb;
                            fsout_Color = vec4(ApplyFog(base.rgb * baked + emissive * EmissiveColorStrength.w), base.a);
                            return;
                        }
                        bakedContribution = base.rgb * baked;
                    }

                    vec3 v = normalize(CameraPosition.xyz - fsin_WorldPosition);
                    vec3 f0 = mix(vec3(0.04), base.rgb, metallic);
                    vec3 result = vec3(0.0);
                    vec3 ambientLighting = vec3(0.0);
                    if (EnvironmentSettings.w > 0.5)
                    {
                        vec3 environmentFresnel = FresnelSchlick(max(dot(n, v), 0.0), f0);
                        vec3 diffuseWeight = (1.0 - environmentFresnel) * (1.0 - metallic);
                        float primaryRaw = 0.0;
                        float secondaryRaw = 0.0;
                        if (ProbeWeights.x > 0.5)
                        {
                            vec3 outsideDistance = max(max(ProbeBoxMin.xyz - fsin_WorldPosition,
                                fsin_WorldPosition - ProbeBoxMax.xyz), vec3(0.0));
                            float distanceOutside = length(outsideDistance);
                            primaryRaw = ProbeBoxMax.w > 1e-5
                                ? clamp(1.0 - distanceOutside / ProbeBoxMax.w, 0.0, 1.0)
                                : distanceOutside <= 1e-5 ? 1.0 : 0.0;
                        }
                        if (ProbeWeights.y > 0.5)
                        {
                            vec3 outsideDistance = max(max(SecondaryProbeBoxMin.xyz - fsin_WorldPosition,
                                fsin_WorldPosition - SecondaryProbeBoxMax.xyz), vec3(0.0));
                            float distanceOutside = length(outsideDistance);
                            secondaryRaw = SecondaryProbeBoxMax.w > 1e-5
                                ? clamp(1.0 - distanceOutside / SecondaryProbeBoxMax.w, 0.0, 1.0)
                                : distanceOutside <= 1e-5 ? 1.0 : 0.0;
                        }
                        float rawTotal = primaryRaw + secondaryRaw;
                        float localTotal = ProbeWeights.z > 0.5 ? min(rawTotal, 1.0) : (rawTotal > 1e-5 ? 1.0 : 0.0);
                        float primaryWeight = rawTotal > 1e-5 ? localTotal * primaryRaw / rawTotal : 0.0;
                        float secondaryWeight = rawTotal > 1e-5 ? localTotal * secondaryRaw / rawTotal : 0.0;
                        float globalWeight = ProbeWeights.z > 0.5 ? 1.0 - localTotal : 0.0;
                        vec3 primaryIrradiance = texture(samplerCube(IrradianceTexture, IrradianceSampler), n).rgb;
                        vec3 secondaryIrradiance = texture(samplerCube(SecondaryIrradianceTexture, SecondaryIrradianceSampler), n).rgb;
                        vec3 globalIrradiance = texture(samplerCube(GlobalIrradianceTexture, GlobalIrradianceSampler), n).rgb;
                        vec3 irradiance = globalIrradiance * globalWeight +
                            primaryIrradiance * primaryWeight + secondaryIrradiance * secondaryWeight;
                        vec3 reflection = reflect(-v, n);
                        vec3 primaryReflection = BoxProjectedReflection(fsin_WorldPosition, reflection,
                            ProbeCenter.xyz, ProbeBoxMin.xyz, ProbeBoxMax.xyz);
                        vec3 secondaryReflection = BoxProjectedReflection(fsin_WorldPosition, reflection,
                            SecondaryProbeCenter.xyz, SecondaryProbeBoxMin.xyz, SecondaryProbeBoxMax.xyz);
                        vec3 primaryPrefiltered = textureLod(samplerCube(PrefilteredEnvironment, PrefilteredSampler),
                            primaryReflection, roughness * EnvironmentSettings.y).rgb;
                        vec3 secondaryPrefiltered = textureLod(samplerCube(SecondaryPrefilteredEnvironment, SecondaryPrefilteredSampler),
                            secondaryReflection, roughness * SecondaryProbeLod.x).rgb;
                        vec3 globalPrefiltered = textureLod(samplerCube(GlobalPrefilteredEnvironment, GlobalPrefilteredSampler),
                            reflection, roughness * EnvironmentSettings.z).rgb;
                        vec3 prefiltered = globalPrefiltered * globalWeight +
                            primaryPrefiltered * primaryWeight + secondaryPrefiltered * secondaryWeight;
                        vec2 brdf = texture(sampler2D(BrdfLutTexture, BrdfLutSampler),
                                            vec2(max(dot(n, v), 0.0), roughness)).rg;
                        vec3 specularIbl = prefiltered * (f0 * brdf.x + brdf.y);
                        if (!mixedLightmap)
                            ambientLighting += diffuseWeight * irradiance * base.rgb;
                        ambientLighting += specularIbl;
                    }
                    if (DirectionalFlags.x > 0.5)
                    {
                        vec3 l = normalize(DirectionalDirectionIntensity.xyz);
                        if (EnvironmentSettings.w < 0.5 && !mixedLightmap)
                            ambientLighting += DirectionalColorAmbient.rgb * DirectionalDirectionIntensity.w *
                                               DirectionalColorAmbient.w * base.rgb * (1.0 - metallic);
                        if (!mixedLightmap || DirectionalFlags.y < 0.5)
                            result += DirectPbr(DirectionalColorAmbient.rgb, DirectionalDirectionIntensity.w,
                                                n, v, l, base.rgb, metallic, roughness) * ShadowFactor(fsin_WorldPosition, n);
                    }
                    // Forward+ tiled locals: this fragment's tile names the table slots it evaluates, replacing
                    // the fixed per-type uniform arrays (and their 4+4 cap). Rows per light are
                    // [position+range, color+intensity, spotDirection+cosOuter, (cosInner, shadowSlot, type,
                    // spare)]; a negative intensity is the bake-contribution flag. Assignment is a superset
                    // test (range sphere against tile slice), so shading stays exact per fragment.
                    if (TiledLightsHeader.x > 0.5)
                    {
                        ivec2 tileCoord = ivec2(int(gl_FragCoord.x) / 16, int(gl_FragCoord.y) / 16);
                        tileCoord.x = min(tileCoord.x, int(TiledLightsHeader.x) - 1);
                        tileCoord.y = min(tileCoord.y, int(TiledLightsHeader.y) - 1);
                        // CPU tile row 0 is the top of the screen; gl_FragCoord counts up from the bottom.
                        int tileIndex = (int(TiledLightsHeader.y) - 1 - tileCoord.y) * int(TiledLightsHeader.x) + tileCoord.x;
                        vec4 tileEntry = Entries[int(TiledLightsHeader.z) + tileIndex];
                        int listStart = int(TiledLightsHeader.z) + int(TiledLightsHeader.x) * int(TiledLightsHeader.y);
                        int tileOffset = int(tileEntry.x + 0.5);
                        int tileCount = int(tileEntry.y + 0.5);

                        for (int k = 0; k < tileCount; k++)
                        {
                            int slot = int(Entries[listStart + tileOffset + k].x + 0.5);
                            vec4 positionRange = Entries[slot * 4];
                            vec4 colorIntensity = Entries[slot * 4 + 1];
                            if (mixedLightmap && colorIntensity.w < 0.0) continue;
                            vec4 lanes = Entries[slot * 4 + 3];

                            vec3 delta = positionRange.xyz - fsin_WorldPosition;
                            float distanceToLight = length(delta);
                            vec3 l = normalize(delta);
                            float attenuation = pow(clamp(1.0 - distanceToLight / max(positionRange.w, 0.001), 0.0, 1.0), 2.0);
                            float intensity = abs(colorIntensity.w) * attenuation;

                            if (lanes.z > 0.5)
                            {
                                vec4 directionCos = Entries[slot * 4 + 2];
                                float theta = dot(-l, normalize(directionCos.xyz));
                                float cone = clamp((theta - directionCos.w) /
                                                   max(lanes.x - directionCos.w, 0.0001), 0.0, 1.0);
                                intensity *= cone;
                            }

                            float localShadow = lanes.y > -0.5
                                ? LocalShadowFactor(int(lanes.z + 0.5), int(lanes.y + 0.5), fsin_WorldPosition, n,
                                                    positionRange.xyz, positionRange.w, max(dot(n, l), 0.0))
                                : 1.0;
                            result += DirectPbr(colorIntensity.rgb, intensity, n, v, l, base.rgb, metallic, roughness) * localShadow;
                        }
                    }
                    if (DirectionalFlags.x < 0.5 && TiledLightsHeader.z < 0.5 && EnvironmentSettings.w < 0.5)
                        result = mixedLightmap ? vec3(0.0) : base.rgb;
                    vec2 aoUv = MaterialUv(SelectUv(OcclusionUvSettings.y), OcclusionUvScaleOffset, OcclusionUvSettings);
                    float aoSample = OcclusionUvSettings.z > 0.5
                        ? texture(sampler2D(OcclusionTexture, OcclusionSampler), aoUv).r : 1.0;
                    float ao = mix(1.0, aoSample, clamp(PbrFactors.w, 0.0, 1.0));
                    result += ambientLighting * ao;
                    vec2 emissiveUv = MaterialUv(SelectUv(EmissiveUvSettings.y), EmissiveUvScaleOffset, EmissiveUvSettings);
                    vec3 emissive = EmissiveColorStrength.rgb;
                    if (EmissiveUvSettings.z > 0.5)
                        emissive *= texture(sampler2D(EmissiveTexture, EmissiveSampler), emissiveUv).rgb;
                    result += emissive * EmissiveColorStrength.w;
                    result += bakedContribution;
                    fsout_Color = vec4(ApplyFog(result), base.a);
                }";

        ShaderDescription vertexShaderDesc = new(ShaderStages.Vertex, Encoding.UTF8.GetBytes(vertexCode), "main");
        ShaderDescription fragmentShaderDesc = new(ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragmentCode), "main");
        Shader[] shaders = factory.CreateFromSpirv(vertexShaderDesc, fragmentShaderDesc);

        // The skinned twin: the same fragment over VeldridSkinShaders' scene stage, which applies the joint
        // palette before the model matrix.
        ShaderDescription skinnedVertexDesc = new(ShaderStages.Vertex, Encoding.UTF8.GetBytes(VeldridSkinShaders.SceneVertex), "main");
        Shader[] skinned = factory.CreateFromSpirv(skinnedVertexDesc, fragmentShaderDesc);
        return (shaders[0], shaders[1], skinned[0], skinned[1]);
    }

    /// <summary>
    /// The instanced twin of the static vertex stage, paired with the same fragment stage as <see cref="LoadShaders"/>.
    /// Locations 7–11 are the second vertex layout's elements (the per-vertex layout owns 0–6, bone rows included), and
    /// the MVP buffer carries view-projection in its first matrix for these pipelines: the instance matrix stands
    /// where the model matrix stands in the static stage, and the tint lane multiplies the vertex colour.
    /// </summary>
    internal static Shader LoadInstancedVertexShader(ResourceFactory factory)
    {
        const string vertexCode = @"
                #version 450
                layout(location = 0) in vec3 Position;
                layout(location = 1) in vec3 Normal;
                layout(location = 2) in vec4 Color;
                layout(location = 3) in vec2 TexCoord;
                layout(location = 4) in vec2 TexCoord1;
                layout(location = 7) in vec4 InstanceColumn0;
                layout(location = 8) in vec4 InstanceColumn1;
                layout(location = 9) in vec4 InstanceColumn2;
                layout(location = 10) in vec4 InstanceColumn3;
                layout(location = 11) in vec4 InstanceTint;
                layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; mat4 model; };
                layout(location = 0) out vec4 fsin_Color;
                layout(location = 1) out vec2 fsin_Uv0;
                layout(location = 2) out vec2 fsin_Uv1;
                layout(location = 3) out vec3 fsin_WorldPosition;
                layout(location = 4) out vec3 fsin_WorldNormal;
                void main()
                {
                    mat4 instanceModel = mat4(InstanceColumn0, InstanceColumn1, InstanceColumn2, InstanceColumn3);
                    vec4 worldPosition = instanceModel * vec4(Position, 1.0);
                    gl_Position = mvp * instanceModel * vec4(Position, 1.0);
                    fsin_Color = Color * InstanceTint;
                    fsin_Uv0 = TexCoord;
                    fsin_Uv1 = TexCoord1;
                    fsin_WorldPosition = worldPosition.xyz;
                    fsin_WorldNormal = normalize(mat3(transpose(inverse(instanceModel))) * Normal);
                }";

        ShaderDescription vertexShaderDesc = new(ShaderStages.Vertex, Encoding.UTF8.GetBytes(vertexCode), "main");
        return factory.CreateFromSpirv(vertexShaderDesc);
    }

    /// <summary>
    /// The §4.4 prepass fragment stage: world normal encoded to [0,1] out, depth from the attachment.
    /// Pairs with all three scene vertex stages (static, instanced, skinning), which all output
    /// <c>fsin_WorldNormal</c> at location 4 — the twin of the OpenGL prepass.frag.
    /// </summary>
    internal static Shader LoadPrepassFragmentShader(ResourceFactory factory)
    {
        const string fragmentCode = @"
                #version 450
                layout(location = 0) out vec4 fsout_Color;
                layout(location = 4) in vec3 fsin_WorldNormal;
                void main()
                {
                    fsout_Color = vec4(normalize(fsin_WorldNormal) * 0.5 + 0.5, 1.0);
                }";

        ShaderDescription fragmentShaderDesc = new(ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragmentCode), "main");
        return factory.CreateFromSpirv(fragmentShaderDesc);
    }

    internal static (Shader, Shader, Shader, Shader) LoadOutlineShaders(ResourceFactory factory)
    {
        const string vertexCode = @"
                #version 450
                layout(location = 0) in vec3 Position;
                layout(location = 1) in vec4 Color;
                layout(location = 2) in vec2 TexCoord;

                layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; };

                void main() 
                { 
                    gl_Position = mvp * vec4(Position, 1); 
                }";

        const string fragmentCode = @"
                #version 450
                layout(location = 0) out vec4 fsout_Color;

                void main() 
                { 
                    fsout_Color = vec4(1.0, 0.8, 0.0, 1.0); // Yellow
                }";

        ShaderDescription vertexShaderDesc = new ShaderDescription(
            ShaderStages.Vertex, Encoding.UTF8.GetBytes(vertexCode), "main");
        ShaderDescription fragmentShaderDesc = new ShaderDescription(
            ShaderStages.Fragment, Encoding.UTF8.GetBytes(fragmentCode), "main");

        Shader[] shaders = factory.CreateFromSpirv(vertexShaderDesc, fragmentShaderDesc);
        ShaderDescription skinnedVertexDesc = new ShaderDescription(
            ShaderStages.Vertex, Encoding.UTF8.GetBytes(VeldridSkinShaders.OutlineVertex), "main");
        Shader[] skinned = factory.CreateFromSpirv(skinnedVertexDesc, fragmentShaderDesc);
        return (shaders[0], shaders[1], skinned[0], skinned[1]);
    }
}
