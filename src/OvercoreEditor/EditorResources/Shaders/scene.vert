#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec4 aColor;
layout (location = 3) in vec2 aTexCoord;
layout (location = 6) in vec2 aTexCoord1;

#ifdef OVERCORE_INSTANCED
// Locations 7–11 are the per-instance lanes (four matrix columns and the tint), fed by the instance buffer the
// render list streams; declared only in the instanced twin so the static program never pays for them.
layout (location = 7) in vec4 iInstanceColumn0;
layout (location = 8) in vec4 iInstanceColumn1;
layout (location = 9) in vec4 iInstanceColumn2;
layout (location = 10) in vec4 iInstanceColumn3;
layout (location = 11) in vec4 iInstanceTint;
#endif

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

// The modelled vertex as a custom shader sees it. A material with a custom shader is drawn by a copy of this stage
// with OVERCORE_VERTEX defined and the shader's vertex() appended, which may move the vertex, bend its normal or
// rewrite its texture coordinates and colour before anything below reads them.
struct Vertex
{
    vec3 position;
    vec3 normal;
    vec2 uv;
    vec2 uv2;
    vec4 color;
    // The translation column of the per-instance matrix, in instanced pipelines: where this vertex's instance
    // stands in the world. Zero in every other pipeline (and in the shadow pass, which never instances).
    vec3 instanceOrigin;
};

#ifdef OVERCORE_VERTEX
void vertex(inout Vertex v);
#endif

void main()
{
#ifdef OVERCORE_VERTEX
#ifdef OVERCORE_INSTANCED
    Vertex v = Vertex(aPosition, aNormal, aTexCoord, aTexCoord1, aColor, iInstanceColumn3.xyz);
#else
    Vertex v = Vertex(aPosition, aNormal, aTexCoord, aTexCoord1, aColor, vec3(0.0));
#endif
    vertex(v);
    // From here on the attribute names mean the vertex as vertex() left it.
#define aPosition v.position
#define aNormal v.normal
#define aTexCoord v.uv
#define aTexCoord1 v.uv2
#define aColor v.color
#endif

#ifdef OVERCORE_INSTANCED
    // The instance matrix replaces the model uniform (still uploaded, still identity, so the uniform block this
    // stage shares with the static one stays readable); the tint lane multiplies the vertex colour.
    mat4 instanceModel = mat4(iInstanceColumn0, iInstanceColumn1, iInstanceColumn2, iInstanceColumn3);
    FragPos = vec3(instanceModel * vec4(aPosition, 1.0));
    Normal = mat3(transpose(inverse(instanceModel))) * aNormal;
    fsin_Color = aColor * iInstanceTint;
#else
    FragPos = vec3(model * vec4(aPosition, 1.0));
    Normal = mat3(transpose(inverse(model))) * aNormal;
    fsin_Color = aColor;
#endif

    gl_Position = projection * view * vec4(FragPos, 1.0);
    vec2 baseUv = uTextureCoordinate == 1 ? aTexCoord1 : aTexCoord;
    vec2 tiledUv = baseUv * uTiling;
    float c = cos(uTextureRotation);
    float s = sin(uTextureRotation);
    fsin_TexCoord = vec2(c * tiledUv.x + s * tiledUv.y, -s * tiledUv.x + c * tiledUv.y) + uTextureOffset;
    fsin_RawTexCoord = aTexCoord;
    fsin_RawTexCoord1 = aTexCoord1;
}

#ifdef OVERCORE_VERTEX
#undef aPosition
#undef aNormal
#undef aTexCoord
#undef aTexCoord1
#undef aColor
#endif
