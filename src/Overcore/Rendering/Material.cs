using Overcore.Attributes;
using Overcore.Rendering;
using System.Numerics;

namespace Overcore.Core;

/// <summary>The surface's alpha compositing model.</summary>
public enum MaterialAlphaMode
{
    Opaque,
    Mask,
    Blend
}

/// <summary>A physically-based surface description, with legacy shading fields retained for old projects.</summary>
public class Material
{
    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string TextureName { get; set; }

    public ITexture? Texture { get; set; }
    /// <summary>Encoded image payload when the source texture is embedded in a glTF/GLB asset.</summary>
    public byte[]? TextureData { get; set; }
    public Vector2 TextureTiling { get; set; } = Vector2.One;
    public Vector2 TextureOffset { get; set; } = Vector2.Zero;
    /// <summary>UV rotation in radians, applied after tiling and before the offset.</summary>
    public float TextureRotation { get; set; }
    /// <summary>The glTF TEXCOORD_n set used by the base-color map; Overcore currently stores sets 0 and 1.</summary>
    public int TextureCoordinate { get; set; }

    /// <summary>Linear multiplier for texture and vertex colour. glTF's base-colour factor maps here.</summary>
    [ColorUsage]
    public Vector4 BaseColorFactor { get; set; } = Vector4.One;

    private MaterialAlphaMode _alphaMode;

    /// <summary>Whether both front and back faces are rendered, matching glTF's double-sided material flag.</summary>
    public bool DoubleSided { get; set; }

    /// <summary>Opaque by default; Mask discards below <see cref="AlphaCutoff"/>, Blend alpha-composites.</summary>
    public MaterialAlphaMode AlphaMode
    {
        get => _alphaMode;
        set
        {
            _alphaMode = value;
            if (value == MaterialAlphaMode.Mask && AlphaCutoff <= 0f)
                AlphaCutoff = 0.5f;
        }
    }

    /// <summary>Metalness in the metallic-roughness workflow.</summary>
    [Range(0f, 1f, 0.01f)]
    public float MetallicFactor { get; set; }

    /// <summary>Perceptual roughness in the metallic-roughness workflow.</summary>
    [Range(0.04f, 1f, 0.01f)]
    public float RoughnessFactor { get; set; } = 0.5f;

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string MetallicRoughnessTextureName { get; set; } = string.Empty;
    public ITexture? MetallicRoughnessTexture { get; set; }
    public byte[]? MetallicRoughnessTextureData { get; set; }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string NormalTextureName { get; set; } = string.Empty;
    public ITexture? NormalTexture { get; set; }
    public byte[]? NormalTextureData { get; set; }

    [Range(0f, 2f, 0.01f)]
    public float NormalScale { get; set; } = 1f;

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string OcclusionTextureName { get; set; } = string.Empty;
    public ITexture? OcclusionTexture { get; set; }
    public byte[]? OcclusionTextureData { get; set; }

    [Range(0f, 1f, 0.01f)]
    public float OcclusionStrength { get; set; } = 1f;

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string EmissiveTextureName { get; set; } = string.Empty;
    public ITexture? EmissiveTexture { get; set; }
    public byte[]? EmissiveTextureData { get; set; }

    // glTF permits an independent KHR_texture_transform on each map. Defaults preserve the shared/base UVs.
    public Vector2 MetallicRoughnessTextureTiling { get; set; } = Vector2.One;
    public Vector2 MetallicRoughnessTextureOffset { get; set; } = Vector2.Zero;
    public float MetallicRoughnessTextureRotation { get; set; }
    public int MetallicRoughnessTextureCoordinate { get; set; }
    public Vector2 NormalTextureTiling { get; set; } = Vector2.One;
    public Vector2 NormalTextureOffset { get; set; } = Vector2.Zero;
    public float NormalTextureRotation { get; set; }
    public int NormalTextureCoordinate { get; set; }
    public Vector2 OcclusionTextureTiling { get; set; } = Vector2.One;
    public Vector2 OcclusionTextureOffset { get; set; } = Vector2.Zero;
    public float OcclusionTextureRotation { get; set; }
    public int OcclusionTextureCoordinate { get; set; }
    public Vector2 EmissiveTextureTiling { get; set; } = Vector2.One;
    public Vector2 EmissiveTextureOffset { get; set; } = Vector2.Zero;
    public float EmissiveTextureRotation { get; set; }
    public int EmissiveTextureCoordinate { get; set; }

    [ColorUsage]
    public Vector3 EmissiveColor { get; set; } = Vector3.Zero;

    /// <summary>HDR multiplier from KHR_materials_emissive_strength; one preserves ordinary glTF emission.</summary>
    [Range(0f, 10f, 0.01f)]
    public float EmissiveStrength { get; set; } = 1f;

    /// <summary>Alpha below this is discarded in both the color and shadow passes. Zero disables cutout.</summary>
    [Range(0f, 1f, 0.01f)]
    public float AlphaCutoff { get; set; }

    /// <summary>
    /// Whether repeated draws of this material may merge into one instanced draw (docs/render-pipeline.md §4.2).
    /// On by default; turn it off for a surface whose shader reads something the instanced stage cannot vary per
    /// instance. Opting out costs draw calls, never correctness — the draws are identical, merely unmerged.
    /// </summary>
    public bool EnableInstancing { get; set; } = true;

    // Kept to deserialize and render pre-PBR scenes without changing their serialized appearance.
    [Range(0f, 1f, 0.01f)]
    public float SpecularIntensity { get; set; } = 0.5f;

    [Range(1f, 128f, 1f)]
    public float Shininess { get; set; } = 32.0f;

    /// <summary>
    /// The project-relative path of a custom shader (<c>.glsl</c>) that moves this material's vertices or decides its
    /// surface. Empty draws with the standard shading. See <c>docs/shaders.md</c>.
    /// </summary>
    [DragDropTarget("ASSET_PATH_SHADER")]
    public string ShaderName { get; set; } = string.Empty;

    /// <summary>
    /// Values for the shader's uniforms, by name, one to four components each. A uniform with no entry keeps the
    /// default the shader declares.
    /// </summary>
    public Dictionary<string, float[]> ShaderParameters { get; } = new(StringComparer.Ordinal);

    /// <summary>Texture asset names for the shader's <c>sampler2D</c> uniforms, by uniform name.</summary>
    public Dictionary<string, string> ShaderTextures { get; } = new(StringComparer.Ordinal);

    public Material(ITexture? texture, string textureName)
    {
        Texture = texture;
        TextureName = textureName;
    }

    /// <summary>
    /// A copy of this surface that can be changed without touching the original.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A shallow copy, deliberately: the textures are the uploaded objects and the shader-parameter table is the one a
    /// shader was compiled against, so both stay shared. The surface itself — base colour, roughness, metalness,
    /// emissive, transforms, alpha mode — is copied by value, which is what a clone is for: two avatars cloned from one
    /// template must not take turns recolouring each other.
    /// </para>
    /// <para>
    /// So this is for per-instance <em>appearance</em>, not for per-instance shader parameters. A material whose
    /// parameters need to differ per instance needs its own <see cref="ShaderParameters"/> table, which this does not
    /// build.
    /// </para>
    /// </remarks>
    public Material Clone() => (Material)MemberwiseClone();

    public void SetShaderParameter(string name, float value) => ShaderParameters[name] = [value];

    public void SetShaderParameter(string name, Vector2 value) => ShaderParameters[name] = [value.X, value.Y];

    public void SetShaderParameter(string name, Vector3 value) => ShaderParameters[name] = [value.X, value.Y, value.Z];

    public void SetShaderParameter(string name, Vector4 value) =>
        ShaderParameters[name] = [value.X, value.Y, value.Z, value.W];

    public void SetShaderTexture(string name, string textureName) => ShaderTextures[name] = textureName;
}
