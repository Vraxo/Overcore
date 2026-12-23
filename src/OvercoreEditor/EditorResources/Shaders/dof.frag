#version 330 core
// Depth of field (§4.5): a single-pass gather driven by the §4.4 prepass depth. The circle of confusion
// grows with distance from the focus plane; twelve ring taps (plus the centre) at that radius average the
// colour. A cheap gather bleeds foreground over background at silhouettes — the accepted v1 trade.
out vec4 FragColor;
in vec2 TexCoords;
uniform sampler2D tColor;
uniform sampler2D tDepth;
uniform mat4 uInvProjection;
uniform float uFocusDistance;
uniform float uAperture;
uniform vec2 uTexelSize;

float hash12(vec2 p)
{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float linearDistance(vec2 uv)
{
    float d = texture(tDepth, uv).r;
    vec4 clip = vec4(uv * 2.0 - 1.0, d * 2.0 - 1.0, 1.0);
    vec4 v = uInvProjection * clip;
    return -(v.xyz / max(v.w, 1e-6)).z;
}

void main()
{
    vec3 center = texture(tColor, TexCoords).rgb;
    float z = linearDistance(TexCoords);
    float coc = clamp(abs(z - uFocusDistance) / max(z, 0.1) * uAperture, 0.0, 1.0);
    if (coc <= 0.001)
    {
        FragColor = vec4(center, 1.0);
        return;
    }

    float radius = coc * 0.012; // UV fraction at full circle of confusion
    vec3 sum = center;
    float jitter = hash12(TexCoords * vec2(1920.0, 1080.0));
    const int TAPS = 12;
    for (int i = 0; i < TAPS; i++)
    {
        float fi = float(i);
        float a = (fi + jitter) * 0.5235988; // 2*pi/12 steps, jitter-rotated
        float r = radius * (0.35 + 0.65 * fract(fi * 0.7548776662 + jitter));
        vec2 suv = TexCoords + vec2(cos(a), sin(a)) * r;
        sum += texture(tColor, suv).rgb;
    }

    FragColor = vec4(sum / float(TAPS + 1), 1.0);
}
