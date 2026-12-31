// The scenic road: cambered asphalt ribbon graded into the terrain, after Lootopia's
// roads.ts. UV0 carries the ribbon frame (x = signed metres from the centreline, y = metres
// along it); the asphalt maps are sampled by world position, as the ribbon's UVs were in the
// browser build. The crumbled edge discards through the material's Mask alpha mode.

#pragma linear roadNormal
#pragma linear roadOrm

uniform sampler2D roadAlbedo;
uniform sampler2D roadNormal;
uniform sampler2D roadOrm;

float roadHash(vec2 p)
{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float roadNoise(vec2 p)
{
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(roadHash(i), roadHash(i + vec2(1.0, 0.0)), f.x),
               mix(roadHash(i + vec2(0.0, 1.0)), roadHash(i + vec2(1.0, 1.0)), f.x), f.y);
}

float roadFbm(vec2 p)
{
    return roadNoise(p) * 0.55 + roadNoise(p * 2.13 + 17.1) * 0.29 + roadNoise(p * 4.31 - 9.7) * 0.16;
}

void surface(inout Surface s)
{
    vec2 road = s.uv;            // x: metres from centreline, y: metres along the loop
    vec2 pos = s.position.xz;
    float lat = abs(road.x);
    float rn = roadFbm(pos * 1.15);
    float rf = roadNoise(pos * 6.5);

    vec2 tuv = pos * 0.3;
    vec4 albedo = texture(roadAlbedo, tuv);
    vec4 orm = texture(roadOrm, tuv);
    vec4 nrm = texture(roadNormal, tuv);
    float grit = orm.b;          // aggregate height, where the browser build read albedo alpha

    // Crumbled carriageway edge biting into the gravel shoulder.
    float edge = 2.62 + (rn - 0.5) * 0.62 + (rf - 0.5) * 0.20;
    s.alpha = lat <= edge ? 1.0 : 0.0;

    float lane = exp(-pow((abs(lat - 1.28) - 0.70) / 0.30, 2.0));
    float broad = roadFbm(pos * 0.16 + 5.0);
    vec3 color = albedo.rgb * (0.84 + 0.34 * broad) * (1.0 - lane * 0.13);

    // Tar repairs: darker, smoother rectangles set across the lanes.
    vec2 cell = vec2(floor(road.y / 9.0), step(0.0, road.x));
    float has = step(0.62, roadHash(cell + 3.0));
    vec2 pq = vec2(fract(road.y / 9.0) - 0.5, lat / 2.6 - 0.5) / vec2(0.10 + 0.12 * roadHash(cell + 9.0), 0.34);
    float tar = has * (1.0 - smoothstep(0.88, 0.97, max(abs(pq.x), abs(pq.y)) + (rf - 0.5) * 0.05));
    color = mix(color, vec3(0.052, 0.052, 0.055) * (0.7 + grit * 0.7), tar * 0.85);

    // Paint worn away on the aggregate's high points.
    float keep = smoothstep(0.30, 0.52, rn * 0.62 + grit * 0.42 - lane * 0.06) * (1.0 - tar);
    float dash = step(fract(road.y / 5.6), 0.52);
    float mid = (1.0 - smoothstep(0.058, 0.075, abs(road.x + (rf - 0.5) * 0.012))) * dash;
    float side = 1.0 - smoothstep(0.050, 0.066, abs(lat - 2.20 + (rf - 0.5) * 0.012));
    color = mix(color, vec3(0.70, 0.40, 0.055), mid * keep * 0.92);
    color = mix(color, vec3(0.60, 0.58, 0.52), side * keep * 0.80);

    // Soil and dust carried in from the verge.
    float dust = smoothstep(1.75, 2.75, lat + (rn - 0.5) * 1.25) * (0.45 + 0.55 * (1.0 - smoothstep(0.25, 0.75, grit)));
    color = mix(color, vec3(0.245, 0.165, 0.098) * (0.75 + 0.5 * rf), dust * 0.72);

    float rough = mix(mix(orm.g, orm.g * 0.78, tar), 1.08, dust) * (1.0 - lane * 0.08) * mix(1.0, 0.80, (mid + side) * keep);

    s.albedo = color;
    vec2 d = vec2(nrm.r * 2.0 - 1.0, nrm.g * 2.0 - 1.0) * 0.9;
    s.normal = normalize(s.normal + vec3(d.x, 0.0, d.y));
    s.roughness = clamp(rough, 0.05, 1.0);
    s.occlusion = orm.r;
    s.metallic = 0.0;
}
