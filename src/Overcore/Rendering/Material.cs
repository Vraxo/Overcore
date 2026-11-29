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

    // Kept to deserialize and render pre-PBR scenes without changing their serialized appearance.
    [Range(0f, 1f, 0.01f)]
    public float SpecularIntensity { get; set; } = 0.5f;

    [Range(1f, 128f, 1f)]
    public float Shininess { get; set; } = 32.0f;

    public Material(ITexture? texture, string textureName)
    {
        Texture = texture;
        TextureName = textureName;
    }
}
