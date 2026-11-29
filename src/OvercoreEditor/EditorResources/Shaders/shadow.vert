#version 330 core
// The static depth stage: a vertex's position in the light's orthographic box, and nothing else.
//
// There is no normal or full colour varying here. Only UVs and vertex alpha are carried for the cutout test; the
// remaining scene varyings would pay for interpolation the depth pass throws away. `scene.vert` is the stage with
// lighting; this stage carries geometry and the minimum material data needed to keep cutout shadows aligned.

layout (location = 0) in vec3 aPosition;
layout (location = 2) in vec4 aColor;
layout (location = 3) in vec2 aTexCoord;
layout (location = 6) in vec2 aTexCoord1;

// Locations 4 and 5 carry bone indices and weights for a skinned mesh. This shader does not declare them, so a static
// mesh pays nothing for a layout it never reads; shadow_skinned.vert is the stage that does.

// Declared only because a cutout caster's fragment stage samples the diffuse atlas with it. It is two interpolated
// floats for every caster in the scene, which is the price of a fence casting the shadow of its holes rather than of
// its quad.
out vec2 fsin_TexCoord;
out float fsin_VertexAlpha;

uniform mat4 model;

// The material's tiling, the same uniform the colour pass multiplies into the same texcoord. Unused by a caster with
// no cutoff, which is most of them, and cheap enough not to need a third program.
uniform vec2 uTiling;
uniform vec2 uTextureOffset;
uniform float uTextureRotation;
uniform int uTextureCoordinate;

// The cascade's light view multiplied by its light projection, uploaded per cascade. The eye and clip planes live
// inside it, which is why this stage needs no `view` and no `projection` of its own.
uniform mat4 lightViewProjection;

void main()
{
    gl_Position = lightViewProjection * model * vec4(aPosition, 1.0);
    vec2 baseUv = uTextureCoordinate == 1 ? aTexCoord1 : aTexCoord;
    vec2 tiledUv = baseUv * uTiling;
    float c = cos(uTextureRotation);
    float s = sin(uTextureRotation);
    fsin_TexCoord = vec2(c * tiledUv.x + s * tiledUv.y, -s * tiledUv.x + c * tiledUv.y) + uTextureOffset;
    fsin_VertexAlpha = aColor.a;
}
