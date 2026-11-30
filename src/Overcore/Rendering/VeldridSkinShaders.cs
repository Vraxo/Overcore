namespace Overcore.Rendering;

/// <summary>
/// The skinning vertex stages for the Veldrid backend — the Veldrid twins of
/// <c>src/OvercoreEditor/EditorResources/Shaders/skin.vert</c>, in GLSL 450.
/// </summary>
/// <remarks>
/// <para>
/// The palette contract is the OpenGL one, byte for byte: three RGBA32F texels per bone, one per column of the
/// joint matrix, the fourth column reconstructed as the affine constant. <see cref="Overcore.Animation.BonePalette"/>
/// packs it; the shaders here fetch it exactly as <c>skin.vert</c> does. The math in
/// <see cref="SkinFunctions"/> is shared by all three stages — scene, shadow and outline — because three copies
/// of a skinning function is two chances to drift.
/// </para>
/// <para>
/// The sources live here as strings rather than inside the renderers so the tests can pin them against the
/// palette constants, the same way <c>SkinningShaderTests</c> pins the OpenGL files. A mismatch between the
/// packer and the shader is a character that skin-twists into garbage with no error anywhere; the assertions are
/// what says so instead.
/// </para>
/// </remarks>
public static class VeldridSkinShaders
{
    /// <summary>
    /// The palette fetch and the four-influence blend: <c>bone * 3</c> texel stride, columns reassembled in
    /// order, the dropped fourth column put back as <c>(0, 0, 0, 1)</c>, weights normalized before use, and the
    /// identity for a vertex no bone moves.
    /// </summary>
    public const string SkinFunctions = @"
mat4 BoneMatrix(int bone)
{
    int texel = bone * 3;

    vec4 column0 = texelFetch(sampler2D(BoneTexture, BoneSampler), ivec2(texel + 0, 0), 0);
    vec4 column1 = texelFetch(sampler2D(BoneTexture, BoneSampler), ivec2(texel + 1, 0), 0);
    vec4 column2 = texelFetch(sampler2D(BoneTexture, BoneSampler), ivec2(texel + 2, 0), 0);

    return mat4(column0, column1, column2, vec4(0.0, 0.0, 0.0, 1.0));
}

mat4 SkinMatrix(vec4 boneIndices, vec4 boneWeights)
{
    float total = boneWeights.x + boneWeights.y + boneWeights.z + boneWeights.w;

    if (total <= 0.0)
    {
        return mat4(1.0);
    }

    mat4 skin = boneWeights.x * BoneMatrix(int(boneIndices.x))
              + boneWeights.y * BoneMatrix(int(boneIndices.y))
              + boneWeights.z * BoneMatrix(int(boneIndices.z))
              + boneWeights.w * BoneMatrix(int(boneIndices.w));

    return skin / total;
}";

    /// <summary>The skinning scene vertex stage: the scene shader with the palette applied before the model matrix.</summary>
    public static readonly string SceneVertex =
        """
        #version 450
        layout(location = 0) in vec3 Position;
        layout(location = 1) in vec3 Normal;
        layout(location = 2) in vec4 Color;
        layout(location = 3) in vec2 TexCoord;
        layout(location = 4) in vec2 TexCoord1;
        layout(location = 5) in vec4 BoneIndices;
        layout(location = 6) in vec4 BoneWeights;
        layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; mat4 model; };
        layout(set = 5, binding = 0) uniform texture2D BoneTexture;
        layout(set = 5, binding = 1) uniform sampler BoneSampler;
        layout(location = 0) out vec4 fsin_Color;
        layout(location = 1) out vec2 fsin_Uv0;
        layout(location = 2) out vec2 fsin_Uv1;
        layout(location = 3) out vec3 fsin_WorldPosition;
        layout(location = 4) out vec3 fsin_WorldNormal;
        """
        + SkinFunctions
        + """

        void main()
        {
            mat4 skin = SkinMatrix(BoneIndices, BoneWeights);

            vec3 skinnedPosition = vec3(vec4(Position, 1.0) * skin);
            vec3 skinnedNormal = Normal * mat3(skin);

            vec4 worldPosition = model * vec4(skinnedPosition, 1.0);
            gl_Position = mvp * vec4(skinnedPosition, 1.0);
            fsin_Color = Color;
            fsin_Uv0 = TexCoord;
            fsin_Uv1 = TexCoord1;
            fsin_WorldPosition = worldPosition.xyz;
            fsin_WorldNormal = normalize(mat3(transpose(inverse(model))) * skinnedNormal);
        }
        """;

    /// <summary>The skinning shadow vertex stage: the shadow shader with the palette applied before the model matrix.</summary>
    public static readonly string ShadowVertex =
        """
        #version 450
        layout(location = 0) in vec3 Position;
        layout(location = 2) in vec4 Color;
        layout(location = 3) in vec2 TexCoord;
        layout(location = 4) in vec2 TexCoord1;
        layout(location = 5) in vec4 BoneIndices;
        layout(location = 6) in vec4 BoneWeights;
        layout(set = 0, binding = 0) uniform ShadowMvp { mat4 lightViewProjection; mat4 model; };
        layout(set = 3, binding = 0) uniform texture2D BoneTexture;
        layout(set = 3, binding = 1) uniform sampler BoneSampler;
        layout(location = 0) out vec4 fsin_Color;
        layout(location = 1) out vec2 fsin_Uv0;
        layout(location = 2) out vec2 fsin_Uv1;
        """
        + SkinFunctions
        + """

        void main()
        {
            mat4 skin = SkinMatrix(BoneIndices, BoneWeights);

            vec3 skinnedPosition = vec3(vec4(Position, 1.0) * skin);

            gl_Position = lightViewProjection * model * vec4(skinnedPosition, 1.0);
            fsin_Color = Color;
            fsin_Uv0 = TexCoord;
            fsin_Uv1 = TexCoord1;
        }
        """;

    /// <summary>The skinning outline vertex stage, so the editor's selection outline follows the pose.</summary>
    public static readonly string OutlineVertex =
        """
        #version 450
        layout(location = 0) in vec3 Position;
        layout(location = 5) in vec4 BoneIndices;
        layout(location = 6) in vec4 BoneWeights;
        layout(set = 0, binding = 0) uniform MvpBuffer { mat4 mvp; };
        layout(set = 1, binding = 0) uniform texture2D BoneTexture;
        layout(set = 1, binding = 1) uniform sampler BoneSampler;
        """
        + SkinFunctions
        + """

        void main()
        {
            mat4 skin = SkinMatrix(BoneIndices, BoneWeights);

            vec3 skinnedPosition = vec3(vec4(Position, 1.0) * skin);

            gl_Position = mvp * vec4(skinnedPosition, 1.0);
        }
        """;
}
