#version 330 core

in vec4 fsin_Color;
in vec2 fsin_TexCoord;
in vec2 fsin_RawTexCoord;
in vec2 fsin_RawTexCoord1;
in vec3 FragPos;
in vec3 Normal;

struct Material {
    sampler2D texture_diffuse;
    sampler2D metallicRoughness;
    sampler2D normalMap;
    sampler2D occlusionMap;
    sampler2D emissiveMap;
};

struct DirLight {
    vec3 direction;
    vec3 color;
    float intensity;
    float ambientStrength;
};

out vec4 FragColor;

// What a fragment is made of before any light reaches it. It starts as the material describes it. A material with a
// custom shader is drawn by a copy of this stage with OVERCORE_SURFACE defined and the shader's surface() appended,
// which may change any of it; OVERCORE_UNLIT skips the lighting altogether.
struct Surface
{
    // Where the fragment is and what the vertex stage handed it, to read.
    vec3 position; // world space
    vec2 uv;       // UV0, as authored or as vertex() left it
    vec2 uv2;      // UV1
    vec2 tiledUv;  // the base colour's UV, after the material's tiling, rotation and offset
    vec4 color;    // vertex colour

    // What it is made of, to change.
    vec3 albedo;
    float alpha;
    vec3 emission;
    vec3 normal;   // world space
    float metallic;
    float roughness;
    float occlusion;
};

#ifdef OVERCORE_SURFACE
void surface(inout Surface s);
#endif


// ---------------------------------------------------------------- shadows
//
// One depth texture with a layer per cascade, not four textures: GLSL 330 indexes a sampler array only by a constant
// expression, so a run-time cascade index can only be a texture layer. The comparison is done here rather than through
// sampler2DArrayShadow, because the bias has to be applied before the filter and a PCF tent has to be built around it.
uniform sampler2DArray uShadowMap;
uniform mat4 uShadowMatrices[4];
uniform vec4 uCascadeSplits;
uniform int uCascadeCount;
uniform float uShadowDistance;
uniform float uShadowNearPlane;
uniform float uShadowBias;
uniform float uShadowNormalBias;
uniform float uShadowStrength;
uniform float uShadowSoftness;
uniform float uShadowBlendBand;
uniform vec4 uShadowTexelSize;
uniform int uReceiveShadows;
uniform vec3 uCameraForward;
uniform sampler2D uLocalShadowMap;
uniform sampler2D uLocalShadowMatrices;
uniform vec4 uLocalShadowInfo[16];
uniform vec4 uLocalShadowParameters[16];
uniform vec4 uLocalShadowMeta;



// --- Uniforms ---
uniform vec3 uViewPos;

uniform vec4 uFogColorDensity;
uniform vec4 uFogParameters;

uniform vec4 uStorm;        // Storm eye: radius, haze per metre, max haze, time (SceneStorm)
uniform vec3 uStormColor;
uniform vec2 uStormCenter;

// Share of a view ray that runs outside the storm eye, in metres (Lootopia's stormPath).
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

// The storm volume (SceneStorm): overcast shade outside the eye, violet murk along the view ray,
// and a charged crackling line where the wall meets the ground.
vec3 ApplyStorm(vec3 color)
{
    if (uStorm.x <= 0.0)
    {
        return color;
    }

    vec3 ray = FragPos - uViewPos;
    vec2 at = FragPos.xz - uStormCenter;
    float past = length(at) - uStorm.x;
    vec2 camRel = uViewPos.xz - uStormCenter;
    if (past < -2.5 && dot(camRel, camRel) < uStorm.x * uStorm.x)
    {
        return color;
    }

    float shade = smoothstep(0.0, 6.0, past);
    float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
    color = mix(color, mix(vec3(luma), color, 0.55) * vec3(0.44, 0.45, 0.70), shade * 0.85);
    color = mix(color, uStormColor, uStorm.z * (1.0 - exp(-StormPath(uViewPos.xz - uStormCenter, ray.xz, uStorm.x) * uStorm.y)));

    float turn = atan(at.y, at.x);
    float crackle = 0.72 + 0.28 * sin(turn * 41.0 + uStorm.w * 2.3) * sin(turn * 97.0 - uStorm.w * 3.7);
    float line = exp(-past * past * 26.0) * 1.7 + exp(-abs(past) * 1.5) * 0.36;
    return color + vec3(0.42, 0.36, 1.0) * line * crackle;
}

vec3 ApplyFog(vec3 color)
{
    if (uFogParameters.w < 0.5)
    {
        return ApplyStorm(color);
    }

    float depth = distance(FragPos, uViewPos);
    float factor;
    if (uFogParameters.z < 0.5)
    {
        float d = uFogColorDensity.w * depth;
        factor = 1.0 - exp(-d * d);
    }
    else if (uFogParameters.z < 1.5)
    {
        factor = 1.0 - exp(-uFogColorDensity.w * depth);
    }
    else
    {
        factor = clamp((depth - uFogParameters.x) / max(uFogParameters.y - uFogParameters.x, 0.001), 0.0, 1.0);
    }

    return ApplyStorm(mix(color, uFogColorDensity.rgb, clamp(factor, 0.0, 1.0)));
}
uniform vec3 uEmissive;
uniform float uEmissiveStrength;
uniform vec4 uBaseColorFactor;
uniform float uMetallicFactor;
uniform float uRoughnessFactor;
uniform samplerCube uIrradianceMap;
uniform samplerCube uPrefilteredEnvironment;
uniform samplerCube uSecondaryIrradianceMap;
uniform samplerCube uSecondaryPrefilteredEnvironment;
uniform samplerCube uGlobalIrradianceMap;
uniform samplerCube uGlobalPrefilteredEnvironment;
uniform int uHasEnvironment;
uniform float uPrefilteredMaxLod;
uniform float uLocalProbeWeight;
uniform float uSecondaryProbeWeight;
uniform float uGlobalPrefilteredMaxLod;
uniform float uSecondaryPrefilteredMaxLod;
uniform vec3 uProbeCenter;
uniform vec4 uProbeBoxMin;
uniform vec4 uProbeBoxMax;
uniform vec3 uSecondaryProbeCenter;
uniform vec4 uSecondaryProbeBoxMin;
uniform vec4 uSecondaryProbeBoxMax;
uniform sampler2D uBrdfLut;
uniform int uHasMetallicRoughnessMap;
uniform int uHasNormalMap;
uniform int uHasOcclusionMap;
uniform int uHasEmissiveMap;
uniform float uNormalScale;
uniform float uOcclusionStrength;
uniform vec2 uMetallicRoughnessTiling;
uniform vec2 uMetallicRoughnessOffset;
uniform float uMetallicRoughnessRotation;
uniform int uMetallicRoughnessCoordinate;
uniform vec2 uNormalTiling;
uniform vec2 uNormalOffset;
uniform float uNormalRotation;
uniform int uNormalCoordinate;
uniform vec2 uOcclusionTiling;
uniform vec2 uOcclusionOffset;
uniform float uOcclusionRotation;
uniform int uOcclusionCoordinate;
uniform vec2 uEmissiveTiling;
uniform vec2 uEmissiveOffset;
uniform float uEmissiveRotation;
uniform int uEmissiveCoordinate;

uniform Material uMaterial;
uniform sampler2D uLightmap;
// 0: no map, 1: baked-only, 2: baked plus realtime-only lights.
uniform int uHasLightmap;
uniform int uDirectionalBaked;

// The cutout test's threshold, beside the rest of the material's uniforms rather than in the shadow block: it belongs
// to the surface, and the depth pass reads the same value for the same material.
uniform float uAlphaCutoff;
uniform int uAlphaMode;
uniform int uDoubleSided;

uniform DirLight uDirLight;
uniform bool uHasDirLight;

// Light probes (docs/light-probes.md): the indirect light at this object, as order-2 spherical harmonics in
// Unity's coefficient order, interpolated on the CPU at the object's centre and uploaded per draw. uProbeLighting
// is 0 unless the scene has probe coverage, and then the flat ambient term is used instead — a scene without
// probes draws exactly what it drew before this layer existed.
uniform int uProbeLighting;
uniform vec3 uProbeSH[9];

// The debug channel, by value from Overcore.Rendering.DebugView. One uniform compare per fragment when off; when
// on, the input it names is written straight out before fog, because a fogged albedo view is a lie about albedo.
uniform int uDebugView;

// The Lambertian response per unit albedo, band-convolved: the shader mirror of
// SphericalHarmonicsL2.Evaluate. k = (1, 2/3, 1/4) is applied per band as the coefficients are read, and the
// clamp is the same one a bake applies before it stores a field — a ringing reconstruction can go negative.
vec3 ProbeIrradiance(vec3 n)
{
    vec3 band0 = uProbeSH[0] * 0.282095;
    vec3 band1 = uProbeSH[1] * (0.488603 * n.y)
               + uProbeSH[2] * (0.488603 * n.z)
               + uProbeSH[3] * (0.488603 * n.x);
    vec3 band2 = uProbeSH[4] * (1.092548 * n.x * n.y)
               + uProbeSH[5] * (1.092548 * n.y * n.z)
               + uProbeSH[6] * (0.315392 * (3.0 * n.z * n.z - 1.0))
               + uProbeSH[7] * (1.092548 * n.x * n.z)
               + uProbeSH[8] * (0.546274 * (n.x * n.x - n.y * n.y));
    return max(band0 + band1 * (2.0 / 3.0) + band2 * 0.25, vec3(0.0));
}

// Forward+ locals (docs/render-pipeline.md §4.3): one packed texture holds the light table, a per-tile
// (offset, count) table and the flattened tile lists; uTiledLights is (tile cols, tile rows, table texels).
// The fetch width is OpenGLTiledLightTexture.Width's — the two must agree. The sampler is declared only where
// a seventeenth texture unit exists (this stage already uses sixteen); OpenGLSceneProgram defines
// OVERCORE_TILED_LIGHTS on those drivers and the tile loop below compiles out elsewhere.
#ifdef OVERCORE_TILED_LIGHTS
uniform sampler2D uTiledLightTexture;
uniform vec4 uTiledLights;

vec4 TiledTexel(int index)
{
    return texelFetch(uTiledLightTexture, ivec2(index % 2048, index / 2048), 0);
}
#endif


// How much of the directional light reaches this fragment: 1 is fully lit, 0 is fully shadowed.
//
// Stated in terms of what it is not: it does not touch the ambient, emissive or skybox terms, and it multiplies the
// directional light alone. A shadow that dimmed the ambient would be a scene that goes black in a corner rather than
// one that is in shade.
float CascadeVisibility(int cascade, vec3 worldPos, vec3 normal, float ndotl)
{
    vec4 lightSpace = uShadowMatrices[cascade] * vec4(worldPos, 1.0);
    vec3 projected = lightSpace.xyz / lightSpace.w;

    // The depth the depth buffer holds for this fragment, in the space it is actually stored in.
    //
    // System.Numerics.CreateOrthographicOffCenter emits NDC depth in [0, 1] — it is the Direct3D convention — and
    // OpenGL's viewport transform then maps that to [(0 + 1) / 2, (1 + 1) / 2]. So a caster's stored depth spans
    // [0.5, 1], and comparing it against the raw NDC value is comparing two different encodings: for a floor at 60 m
    // behind a caster at 30 m the raw comparison reports "lit" and no shadow appears anywhere, on any object, ever.
    // Remapping here rather than in the matrix keeps the matrix in one convention, which is what makes the fit's tests
    // meaningful — they assert the box's extents and the snapping, not OpenGL's clip convention.
    float storedDepth = (projected.z + 1.0) * 0.5;

    // Orthographic x/y are in NDC [-1, 1], unlike the depth buffer's [0, 1] range. Convert them to the texture's
    // [0, 1] coordinates before both bounds testing and sampling; using raw NDC silently loses half of each cascade.
    vec2 shadowUv = projected.xy * 0.5 + 0.5;
    if (shadowUv.x < 0.0 || shadowUv.x > 1.0 || shadowUv.y < 0.0 || shadowUv.y > 1.0 ||
        projected.z < 0.0 || storedDepth > 1.0)
    {
        return 1.0;
    }

    // Slope-scaled bias: grows toward a grazing angle, where one texel spans more depth, and is clamped because past a
    // point a floor seen edge-on flickers between lit and unlit. The clamp is tan(acos(0.1)) worth of slope.
    float slope = min(tan(acos(clamp(ndotl, 0.0, 1.0))), 6.0);

    // uShadowBias is a distance in world units, and a cascade's depth range is as long as the cascade is wide. The
    // matrix's depth row is 1 / (far - near) long and the buffer holds half of NDC depth, so this is the stored depth
    // that one unit towards the light covers here.
    mat4 shadowMatrix = uShadowMatrices[cascade];
    float depthPerUnit = 0.5 * length(vec3(shadowMatrix[0][2], shadowMatrix[1][2], shadowMatrix[2][2]));
    float bias = uShadowBias * max(slope, 0.2) * depthPerUnit;

    vec3 coord = vec3(shadowUv, float(cascade));
    float texel = uShadowSoftness;

    if (texel <= 0.0)
    {
        return step(storedDepth - bias, texture(uShadowMap, coord).r);
    }

    // A 3x3 tent, weighted [1 2 1] per axis. Separable in weight, not in taps: nine fetches, and the shape is what
    // makes an edge read as soft rather than noisy.
    ivec2 size = textureSize(uShadowMap, 0).xy;
    vec2 step_uv = vec2(texel) / vec2(size);

    float sum = 0.0;
    float total = 0.0;

    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            float weight = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
            float depth = texture(uShadowMap, coord + vec3(vec2(x, y) * step_uv, 0.0)).r;

            sum += weight * step(storedDepth - bias, depth);
            total += weight;
        }
    }

    return sum / total;
}

// Which cascade a fragment belongs to, by view depth. Not by gl_FragCoord.z: clip-space depth is non-linear in a
// perspective projection, so comparing it against an orthographic shadow map's linear depth is meaningless.
mat4 LocalShadowMatrix(int index)
{
    // One matrix per four RGBA texels, in the same order the old mat4 array was uploaded. texelFetch, not
    // texture(): these are exact data reads, and filtering between two matrix elements would corrupt a transform.
    int texel = index * 4;
    return mat4(
        texelFetch(uLocalShadowMatrices, ivec2(texel + 0, 0), 0),
        texelFetch(uLocalShadowMatrices, ivec2(texel + 1, 0), 0),
        texelFetch(uLocalShadowMatrices, ivec2(texel + 2, 0), 0),
        texelFetch(uLocalShadowMatrices, ivec2(texel + 3, 0), 0));
}
vec4 LocalShadowRect(int slot)
{
    // The face's atlas tile (minU, minV, sizeU, sizeV), one texel per slot after the matrices in the same data
    // texture; uLocalShadowMeta.z is where the rect row starts.
    return texelFetch(uLocalShadowMatrices, ivec2(int(uLocalShadowMeta.z + 0.5) + slot, 0), 0);
}

float LocalShadowFactor(int type, int lightIndex, vec3 worldPos, vec3 normal,
                        vec3 lightPosition, float lightRange, float ndotl)
{
    if (uReceiveShadows == 0 || uLocalShadowMeta.x < 0.5)
        return 1.0;

    for (int i = 0; i < int(uLocalShadowMeta.x); ++i)
    {
        vec4 info = uLocalShadowInfo[i];
        if (int(info.x + 0.5) != type || int(info.y + 0.5) != lightIndex)
            continue;

        vec4 parameters = uLocalShadowParameters[i];
        vec3 offsetPosition = worldPos + normal * parameters.z * lightRange * info.w;
        int face = 0;
        if (type == 0)
        {
            vec3 direction = offsetPosition - lightPosition;
            vec3 absoluteDirection = abs(direction);
            if (absoluteDirection.x >= absoluteDirection.y && absoluteDirection.x >= absoluteDirection.z)
                face = direction.x >= 0.0 ? 0 : 1;
            else if (absoluteDirection.y >= absoluteDirection.x && absoluteDirection.y >= absoluteDirection.z)
                face = direction.y >= 0.0 ? 2 : 3;
            else
                face = direction.z >= 0.0 ? 4 : 5;
        }

        int slot = int(info.z + 0.5) + face;

        // ShadowBias is a distance in world units, as it is for the sun. The light is the centre of each projection,
        // so a point moved that far towards it lands on the same texel, only nearer.
        float slope = min(tan(acos(clamp(ndotl, 0.0, 1.0))), 6.0);
        vec3 toLight = lightPosition - offsetPosition;
        vec3 biasedPosition = offsetPosition
            + toLight / max(length(toLight), 0.0001) * parameters.y * max(slope, 0.2);
        vec4 clip = LocalShadowMatrix(slot) * vec4(biasedPosition, 1.0);
        if (clip.w <= 0.0)
            return 1.0;
        vec3 projected = clip.xyz / clip.w;
        vec2 uv = projected.xy * 0.5 + 0.5;
        float storedDepth = (projected.z + 1.0) * 0.5;
        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 ||
            projected.z < 0.0 || projected.z > 1.0 || storedDepth > 1.0)
            return 1.0;

        // The face was rendered into a tile of the one atlas texture; its rect maps this light's 0..1 frustum
        // coordinates onto the tile. PCF taps clamp into the rect, so a tap at the frustum's rim repeats the edge
        // texel instead of reading the neighbouring tile.
        vec4 rect = LocalShadowRect(slot);
        vec2 atlasUv = rect.xy + uv * rect.zw;
        vec2 halfTexel = vec2(uLocalShadowMeta.y) * 0.5;
        float visibility = 1.0;
        if (parameters.w > 0.5)
        {
            vec2 texel = vec2(uLocalShadowMeta.y);
            float sum = 0.0;
            float total = 0.0;
            for (int y = -1; y <= 1; ++y)
            for (int x = -1; x <= 1; ++x)
            {
                float weight = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
                float depth = texture(uLocalShadowMap,
                    clamp(atlasUv + vec2(x, y) * texel, rect.xy + halfTexel, rect.xy + rect.zw - halfTexel)).r;
                sum += weight * step(storedDepth, depth);
                total += weight;
            }
            visibility = sum / total;
        }
        else
        {
            visibility = step(storedDepth, texture(uLocalShadowMap, atlasUv).r);
        }
        return mix(1.0, visibility, clamp(parameters.x, 0.0, 1.0));
    }
    return 1.0;
}

float ShadowFactor(vec3 worldPos, vec3 normal)
{
    if (uReceiveShadows == 0 || uCascadeCount == 0)
    {
        return 1.0;
    }

    // The eye's position is already a uniform, and the forward axis is what turns it into a view depth.
    float depth = dot(worldPos - uViewPos, uCameraForward);

    // Nearer than the light's own near plane, or past the last cascade: nothing to compare against. The first
    // condition is a per-light setting and the second is the cascade schedule's, so both are honoured rather than
    // either — a light with a large near plane is asked not to shadow what is right under the eye.
    if (depth < uShadowNearPlane || depth > uShadowDistance)
    {
        return 1.0;
    }

    float ndotl = max(dot(normal, normalize(uDirLight.direction)), 0.0);

    // The normal offset: move the sample off the surface along its own normal before projecting it. This is the bias
    // that fixes acne on a curved surface without detaching the shadow at the contact point.
    //
    // Per cascade, because one texel is a different number of metres in each. At the defaults the innermost cascade's
    // texel is 0.0125 m and the outermost's is 0.177 m, so an offset sized for the first is 14× too small in the last
    // and the outer cascade is where acne shows. Indexing by cascade is a constant expression, so the lookup is legal
    // here even though the sampler array would not be.
    int cascade = 0;

    while (cascade < uCascadeCount - 1 && depth > uCascadeSplits[cascade])
    {
        cascade++;
    }

    float texelWorld = uShadowTexelSize[cascade];

    vec3 offsetPos = worldPos + normal * (uShadowNormalBias * texelWorld);

    float visibility = CascadeVisibility(cascade, offsetPos, normal, ndotl);

    // Cross-fade into the next cascade over the last stretch of this one, so the seam where two maps meet is not a
    // line across the one surface every outdoor scene has: a floor running away from the camera.
    float inner = cascade == 0 ? uShadowNearPlane : uCascadeSplits[cascade - 1];
    float outer = uCascadeSplits[cascade];
    float band = (outer - inner) * uShadowBlendBand;

    if (cascade + 1 < uCascadeCount && band > 0.0 && depth > outer - band)
    {
        float blend = smoothstep(outer - band, outer, depth);
        float next = CascadeVisibility(cascade + 1, offsetPos, normal, ndotl);

        visibility = mix(visibility, next, blend);
    }

    // Strength interpolates toward 1 rather than toward 0, so 0 means "no shadow" and 1 means "black".
    return mix(1.0, visibility, uShadowStrength);
}


const float PI = 3.14159265359;

vec3 FresnelSchlick(float cosTheta, vec3 f0)
{
    return f0 + (1.0 - f0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

float DistributionGGX(vec3 n, vec3 h, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float nDotH = max(dot(n, h), 0.0);
    float nDotH2 = nDotH * nDotH;
    float denominator = nDotH2 * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denominator * denominator, 0.000001);
}

float GeometrySchlickGGX(float nDotV, float roughness)
{
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return nDotV / max(nDotV * (1.0 - k) + k, 0.000001);
}

float GeometrySmith(vec3 n, vec3 v, vec3 l, float roughness)
{
    return GeometrySchlickGGX(max(dot(n, v), 0.0), roughness)
         * GeometrySchlickGGX(max(dot(n, l), 0.0), roughness);
}

vec3 PbrLight(vec3 lightColor, float intensity, vec3 n, vec3 v, vec3 l,
              vec3 albedo, float metallic, float roughness)
{
    vec3 h = normalize(v + l);
    float nDotL = max(dot(n, l), 0.0);
    float nDotV = max(dot(n, v), 0.0);
    vec3 f0 = mix(vec3(0.04), albedo, metallic);
    vec3 f = FresnelSchlick(max(dot(h, v), 0.0), f0);
    float d = DistributionGGX(n, h, roughness);
    float g = GeometrySmith(n, v, l, roughness);
    vec3 specular = (d * g * f) / max(4.0 * nDotV * nDotL, 0.001);
    vec3 diffuseWeight = (vec3(1.0) - f) * (1.0 - metallic);
    vec3 radiance = lightColor * intensity;
    return (diffuseWeight * albedo / PI + specular) * radiance * nDotL;
}

vec2 SelectMaterialUv(int coordinateSet)
{
    return coordinateSet == 1 ? fsin_RawTexCoord1 : fsin_RawTexCoord;
}

vec2 TransformMaterialUv(vec2 uv, vec2 tiling, vec2 offset, float rotation)
{
    vec2 scaled = uv * tiling;
    float c = cos(rotation);
    float s = sin(rotation);
    return vec2(c * scaled.x + s * scaled.y, -s * scaled.x + c * scaled.y) + offset;
}

vec3 SurfaceNormal(vec3 geometricNormal, vec2 uv)
{
    vec3 normal = normalize(geometricNormal);
    if (uHasNormalMap == 0)
        return normal;

    // Derivative-built tangent frame: imported glTF meshes need not carry tangents, but their UVs and positions
    // provide a frame for normal mapping without changing the shared vertex format. A degenerate UV island has no
    // tangent basis, so preserve its geometric normal instead of normalizing a zero vector into NaNs.
    vec3 dp1 = dFdx(FragPos);
    vec3 dp2 = dFdy(FragPos);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    float determinant = duv1.x * duv2.y - duv1.y * duv2.x;
    if (abs(determinant) < 1e-8)
        return normal;

    vec3 tangent = (dp1 * duv2.y - dp2 * duv1.y) / determinant;
    tangent -= normal * dot(normal, tangent);
    float tangentLengthSquared = dot(tangent, tangent);
    if (tangentLengthSquared < 1e-12)
        return normal;
    tangent *= inversesqrt(tangentLengthSquared);

    // The determinant's sign preserves the green channel's orientation on mirrored UV islands.
    float handedness = determinant < 0.0 ? -1.0 : 1.0;
    vec3 bitangent = normalize(cross(normal, tangent)) * handedness;
    vec3 mapNormal = texture(uMaterial.normalMap, uv).xyz * 2.0 - 1.0;
    mapNormal.xy *= uNormalScale;
    return normalize(mat3(tangent, bitangent, normal) * mapNormal);
}

vec3 MaterialEmission()
{
    vec2 emissiveUv = TransformMaterialUv(SelectMaterialUv(uEmissiveCoordinate), uEmissiveTiling, uEmissiveOffset, uEmissiveRotation);
    vec3 emissiveSample = uHasEmissiveMap != 0
        ? texture(uMaterial.emissiveMap, emissiveUv).rgb
        : vec3(1.0);
    return uEmissive * emissiveSample * uEmissiveStrength;
}

Surface MaterialSurface(vec4 base)
{
    Surface s;
    s.position = FragPos;
    s.uv = fsin_RawTexCoord;
    s.uv2 = fsin_RawTexCoord1;
    s.tiledUv = fsin_TexCoord;
    s.color = fsin_Color;
    s.albedo = base.rgb;
    s.alpha = base.a;
    s.emission = MaterialEmission();

    s.metallic = clamp(uMetallicFactor, 0.0, 1.0);
    s.roughness = clamp(uRoughnessFactor, 0.04, 1.0);
    if (uHasMetallicRoughnessMap != 0)
    {
        vec2 metallicRoughnessUv = TransformMaterialUv(SelectMaterialUv(uMetallicRoughnessCoordinate), uMetallicRoughnessTiling, uMetallicRoughnessOffset, uMetallicRoughnessRotation);
        vec4 mr = texture(uMaterial.metallicRoughness, metallicRoughnessUv);
        s.roughness = clamp(s.roughness * mr.g, 0.04, 1.0);
        s.metallic = clamp(s.metallic * mr.b, 0.0, 1.0);
    }

    vec3 geometricNormal = normalize(Normal);
    if (uDoubleSided != 0 && !gl_FrontFacing)
        geometricNormal = -geometricNormal;
    vec2 normalUv = TransformMaterialUv(SelectMaterialUv(uNormalCoordinate), uNormalTiling, uNormalOffset, uNormalRotation);
    s.normal = SurfaceNormal(geometricNormal, normalUv);

    vec2 occlusionUv = TransformMaterialUv(SelectMaterialUv(uOcclusionCoordinate), uOcclusionTiling, uOcclusionOffset, uOcclusionRotation);
    float aoSample = uHasOcclusionMap != 0
        ? texture(uMaterial.occlusionMap, occlusionUv).r
        : 1.0;
    s.occlusion = mix(1.0, aoSample, clamp(uOcclusionStrength, 0.0, 1.0));
    return s;
}

void main()
{
    vec4 texel = texture(uMaterial.texture_diffuse, fsin_TexCoord);
    vec4 base = texel * fsin_Color * uBaseColorFactor;

    // The surface as the material describes it. A custom surface() has the last word on every part of it, before the
    // cutout, the lightmap and the lights see it.
    Surface s = MaterialSurface(base);
#ifdef OVERCORE_SURFACE
    surface(s);
    base = vec4(s.albedo, s.alpha);
#endif

    if ((uAlphaMode == 1 || (uAlphaMode == 0 && uAlphaCutoff > 0.0)) && base.a < uAlphaCutoff)
        discard;

#ifdef OVERCORE_UNLIT
    // Unlit: the surface's colour and emission as they are, fogged. No lights, shadows, sky or lightmap.
    FragColor = vec4(ApplyFog(base.rgb + s.emission), base.a);
    return;
#endif

    // Baked-only replaces realtime diffuse/direct lighting. Mixed mode adds the baked result and retains realtime
    // specular IBL plus lights explicitly marked realtime-only.
    bool mixedLightmap = uHasLightmap == 2;
    vec3 bakedContribution = vec3(0.0);
    if (uHasLightmap != 0)
    {
        vec3 bakedDiffuse = texture(uLightmap, fsin_RawTexCoord1).rgb;
        bakedDiffuse *= clamp(s.occlusion, 0.0, 1.0);
        if (!mixedLightmap)
        {
            vec3 bakedEmission = s.emission;
            FragColor = vec4(ApplyFog(base.rgb * bakedDiffuse + bakedEmission), base.a);
            return;
        }
        bakedContribution = base.rgb * bakedDiffuse;
    }

    float metallic = clamp(s.metallic, 0.0, 1.0);
    float roughness = clamp(s.roughness, 0.04, 1.0);
    vec3 albedo = base.rgb;
    vec3 norm = normalize(s.normal);
    vec3 viewDir = normalize(uViewPos - FragPos);
    float shadow = ShadowFactor(FragPos, norm);
    float ao = clamp(s.occlusion, 0.0, 1.0);

    // Diffuse irradiance and GGX specular prefilter maps are convolved once when the skybox is loaded. The BRDF LUT
    // supplies the view/roughness integration term for the specular split sum.
    vec3 result = vec3(0.0);
    vec3 f0 = mix(vec3(0.04), albedo, metallic);
    if (uHasEnvironment != 0)
    {
        vec3 environmentFresnel = FresnelSchlick(max(dot(norm, viewDir), 0.0), f0);
        vec3 diffuseWeight = (vec3(1.0) - environmentFresnel) * (1.0 - metallic);
        float primaryRaw = 0.0;
        float secondaryRaw = 0.0;
        if (uLocalProbeWeight > 0.5)
        {
            vec3 outsideDistance = max(max(uProbeBoxMin.xyz - FragPos, FragPos - uProbeBoxMax.xyz), vec3(0.0));
            float distanceOutside = length(outsideDistance);
            primaryRaw = uProbeBoxMax.w > 1e-5
                ? clamp(1.0 - distanceOutside / uProbeBoxMax.w, 0.0, 1.0)
                : distanceOutside <= 1e-5 ? 1.0 : 0.0;
        }
        if (uSecondaryProbeWeight > 0.5)
        {
            vec3 outsideDistance = max(max(uSecondaryProbeBoxMin.xyz - FragPos,
                FragPos - uSecondaryProbeBoxMax.xyz), vec3(0.0));
            float distanceOutside = length(outsideDistance);
            secondaryRaw = uSecondaryProbeBoxMax.w > 1e-5
                ? clamp(1.0 - distanceOutside / uSecondaryProbeBoxMax.w, 0.0, 1.0)
                : distanceOutside <= 1e-5 ? 1.0 : 0.0;
        }
        float rawTotal = primaryRaw + secondaryRaw;
        float localTotal = uProbeBoxMin.w > 0.5 ? min(rawTotal, 1.0) : (rawTotal > 1e-5 ? 1.0 : 0.0);
        float primaryWeight = rawTotal > 1e-5 ? localTotal * primaryRaw / rawTotal : 0.0;
        float secondaryWeight = rawTotal > 1e-5 ? localTotal * secondaryRaw / rawTotal : 0.0;
        float globalWeight = uProbeBoxMin.w > 0.5 ? 1.0 - localTotal : 0.0;
#ifdef OVERCORE_SINGLE_PROBE
        // A custom shader's textures on a driver that stops at 16 samplers: one probe pair stands for all three. It is
        // the primary slot, which holds the sky where no local probe covers the fragment, so a fragment outside a
        // local probe's box keeps that probe's reflections instead of fading into the global ones.
        float probeWeight = globalWeight + primaryWeight + secondaryWeight;
        vec3 irradiance = texture(uIrradianceMap, norm).rgb * probeWeight;
#else
        vec3 irradiance = texture(uGlobalIrradianceMap, norm).rgb * globalWeight
                        + texture(uIrradianceMap, norm).rgb * primaryWeight
                        + texture(uSecondaryIrradianceMap, norm).rgb * secondaryWeight;
#endif
        vec3 reflection = reflect(-viewDir, norm);
        vec3 primaryReflection = reflection;
        vec3 secondaryReflection = reflection;
        bool insidePrimary = all(greaterThanEqual(FragPos, uProbeBoxMin.xyz)) &&
                             all(lessThanEqual(FragPos, uProbeBoxMax.xyz));
        bool insideSecondary = all(greaterThanEqual(FragPos, uSecondaryProbeBoxMin.xyz)) &&
                               all(lessThanEqual(FragPos, uSecondaryProbeBoxMax.xyz));
        if (primaryWeight > 0.0 && insidePrimary)
        {
            float safeX = abs(reflection.x) < 1e-5 ? (reflection.x < 0.0 ? -1e-5 : 1e-5) : reflection.x;
            float safeY = abs(reflection.y) < 1e-5 ? (reflection.y < 0.0 ? -1e-5 : 1e-5) : reflection.y;
            float safeZ = abs(reflection.z) < 1e-5 ? (reflection.z < 0.0 ? -1e-5 : 1e-5) : reflection.z;
            vec3 safeReflection = vec3(safeX, safeY, safeZ);
            vec3 boundary = vec3(reflection.x >= 0.0 ? uProbeBoxMax.x : uProbeBoxMin.x,
                                 reflection.y >= 0.0 ? uProbeBoxMax.y : uProbeBoxMin.y,
                                 reflection.z >= 0.0 ? uProbeBoxMax.z : uProbeBoxMin.z);
            vec3 hitDistance = (boundary - FragPos) / safeReflection;
            float boxDistance = min(hitDistance.x, min(hitDistance.y, hitDistance.z));
            if (boxDistance > 0.0)
                primaryReflection = normalize(FragPos + reflection * boxDistance - uProbeCenter);
        }
        if (secondaryWeight > 0.0 && insideSecondary)
        {
            float safeX = abs(reflection.x) < 1e-5 ? (reflection.x < 0.0 ? -1e-5 : 1e-5) : reflection.x;
            float safeY = abs(reflection.y) < 1e-5 ? (reflection.y < 0.0 ? -1e-5 : 1e-5) : reflection.y;
            float safeZ = abs(reflection.z) < 1e-5 ? (reflection.z < 0.0 ? -1e-5 : 1e-5) : reflection.z;
            vec3 safeReflection = vec3(safeX, safeY, safeZ);
            vec3 boundary = vec3(reflection.x >= 0.0 ? uSecondaryProbeBoxMax.x : uSecondaryProbeBoxMin.x,
                                 reflection.y >= 0.0 ? uSecondaryProbeBoxMax.y : uSecondaryProbeBoxMin.y,
                                 reflection.z >= 0.0 ? uSecondaryProbeBoxMax.z : uSecondaryProbeBoxMin.z);
            vec3 hitDistance = (boundary - FragPos) / safeReflection;
            float boxDistance = min(hitDistance.x, min(hitDistance.y, hitDistance.z));
            if (boxDistance > 0.0)
                secondaryReflection = normalize(FragPos + reflection * boxDistance - uSecondaryProbeCenter);
        }
#ifdef OVERCORE_SINGLE_PROBE
        vec3 prefiltered = textureLod(uPrefilteredEnvironment, primaryReflection,
                                      roughness * uPrefilteredMaxLod).rgb * probeWeight;
#else
        vec3 prefiltered = textureLod(uGlobalPrefilteredEnvironment, reflection,
                                      roughness * uGlobalPrefilteredMaxLod).rgb * globalWeight
                         + textureLod(uPrefilteredEnvironment, primaryReflection,
                                      roughness * uPrefilteredMaxLod).rgb * primaryWeight
                         + textureLod(uSecondaryPrefilteredEnvironment, secondaryReflection,
                                      roughness * uSecondaryPrefilteredMaxLod).rgb * secondaryWeight;
#endif
        vec2 brdf = texture(uBrdfLut, vec2(max(dot(norm, viewDir), 0.0), roughness)).rg;
        vec3 specularIbl = prefiltered * (f0 * brdf.x + brdf.y);
        if (!mixedLightmap)
            result += diffuseWeight * irradiance * albedo * ao;
        result += specularIbl * ao;
    }

    if (uHasDirLight)
    {
        // The probe field replaces the flat ambient term rather than adding to it: it was baked against this same
        // scene ambient, so the two agree where geometry gives the probe nothing to say. With no coverage the
        // expression is the original one, evaluated in the original order.
        if (uHasEnvironment == 0 && !mixedLightmap)
            result += (uProbeLighting != 0
                       ? ProbeIrradiance(norm)
                       : uDirLight.ambientStrength * uDirLight.color * uDirLight.intensity)
                    * albedo * (1.0 - metallic) * ao;
        if (!mixedLightmap || uDirectionalBaked == 0)
        {
            vec3 l = normalize(uDirLight.direction);
            result += PbrLight(uDirLight.color, uDirLight.intensity, norm, viewDir, l,
                               albedo, metallic, roughness) * shadow;
        }
    }

#ifdef OVERCORE_TILED_LIGHTS
    // Forward+ tiled locals: this fragment's tile names the table slots it evaluates, replacing the fixed
    // per-type uniform arrays (and their 4+4 cap). Table rows per light are
    // [position+range, color+intensity, spotDirection+cosOuter, (cosInner, shadowSlot, type, spare)];
    // a negative intensity is the bake-contribution flag this program has always read. Assignment is a
    // superset test (range sphere against tile slice), so shading stays exact per fragment.
    if (uTiledLights.x > 0.5)
    {
        ivec2 tileCoord = ivec2(int(gl_FragCoord.x) / 16, int(gl_FragCoord.y) / 16);
        tileCoord.x = min(tileCoord.x, int(uTiledLights.x) - 1);
        tileCoord.y = min(tileCoord.y, int(uTiledLights.y) - 1);
        // CPU tile row 0 is the top of the screen; gl_FragCoord counts up from the bottom.
        int tileIndex = (int(uTiledLights.y) - 1 - tileCoord.y) * int(uTiledLights.x) + tileCoord.x;
        vec4 tileEntry = TiledTexel(int(uTiledLights.z) + tileIndex);
        int listStart = int(uTiledLights.z) + int(uTiledLights.x) * int(uTiledLights.y);
        int tileOffset = int(tileEntry.x + 0.5);
        int tileCount = int(tileEntry.y + 0.5);

        for (int k = 0; k < tileCount; k++)
        {
            int slot = int(TiledTexel(listStart + tileOffset + k).x + 0.5);
            vec4 positionRange = TiledTexel(slot * 4);
            vec4 colorIntensity = TiledTexel(slot * 4 + 1);
            if (mixedLightmap && colorIntensity.w < 0.0)
                continue;
            vec4 lanes = TiledTexel(slot * 4 + 3);

            vec3 delta = positionRange.xyz - FragPos;
            float distanceToLight = length(delta);
            vec3 l = normalize(delta);
            float falloff = pow(clamp(1.0 - distanceToLight / max(positionRange.w, 0.001), 0.0, 1.0), 2.0);
            float intensity = abs(colorIntensity.w) * falloff;

            if (lanes.z > 0.5)
            {
                vec4 directionCos = TiledTexel(slot * 4 + 2);
                float theta = dot(l, normalize(-directionCos.xyz));
                float cone = clamp((theta - directionCos.w)
                                 / max(lanes.x - directionCos.w, 0.0001), 0.0, 1.0);
                intensity *= cone;
            }

            float localShadow = lanes.y > -0.5
                ? LocalShadowFactor(int(lanes.z + 0.5), int(lanes.y + 0.5), FragPos, norm, positionRange.xyz, positionRange.w,
                                    max(dot(norm, l), 0.0))
                : 1.0;
            result += PbrLight(colorIntensity.rgb, intensity, norm, viewDir,
                               l, albedo, metallic, roughness) * localShadow;
        }
    }
#endif

#ifdef OVERCORE_TILED_LIGHTS
    bool noTiledLocals = uTiledLights.z < 0.5;
#else
    bool noTiledLocals = true;
#endif
    if (uHasEnvironment == 0 && !uHasDirLight && noTiledLocals)
        result = mixedLightmap ? vec3(0.0) : albedo;

    result += s.emission;
    result += bakedContribution;
    // The debug channels replace the final colour rather than tinting it: a lighting bug is found by looking at the
    // input that is wrong, so each view is that input undiluted, and fog is skipped so that the view is of the
    // surface rather than of the distance. The numbers are DebugView's (§ RenderDiagnostics), and 9 is the wireframe
    // view, which the renderer draws by switching the polygon mode — the shading here is left alone for it.
    if (uDebugView != 0)
    {
        if (uDebugView == 1) result = albedo;
        else if (uDebugView == 2) result = norm * 0.5 + 0.5;
        else if (uDebugView == 3) result = vec3(roughness);
        else if (uDebugView == 4) result = vec3(metallic);
        else if (uDebugView == 5) result = vec3(ao);
        else if (uDebugView == 6) result = vec3(shadow);
        else if (uDebugView == 7) result = s.emission;
        else if (uDebugView == 8) result = uProbeLighting != 0 ? ProbeIrradiance(norm) : vec3(0.0);
    }

    FragColor = vec4(uDebugView != 0 ? result : ApplyFog(result), base.a);
}
