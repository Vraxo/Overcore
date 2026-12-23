#version 330 core
// GTAO-lite (§4.5): hemisphere-sample screen-space AO over the resolved HDR, reading the §4.4 prepass
// depth + world normals. Twelve deterministic samples per pixel (golden-angle spiral with per-pixel
// jitter), range-checked against the centre pixel so distant geometry cannot occlude through walls.
// The full multi-slice horizon formulation is future work; this is the honest lite approximation.
out vec4 FragColor;
in vec2 TexCoords;
uniform sampler2D tColor;
uniform sampler2D tNormal;
uniform sampler2D tDepth;
uniform mat4 uProjection;
uniform mat4 uInvProjection;
uniform mat4 uView;
uniform float uIntensity;
uniform float uRadius; // world-space sample radius, metres
uniform float uBias;   // world-space depth bias against self-occlusion

float hash12(vec2 p)
{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

vec3 viewPositionAt(vec2 uv)
{
    float d = texture(tDepth, uv).r;
    vec4 clip = vec4(uv * 2.0 - 1.0, d * 2.0 - 1.0, 1.0);
    vec4 v = uInvProjection * clip;
    return v.xyz / max(v.w, 1e-6);
}

void main()
{
    vec3 color = texture(tColor, TexCoords).rgb;
    float centerDepth = texture(tDepth, TexCoords).r;
    vec3 worldNormal = texture(tNormal, TexCoords).rgb * 2.0 - 1.0;
    if (centerDepth >= 0.99999 || dot(worldNormal, worldNormal) < 0.01)
    {
        FragColor = vec4(color, 1.0);
        return;
    }

    vec3 viewPos = viewPositionAt(TexCoords);
    vec3 n = normalize((uView * vec4(normalize(worldNormal), 0.0)).xyz);

    vec3 tangent = normalize(cross(n, abs(n.z) < 0.99 ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0)));
    vec3 bitangent = cross(n, tangent);

    float jitter = hash12(TexCoords * vec2(1920.0, 1080.0));
    float occlusion = 0.0;
    const int SAMPLES = 12;
    for (int i = 0; i < SAMPLES; i++)
    {
        float fi = float(i);
        float angle = (fi + jitter) * 2.399963; // golden-angle increments
        float r = sqrt((fi + 0.5) / float(SAMPLES));
        float z = fract(fi * 0.7548776662 + jitter);
        vec3 dirTangent = vec3(cos(angle) * r, sin(angle) * r, 0.35 + 0.65 * z);
        vec3 sampleViewPos = viewPos + (tangent * dirTangent.x + bitangent * dirTangent.y + n * dirTangent.z)
            * uRadius * (0.3 + 0.7 * z);

        vec4 clip = uProjection * vec4(sampleViewPos, 1.0);
        if (clip.w <= 0.0)
        {
            continue;
        }

        vec2 suv = clip.xy / clip.w * 0.5 + 0.5;
        if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0)
        {
            continue;
        }

        vec3 sampledPos = viewPositionAt(suv);
        float rangeCheck = smoothstep(1.0, 0.0, distance(viewPos, sampledPos) / uRadius);
        // View space looks down -Z: a sampled surface nearer the camera than the sample point occludes it.
        occlusion += (sampledPos.z > sampleViewPos.z + uBias ? 1.0 : 0.0) * rangeCheck;
    }

    float ao = 1.0 - uIntensity * (occlusion / float(SAMPLES));
    FragColor = vec4(color * ao, 1.0);
}
