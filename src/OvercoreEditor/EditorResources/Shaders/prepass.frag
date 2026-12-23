#version 330 core
// §4.4 depth/normal prepass fragment: the world normal encoded to [0,1] in colour; depth is written by
// the fixed-function depth attachment beside it. Paired with scene.vert / skin.vert, which both output the
// world-space Normal varying. Alpha cutout is deliberately not honoured in v1 (see RenderPrepass): GTAO
// and DOF treat cutout geometry as solid.
in vec3 Normal;
out vec4 FragColor;

void main()
{
    FragColor = vec4(normalize(Normal) * 0.5 + 0.5, 1.0);
}
