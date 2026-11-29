#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec4 aColor;
layout (location = 3) in vec2 aTexCoord;
layout (location = 6) in vec2 aTexCoord1;

// Locations 4 and 5 carry bone indices and weights for a skinned mesh. This shader does not declare them, so the
// static pipeline pays nothing for a layout it never reads; skin.vert is the stage that does.

uniform mat4 model;
uniform mat4 view;
uniform mat4 projection;
uniform vec2 uTiling;
uniform vec2 uTextureOffset;
uniform float uTextureRotation;
uniform int uTextureCoordinate;

out vec3 FragPos;
out vec3 Normal;
out vec4 fsin_Color;
out vec2 fsin_TexCoord;
out vec2 fsin_RawTexCoord;
out vec2 fsin_RawTexCoord1;

void main()
{
    FragPos = vec3(model * vec4(aPosition, 1.0));
    Normal = mat3(transpose(inverse(model))) * aNormal;
    
    gl_Position = projection * view * vec4(FragPos, 1.0);
    fsin_Color = aColor;
    vec2 baseUv = uTextureCoordinate == 1 ? aTexCoord1 : aTexCoord;
    vec2 tiledUv = baseUv * uTiling;
    float c = cos(uTextureRotation);
    float s = sin(uTextureRotation);
    fsin_TexCoord = vec2(c * tiledUv.x + s * tiledUv.y, -s * tiledUv.x + c * tiledUv.y) + uTextureOffset;
    fsin_RawTexCoord = aTexCoord;
    fsin_RawTexCoord1 = aTexCoord1;
}
