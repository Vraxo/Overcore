#version 410 core
in vec3 TexCoords;
out vec4 FragColor;

uniform samplerCube skybox;
uniform int uHasSkybox;
uniform vec3 uSkyZenith;
uniform vec3 uSkyHorizon;
uniform vec3 uSkyGround;

// Procedural sky (ProceduralSky): the analytic gradient, sun and cloud deck of Lootopia's sky.ts.
uniform int uProcedural;
uniform vec3 uSkyUpper;
uniform vec3 uSkyMiddle;
uniform vec3 uSunDir;
uniform vec3 uSunTint;
uniform vec3 uGroundBounce;
uniform float uCloudCoverage;
uniform float uTime;
uniform int uHasClouds;
uniform sampler2D uClouds;
uniform vec3 uCameraPos;

// Storm murk over the dome (SceneStorm), same uniforms the lit stages carry.
uniform vec4 uStorm;
uniform vec3 uStormColor;
uniform vec2 uStormCenter;

float wHash(vec2 p)
{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float wNoise(vec2 p)
{
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(wHash(i), wHash(i + vec2(1.0, 0.0)), f.x),
               mix(wHash(i + vec2(0.0, 1.0)), wHash(i + vec2(1.0, 1.0)), f.x), f.y);
}

float wFbm(vec2 p)
{
    return wNoise(p) * 0.55 + wNoise(p * 2.13 + 17.1) * 0.29 + wNoise(p * 4.31 - 9.7) * 0.16;
}

float stormPathSky(vec2 from, vec3 ray, float radius)
{
    float a = max(dot(ray.xz, ray.xz), 1e-4);
    float b = dot(from, ray.xz);
    float d = b * b - a * (dot(from, from) - radius * radius);
    float inside = 0.0;
    if (d > 0.0)
    {
        float q = sqrt(d);
        inside = max(0.0, min(1.0, (q - b) / a) - max(0.0, (-b - q) / a));
    }
    return length(ray) * (1.0 - inside);
}

// A scene without a skybox still needs a horizon. The colours arrive as uniforms, so the look is tuned beside the
// code that draws it rather than inside a shader string.
vec3 gradient(vec3 direction)
{
    float height = direction.y;

    // The bands are stretched unevenly: the sky reads as a gradient instead of a stripe, and the ground is darker
    // than the horizon so the grid drawn on top of it stays the brightest thing at eye level.
    if (height >= 0.0)
    {
        return mix(uSkyHorizon, uSkyZenith, smoothstep(0.0, 0.55, height));
    }

    return mix(uSkyHorizon, uSkyGround, smoothstep(0.0, 0.30, -height));
}

vec3 proceduralSky(vec3 dir)
{
    float h = max(dir.y, 0.0);
    float sunAmt = max(dot(dir, uSunDir), 0.0);

    // Saturated Chapter-4 blue overhead easing into a pale, slightly warm horizon.
    vec3 sky = mix(uSkyHorizon, uSkyMiddle, smoothstep(0.0, 0.17, h));
    sky = mix(sky, uSkyUpper, smoothstep(0.10, 0.42, h));
    sky = mix(sky, uSkyZenith, smoothstep(0.36, 0.95, h));
    float glow = exp(-h * 5.5);
    sky += uSunTint * (pow(sunAmt, 6.0) * 0.10 * (0.35 + glow) + pow(sunAmt, 60.0) * 0.32);
    float disc = smoothstep(0.99925, 0.99965, sunAmt);

    if (dir.y > -0.02)
    {
        float low = smoothstep(0.0, 0.10, dir.y);
        if (uHasClouds != 0)
        {
            float el = asin(clamp(dir.y, -1.0, 1.0));
            float v = 1.0 - pow(clamp((el + 0.03) / 1.6007963, 0.0, 1.0), 1.0 / 1.45);
            float az = fract(atan(dir.z, dir.x) / 6.2831853);
            // The panorama supplies the volumes; live noise frays their edges at screen resolution.
            vec2 q = dir.xz / (dir.y + 0.16) + uTime * 0.0004;
            float detail = wFbm(q * 7.0) - 0.5, fine = wFbm(q * 23.0 + 5.0) - 0.5;
            float billow = detail * 0.72 + fine * 0.42;
            // v runs 0 at the zenith; the panorama uploads flipped (row zero at v=0 is the image bottom),
            // so the fetch uses 1.0 - v against the PNG whose first row is the zenith.
            vec2 cuv = vec2(az + uTime * 0.00004, 1.0 - v) + vec2(billow, -billow) * vec2(0.0032, 0.0075);
            vec4 c = textureLod(uClouds, cuv, 0.0);
            float rim = c.a * (1.0 - c.a) * 4.0;
            c.a = smoothstep(0.10, 0.90, c.a + billow * rim * 0.85) * clamp(uCloudCoverage * 1.55, 0.0, 1.4);
            c.r = clamp(c.r * (1.0 + billow * 0.55), 0.0, 1.0);
            float cirrus = textureLod(uClouds, vec2(az - uTime * 0.00009, 1.0 - v), 0.0).b;

            vec3 cirrusCol = mix(vec3(0.72, 0.80, 0.92), vec3(1.0, 0.94, 0.84), pow(sunAmt, 3.0));
            sky = mix(sky, cirrusCol, cirrus * 0.42 * low);

            // Baked sun transmittance and sky visibility, relit with the current palette.
            vec3 lit = vec3(1.22, 1.10, 0.92) * (0.10 + c.r * 1.25);
            vec3 amb = mix(vec3(0.150, 0.215, 0.345), vec3(0.36, 0.50, 0.74), c.g);
            vec3 cloud = lit * 0.92 + amb * 0.62;
            cloud += vec3(1.3, 1.05, 0.70) * pow(sunAmt, 9.0) * (1.0 - c.a * 0.72) * 0.75;
            cloud = mix(mix(uSkyHorizon, vec3(1.0), 0.32), cloud, mix(0.25, 1.0, smoothstep(0.015, 0.24, dir.y)));
            sky = mix(sky, cloud, c.a * mix(0.55, 1.0, low));
            disc *= 1.0 - c.a;
        }
        else
        {
            // No panorama bound: the same deck sculpted from fbm (the CPU capture's clouds).
            vec2 q = dir.xz / (dir.y + 0.16) + uTime * 0.0004;
            float detail = wFbm(q * 7.0) - 0.5, fine = wFbm(q * 23.0 + 5.0) - 0.5;
            float billow = detail * 0.72 + fine * 0.42;
            float density = wFbm(q * 1.9 + vec2(billow * 2.2, -billow * 2.2));
            float thr = 1.02 - uCloudCoverage * 0.62;
            float ca = smoothstep(thr, thr + 0.34, density + billow * 0.18) * smoothstep(-0.02, 0.06, dir.y);

            float cirrus = smoothstep(0.55, 0.82, wFbm(q * 0.9 + vec2(31.0, 7.0))) * 0.42 * low;
            vec3 cirrusCol = mix(vec3(0.72, 0.80, 0.92), vec3(1.0, 0.94, 0.84), pow(sunAmt, 3.0));
            sky = mix(sky, cirrusCol, cirrus);

            vec3 lit = vec3(1.22, 1.10, 0.92) * (0.10 + density * 1.25);
            vec3 cloud = lit * 0.92 + vec3(0.150, 0.215, 0.345) * 0.62;
            cloud += vec3(1.3, 1.05, 0.70) * pow(sunAmt, 9.0) * (1.0 - ca) * 0.75;
            sky = mix(sky, cloud, ca * mix(0.55, 1.0, low));
            disc *= 1.0 - ca;
        }
    }
    sky += vec3(1.0, 0.93, 0.78) * disc * 9.0;

    // Ground bounce for the environment capture; hidden behind terrain in the main view.
    vec3 ground = mix(uSkyHorizon * 0.72, uGroundBounce, smoothstep(0.0, 0.22, -dir.y));
    sky = dir.y < 0.0 ? ground : sky;

    // The storm fills the air outside the eye up to a ragged ceiling.
    if (uStorm.x > 0.0)
    {
        vec2 q = dir.xz / (max(dir.y, 0.0) + 0.22);
        float churn = wFbm(q * 1.7 + vec2(uStorm.w * 0.05, uStorm.w * 0.03)) - 0.5;
        float ceiling = 78.0 + churn * 40.0 - uCameraPos.y;
        vec3 ray = dir * min(520.0, ceiling / max(dir.y, 0.02));
        float murk = uStorm.z * (1.0 - exp(-stormPathSky(uCameraPos.xz - uStormCenter, ray, uStorm.x) * uStorm.y));
        sky = mix(sky, uStormColor * (1.0 + churn * 1.5), murk);
    }

    return sky;
}

void main()
{
    vec3 dir = normalize(TexCoords);

    if (uProcedural != 0)
    {
        FragColor = vec4(proceduralSky(dir), 1.0);
        return;
    }

    if (uHasSkybox != 0)
    {
        FragColor = texture(skybox, TexCoords);
        return;
    }

    FragColor = vec4(gradient(dir), 1.0);
}
