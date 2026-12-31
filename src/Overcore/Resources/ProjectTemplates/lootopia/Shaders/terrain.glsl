// The island's ground: seven height-blended PBR layers (grass, forest litter, dirt, gravel,
// rock, sand, snow) driven by the baked control map, after Lootopia's terrainMaterial.ts.
// A material may carry only four textures, so the seven layers live in three atlases —
// albedo, normal and ORM (R occlusion, G roughness, B height) — in a 3x3 grid of 256px tiles
// with 16px of edge-replicated padding between them. The control map (dirt, gravel, litter,
// snow masks over the central 240 m) is baked from LootopiaIsland's fields.
//
// Normal-space note: the engine flips images on load, so the fetched green channel already
// carries dh/dz for a world-space UV whose v grows with +z; no inversion is applied here.

#pragma linear terrainNormal
#pragma linear terrainOrm
#pragma linear terrainControl

uniform sampler2D terrainAlbedo;
uniform sampler2D terrainNormal;
uniform sampler2D terrainOrm;
uniform sampler2D terrainControl;

// --- noise --------------------------------------------------------------------
// wHash/wNoise/wFbm from Lootopia's materials.ts (renamed to avoid engine stage names).

float islHash(vec2 p)
{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float islNoise(vec2 p)
{
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(islHash(i), islHash(i + vec2(1.0, 0.0)), f.x),
               mix(islHash(i + vec2(0.0, 1.0)), islHash(i + vec2(1.0, 1.0)), f.x), f.y);
}

float islFbm(vec2 p)
{
    return islNoise(p) * 0.55 + islNoise(p * 2.13 + 17.1) * 0.29 + islNoise(p * 4.31 - 9.7) * 0.16;
}

float islSstep(float a, float b, float x)
{
    float t = clamp((x - a) / (b - a), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

// Meadow colour drift shared by the turf layer and the grass blades growing out of it.
vec3 islMeadowTint(vec2 p)
{
    float a = islFbm(p * 0.034 + 4.1);
    float b = islFbm(p * 0.11 - 7.3);
    vec3 cool = vec3(0.78, 0.93, 0.92);
    vec3 warm = vec3(1.20, 1.10, 0.76);
    vec3 dry  = vec3(1.62, 1.18, 0.80);
    vec3 t = mix(cool, warm, smoothstep(0.34, 0.68, a));
    t = mix(t, dry, smoothstep(0.62, 0.82, b) * 0.42);
    return t * (0.86 + 0.28 * b);
}

// --- atlas fetch ---------------------------------------------------------------

const float ISL_CELL = 288.0;
const float ISL_TILE = 256.0;
const float ISL_PAD = 16.0;
const float ISL_ATLAS = 864.0;

vec4 islFetch(sampler2D tex, float id, vec2 uv)
{
    vec2 origin = vec2(mod(id, 3.0) * ISL_CELL, floor(id / 3.0) * ISL_CELL);
    vec2 tile = vec2(fract(uv.x), fract(uv.y)) * ISL_TILE + ISL_PAD;
    vec2 at = (origin + tile) / ISL_ATLAS;
    float k = ISL_TILE / ISL_ATLAS;
    // Derivatives exist only in the fragment stage; the shared helpers compile into the vertex
    // stage too (nothing calls them there), where constant gradients keep textureGrad legal.
#ifdef OVERCORE_FRAGMENT_STAGE
    vec2 dx = vec2(dFdx(uv.x), dFdx(uv.y)) * k;
    vec2 dy = vec2(dFdy(uv.x), dFdy(uv.y)) * k;
#else
    vec2 dx = vec2(k, 0.0);
    vec2 dy = vec2(0.0, k);
#endif
    return textureGrad(tex, at, dx, dy);
}

vec4 islAccum;
vec2 islNrmAcc;
vec2 islPbrAcc;

// Two offset fetches picked by low-frequency noise break the repeat without softening it;
// height-aware weights let gravel poke through soil and litter settle in the turf.
void islAddLayer(float id, float weight, vec2 baseUv, float scale, float pick, vec3 tint)
{
    if (weight < 0.012)
    {
        return;
    }

    vec2 uv = baseUv * scale;
    float k = pick * 7.0;
    float f = fract(k), i = floor(k);
    vec2 oa = sin(vec2(3.1, 7.3) * i) * 0.5, ob = sin(vec2(3.1, 7.3) * (i + 1.0)) * 0.5;
    vec4 albA = islFetch(terrainAlbedo, id, uv + oa);
    vec4 albB = islFetch(terrainAlbedo, id, uv + ob);
    vec4 ormA = islFetch(terrainOrm, id, uv + oa);
    vec4 ormB = islFetch(terrainOrm, id, uv + ob);
    float w = smoothstep(0.25, 0.75, f + (ormB.b - ormA.b) * 0.35);
    vec2 o = w > 0.5 ? ob : oa;
    vec4 alb = mix(albA, albB, w);
    vec4 nrm = islFetch(terrainNormal, id, uv + o);
    vec4 orm = w > 0.5 ? ormB : ormA;

    float height = orm.b;
    vec2 nxy = vec2(nrm.r * 2.0 - 1.0, nrm.g * 2.0 - 1.0);
    float lw = weight * (0.12 + height * height * 1.6);
    lw = lw * lw * weight;
    islAccum += vec4(alb.rgb * tint, 1.0) * lw;
    islNrmAcc += nxy * lw;
    islPbrAcc += vec2(orm.g, orm.r) * lw;
}

void surface(inout Surface s)
{
    vec2 p = s.position.xz;
    vec3 N = normalize(s.normal);
    float viewDist = distance(s.position, uCameraPosition);

    vec2 cuv = clamp(p / 240.0 + 0.5, 0.0, 1.0);
    vec4 ctl = texture(terrainControl, cuv);
    float inside = step(max(abs(p.x), abs(p.y)), 119.0);
    ctl *= inside;

    float pick = islNoise(p * 0.19 + 3.7);
    float macro = islFbm(p * 0.045);
    float patchN = islFbm(p * 0.55 + 11.0);

    float slope = 1.0 - N.y;
    float rock = smoothstep(0.16, 0.34, slope + (patchN - 0.5) * 0.16);
    rock = max(rock, smoothstep(78.0, 118.0, s.position.y + macro * 34.0) * 0.8);
    float shore = 1.0 - smoothstep(-1.7, -0.7, s.position.y + (patchN - 0.5) * 1.1);
    float farWood = (1.0 - inside) * smoothstep(0.46, 0.62, islFbm(p * 0.021 + 9.0)) * 0.8;

    float dirt = ctl.r, gravel = ctl.g, litter = max(ctl.b, farWood), snow = ctl.a;
    float worn = smoothstep(0.72, 0.86, islFbm(p * 0.23 - 5.0)) * 0.42 * inside;
    dirt = max(dirt, worn);

    float left = 1.0;
    float wSnow = snow * left; left -= wSnow;
    float wSand = shore * left; left -= wSand;
    float wRock = rock * left; left -= wRock;
    float wGravel = gravel * left; left -= wGravel;
    float wDirt = dirt * left; left -= wDirt;
    float wLitter = litter * left; left -= wLitter;
    float wGrass = left;

    islAccum = vec4(0.0);
    islNrmAcc = vec2(0.0);
    islPbrAcc = vec2(0.0);

    vec3 soil = vec3(0.98, 1.04, 1.04) * (0.88 + 0.30 * macro);
    vec3 turf = islMeadowTint(p) * mix(0.82, 1.06, smoothstep(6.0, 46.0, viewDist));
    islAddLayer(0.0, wGrass, p, 0.30, pick, turf);
    islAddLayer(1.0, wLitter, p, 0.34, pick, vec3(0.92 + 0.2 * macro));
    islAddLayer(2.0, wDirt, p, 0.36, pick, soil * mix(vec3(1.0), vec3(0.86, 0.84, 0.82), litter));
    islAddLayer(3.0, wGravel, p, 0.92, pick, vec3(0.94 + 0.2 * macro));
    if (wRock > 0.012)
    {
        vec2 q = abs(N.x) > abs(N.z) ? vec2(s.position.z, -s.position.y) : vec2(s.position.x, -s.position.y);
        q = mix(q, p, smoothstep(0.62, 0.80, N.y));
        vec3 moss = mix(vec3(1.0), vec3(0.72, 0.86, 0.48), smoothstep(0.45, 0.65, patchN) * 0.5);
        islAddLayer(4.0, wRock, q, 0.17, pick, moss);
    }
    islAddLayer(5.0, wSand, p, 0.24, pick, vec3(1.0) - vec3(0.34, 0.32, 0.26) * islSstep(-1.6, -2.5, s.position.y));
    islAddLayer(6.0, wSnow, p, 0.22, pick, vec3(1.0));

    float inv = 1.0 / max(islAccum.a, 1e-5);
    vec3 alb = islAccum.rgb * inv;
    alb *= 0.90 + 0.22 * macro;
    vec2 d = islNrmAcc * inv * mix(1.15, 0.55, smoothstep(14.0, 70.0, viewDist));

    s.albedo = alb;
    s.normal = normalize(N + vec3(d.x, 0.0, d.y));
    s.roughness = clamp(islPbrAcc.x * inv, 0.3, 1.0);
    s.occlusion = islPbrAcc.y * inv;
    s.metallic = 0.0;
}
