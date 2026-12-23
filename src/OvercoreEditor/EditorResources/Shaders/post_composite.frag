#version 330 core
out vec4 FragColor;
in vec2 TexCoords;
uniform sampler2D image;
uniform sampler2D lutTex;
uniform float exposure;
uniform bool isBloomPass;
uniform float bloomIntensity;
uniform int tonemapperMode; // 0 Reinhard, 1 Aces, 2 AgX, 3 None
uniform vec3 gain;
uniform float saturation;
uniform float contrast;
uniform float lutIntensity;
uniform float lutSize;
uniform float vignetteIntensity;
uniform float vignetteSmoothness;
uniform float grainIntensity;
uniform float grainTime;
uniform float chromaAberration;

vec3 tonemap_reinhard(vec3 color) {
    return color / (color + vec3(1.0));
}

vec3 tonemap_aces(vec3 color) {
    return clamp((color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14), vec3(0.0), vec3(1.0));
}

// AgX approximation (docs/render-pipeline.md §4.5): the full Sobotka inset/outset matrices are omitted
// in v1; a log-range smootherstep gives the same soft-shouldered character at the extremes.
vec3 tonemap_agx(vec3 color) {
    vec3 x = clamp((log2(color + vec3(1e-6)) + 10.0) / 16.4, vec3(0.0), vec3(1.0));
    return x * x * x * (x * (x * 6.0 - 15.0) + 10.0);
}

vec3 tonemap(vec3 color) {
    if (tonemapperMode == 1) return tonemap_aces(color);
    if (tonemapperMode == 2) return tonemap_agx(color);
    if (tonemapperMode == 3) return clamp(color, vec3(0.0), vec3(1.0));
    return tonemap_reinhard(color);
}

// Strip-layout 3D LUT: width = size*size, height = size; slices along X, red within a slice, green down Y.
vec3 apply_lut(sampler2D lut, vec3 color, float size) {
    vec3 c = clamp(color, vec3(0.0), vec3(1.0));
    float maxCoord = size - 1.0;
    float b = c.b * maxCoord;
    float b0 = floor(b);
    float b1 = min(b0 + 1.0, maxCoord);
    float f = b - b0;
    float denom = size * size;
    vec2 uv0 = vec2((b0 + 0.5 + c.r * maxCoord) / denom, (c.g * maxCoord + 0.5) / size);
    vec2 uv1 = vec2((b1 + 0.5 + c.r * maxCoord) / denom, (c.g * maxCoord + 0.5) / size);
    return mix(texture(lut, uv0).rgb, texture(lut, uv1).rgb, f);
}

vec3 gamma_correct(vec3 linear) {
    const float gamma = 2.2;
    return pow(linear, vec3(1.0 / gamma));
}

float hash12(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

void main()
{
    vec3 color;
    if (isBloomPass) {
        color = texture(image, TexCoords).rgb * bloomIntensity;
        FragColor = vec4(color, 1.0);
        return;
    }

    if (chromaAberration > 0.0) {
        vec2 dir = TexCoords - vec2(0.5);
        vec2 offset = dir * chromaAberration;
        color.r = texture(image, TexCoords + offset).r;
        color.g = texture(image, TexCoords).g;
        color.b = texture(image, TexCoords - offset).b;
    } else {
        color = texture(image, TexCoords).rgb;
    }

    // Uber composite order (§4.5): exposure -> tonemapper -> grading (LUT + saturation/contrast/gain)
    // -> vignette/grain/CA -> encode.
    color *= exposure;
    color = tonemap(color);

    float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
    color = mix(vec3(luma), color, saturation);
    color = (color - vec3(0.5)) * contrast + vec3(0.5);
    color *= gain;
    if (lutIntensity > 0.0) {
        color = mix(color, apply_lut(lutTex, color, lutSize), lutIntensity);
    }

    if (vignetteIntensity > 0.0) {
        float dist = length(TexCoords - vec2(0.5)) * 1.4142135;
        float start = 1.0 - vignetteSmoothness * 0.6;
        float v = smoothstep(start, 1.0, dist);
        color *= 1.0 - vignetteIntensity * v;
    }

    if (grainIntensity > 0.0) {
        float n = hash12(TexCoords * vec2(1920.0, 1080.0) + vec2(grainTime * 61.7));
        color += (n - 0.5) * grainIntensity;
    }

    color = gamma_correct(max(color, vec3(0.0)));
    FragColor = vec4(color, 1.0);
}
