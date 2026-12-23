// The island's meadow: grass that sways in the wind, parts around the player and sinks away in the distance.
// Every tuft is one instance of a shared mesh; its root arrives in v.instanceOrigin (the instance matrix's
// translation) and its height up the blade, 0 to 1, in UV0.y. Placements carry no rotation, so the
// object-space bends below are world-aligned. The island builder moves playerPosition every frame.
#pragma unlit

uniform vec3 playerPosition = vec3(0.0, -100.0, 0.0);
uniform vec3 sunDirection = vec3(0.4, 0.74, 0.54); // towards the sun
uniform float windStrength = 0.14;

void vertex(inout Vertex v)
{
    float h = clamp(v.uv.y, 0.0, 1.0);
    vec2 root = v.instanceOrigin.xz;

    // A rolling gust sweeping diagonally across the meadow.
    float phase = uTime * 1.75 + root.x * 0.16 + root.y * 0.11;
    float gust = sin(phase) * 0.65 + sin(phase * 2.3 + root.y * 0.35) * 0.35;
    float sway = gust * windStrength * h * h;
    v.position.x += sway;
    v.position.z += sway * 0.6;

    // Tufts lean away from the player.
    vec2 away = root - playerPosition.xz;
    float reach = length(away);
    float push = (1.0 - smoothstep(0.4, 1.85, reach)) * h * 0.42;
    v.position.xz += (reach > 0.01 ? away / reach : vec2(1.0, 0.0)) * push;
    v.position.y -= push * 0.35;

    // Far tufts sink into the ground rather than popping out of sight.
    v.position.y *= 1.0 - smoothstep(52.0, 82.0, distance(uCameraPosition.xz, root));
}

void surface(inout Surface s)
{
    float h = s.uv.y;

    // s.albedo arrives as the tuft's instance tint: shade it from a dark root to a lime tip.
    vec3 color = s.albedo * mix(vec3(0.42, 0.56, 0.38), vec3(1.28, 1.32, 0.62), smoothstep(0.0, 0.92, h));
    color *= 0.72 + 0.32 * h + 0.14 * sin(s.position.x * 0.09 + s.position.z * 0.07);

    // Light through the blades when looking towards the sun.
    vec3 toCamera = normalize(uCameraPosition - s.position);
    float backlight = pow(clamp(dot(toCamera, -sunDirection), 0.0, 1.0), 2.5);
    s.albedo = color + vec3(0.28, 0.34, 0.06) * backlight * h;
}
