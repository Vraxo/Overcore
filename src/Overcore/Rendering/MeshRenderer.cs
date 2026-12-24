using Overcore.Attributes;
using Overcore.Core;
using Overcore.Utils;

namespace Overcore.Components;

/// <summary>What a mesh does in the shadow pass, and whether the colour pass draws it at all.</summary>
public enum ShadowCastingMode
{
    /// <summary>Never drawn into a shadow map. The object is lit but casts nothing.</summary>
    Off,

    /// <summary>
    /// Drawn into the depth map with the face toward the light culled — the depth pass culls front faces, so the map
    /// records the surface the light cannot reach. The cheap and ordinary case.
    /// </summary>
    On,

    /// <summary>Drawn with no face culling, for a foliage card or a wall with two sides.</summary>
    TwoSided,

    /// <summary>Drawn into shadow maps and skipped in the colour pass: an invisible caster.</summary>
    ShadowsOnly
}

public class MeshRenderer : Component, IDisposable
{
    private Mesh _mesh = null!;
    public required Mesh Mesh
    {
        get => _mesh;
        set
        {
            if (ReferenceEquals(_mesh, value)) return;
            _mesh = value;
            InvalidateBackendData();
        }
    }

    [DragDropTarget("ASSET_PATH_MESH")]
    public required string MeshName { get; set; }

    public Material Material
    {
        get;

        set
        {
            if ((field) == value)
            {
                return;
            }

            field = value;
            if (Materials.Count > 0)
                Materials[0] = value;
            InvalidateBackendData();
        }
    }

    /// <summary>Optional per-submesh material slots. When empty, <see cref="Material"/> is used for every section.</summary>
    [HideInInspector]
    public List<Material> Materials { get; set; } = [];

    /// <summary>The material slot whose proxy properties are shown and edited in the inspector.</summary>
    private int _materialSlot;
    public int MaterialSlot
    {
        get => _materialSlot;
        set => _materialSlot = Math.Clamp(value, 0, Math.Max(0, Materials.Count - 1));
    }

    /// <summary>Resolves an imported submesh material slot, falling back to the legacy single-material property.</summary>
    public Material GetMaterial(int slot) =>
        slot >= 0 && slot < Materials.Count ? Materials[slot] : Material;

    private Material ActiveMaterial => Materials.Count > 0 ? GetMaterial(MaterialSlot) : Material;

    // Material inspector proxies keep the material inline in the scene format while exposing its artist-facing
    // controls through the existing component property inspector and undo system.
    public System.Numerics.Vector2 TextureTiling
    {
        get => ActiveMaterial?.TextureTiling ?? System.Numerics.Vector2.One;
        set { if (ActiveMaterial is not null) ActiveMaterial.TextureTiling = value; }
    }

    public System.Numerics.Vector2 TextureOffset
    {
        get => ActiveMaterial?.TextureOffset ?? System.Numerics.Vector2.Zero;
        set { if (ActiveMaterial is not null) ActiveMaterial.TextureOffset = value; }
    }

    [Range(-3.14159f, 3.14159f, 0.01f)]
    public float TextureRotation
    {
        get => ActiveMaterial?.TextureRotation ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.TextureRotation = value; }
    }

    [Range(0f, 1f, 1f)]
    public int TextureCoordinate
    {
        get => ActiveMaterial?.TextureCoordinate ?? 0;
        set { if (ActiveMaterial is not null) ActiveMaterial.TextureCoordinate = Math.Clamp(value, 0, 1); }
    }

    public System.Numerics.Vector2 MetallicRoughnessTextureTiling
    {
        get => ActiveMaterial?.MetallicRoughnessTextureTiling ?? System.Numerics.Vector2.One;
        set { if (ActiveMaterial is not null) ActiveMaterial.MetallicRoughnessTextureTiling = value; }
    }

    public System.Numerics.Vector2 MetallicRoughnessTextureOffset
    {
        get => ActiveMaterial?.MetallicRoughnessTextureOffset ?? System.Numerics.Vector2.Zero;
        set { if (ActiveMaterial is not null) ActiveMaterial.MetallicRoughnessTextureOffset = value; }
    }

    [Range(-3.14159f, 3.14159f, 0.01f)]
    public float MetallicRoughnessTextureRotation
    {
        get => ActiveMaterial?.MetallicRoughnessTextureRotation ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.MetallicRoughnessTextureRotation = value; }
    }

    [Range(0f, 1f, 1f)]
    public int MetallicRoughnessTextureCoordinate
    {
        get => ActiveMaterial?.MetallicRoughnessTextureCoordinate ?? 0;
        set { if (ActiveMaterial is not null) ActiveMaterial.MetallicRoughnessTextureCoordinate = Math.Clamp(value, 0, 1); }
    }

    public System.Numerics.Vector2 NormalTextureTiling
    {
        get => ActiveMaterial?.NormalTextureTiling ?? System.Numerics.Vector2.One;
        set { if (ActiveMaterial is not null) ActiveMaterial.NormalTextureTiling = value; }
    }

    public System.Numerics.Vector2 NormalTextureOffset
    {
        get => ActiveMaterial?.NormalTextureOffset ?? System.Numerics.Vector2.Zero;
        set { if (ActiveMaterial is not null) ActiveMaterial.NormalTextureOffset = value; }
    }

    [Range(-3.14159f, 3.14159f, 0.01f)]
    public float NormalTextureRotation
    {
        get => ActiveMaterial?.NormalTextureRotation ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.NormalTextureRotation = value; }
    }

    [Range(0f, 1f, 1f)]
    public int NormalTextureCoordinate
    {
        get => ActiveMaterial?.NormalTextureCoordinate ?? 0;
        set { if (ActiveMaterial is not null) ActiveMaterial.NormalTextureCoordinate = Math.Clamp(value, 0, 1); }
    }

    public System.Numerics.Vector2 OcclusionTextureTiling
    {
        get => ActiveMaterial?.OcclusionTextureTiling ?? System.Numerics.Vector2.One;
        set { if (ActiveMaterial is not null) ActiveMaterial.OcclusionTextureTiling = value; }
    }

    public System.Numerics.Vector2 OcclusionTextureOffset
    {
        get => ActiveMaterial?.OcclusionTextureOffset ?? System.Numerics.Vector2.Zero;
        set { if (ActiveMaterial is not null) ActiveMaterial.OcclusionTextureOffset = value; }
    }

    [Range(-3.14159f, 3.14159f, 0.01f)]
    public float OcclusionTextureRotation
    {
        get => ActiveMaterial?.OcclusionTextureRotation ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.OcclusionTextureRotation = value; }
    }

    [Range(0f, 1f, 1f)]
    public int OcclusionTextureCoordinate
    {
        get => ActiveMaterial?.OcclusionTextureCoordinate ?? 0;
        set { if (ActiveMaterial is not null) ActiveMaterial.OcclusionTextureCoordinate = Math.Clamp(value, 0, 1); }
    }

    public System.Numerics.Vector2 EmissiveTextureTiling
    {
        get => ActiveMaterial?.EmissiveTextureTiling ?? System.Numerics.Vector2.One;
        set { if (ActiveMaterial is not null) ActiveMaterial.EmissiveTextureTiling = value; }
    }

    public System.Numerics.Vector2 EmissiveTextureOffset
    {
        get => ActiveMaterial?.EmissiveTextureOffset ?? System.Numerics.Vector2.Zero;
        set { if (ActiveMaterial is not null) ActiveMaterial.EmissiveTextureOffset = value; }
    }

    [Range(-3.14159f, 3.14159f, 0.01f)]
    public float EmissiveTextureRotation
    {
        get => ActiveMaterial?.EmissiveTextureRotation ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.EmissiveTextureRotation = value; }
    }

    [Range(0f, 1f, 1f)]
    public int EmissiveTextureCoordinate
    {
        get => ActiveMaterial?.EmissiveTextureCoordinate ?? 0;
        set { if (ActiveMaterial is not null) ActiveMaterial.EmissiveTextureCoordinate = Math.Clamp(value, 0, 1); }
    }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string BaseColorTextureName
    {
        get => ActiveMaterial?.TextureName ?? string.Empty;
        set
        {
            if (ActiveMaterial is not null)
            {
                ActiveMaterial.TextureName = value;
                ActiveMaterial.TextureData = null;
            }
        }
    }

    public MaterialAlphaMode AlphaMode
    {
        get => ActiveMaterial?.AlphaMode ?? MaterialAlphaMode.Opaque;
        set { if (ActiveMaterial is not null) ActiveMaterial.AlphaMode = value; }
    }

    public bool DoubleSided
    {
        get => ActiveMaterial?.DoubleSided ?? false;
        set { if (ActiveMaterial is not null) ActiveMaterial.DoubleSided = value; }
    }

    [Range(0f, 1f, 0.01f)]
    public float AlphaCutoff
    {
        get => ActiveMaterial?.AlphaCutoff ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.AlphaCutoff = value; }
    }

    [ColorUsage]
    public System.Numerics.Vector4 BaseColorFactor
    {
        get => ActiveMaterial?.BaseColorFactor ?? System.Numerics.Vector4.One;
        set { if (ActiveMaterial is not null) ActiveMaterial.BaseColorFactor = value; }
    }

    [ColorUsage]
    public System.Numerics.Vector3 EmissiveColor
    {
        get => ActiveMaterial?.EmissiveColor ?? System.Numerics.Vector3.Zero;
        set { if (ActiveMaterial is not null) ActiveMaterial.EmissiveColor = value; }
    }

    [Range(0f, 10f, 0.01f)]
    public float EmissiveStrength
    {
        get => ActiveMaterial?.EmissiveStrength ?? 1f;
        set { if (ActiveMaterial is not null) ActiveMaterial.EmissiveStrength = value; }
    }

    [Range(0f, 1f, 0.01f)]
    public float MetallicFactor
    {
        get => ActiveMaterial?.MetallicFactor ?? 0f;
        set { if (ActiveMaterial is not null) ActiveMaterial.MetallicFactor = value; }
    }

    [Range(0.04f, 1f, 0.01f)]
    public float RoughnessFactor
    {
        get => ActiveMaterial?.RoughnessFactor ?? 0.5f;
        set { if (ActiveMaterial is not null) ActiveMaterial.RoughnessFactor = value; }
    }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string MetallicRoughnessTextureName
    {
        get => ActiveMaterial?.MetallicRoughnessTextureName ?? string.Empty;
        set
        {
            if (ActiveMaterial is not null)
            {
                ActiveMaterial.MetallicRoughnessTextureName = value;
                ActiveMaterial.MetallicRoughnessTextureData = null;
            }
        }
    }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string NormalTextureName
    {
        get => ActiveMaterial?.NormalTextureName ?? string.Empty;
        set
        {
            if (ActiveMaterial is not null)
            {
                ActiveMaterial.NormalTextureName = value;
                ActiveMaterial.NormalTextureData = null;
            }
        }
    }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string OcclusionTextureName
    {
        get => ActiveMaterial?.OcclusionTextureName ?? string.Empty;
        set
        {
            if (ActiveMaterial is not null)
            {
                ActiveMaterial.OcclusionTextureName = value;
                ActiveMaterial.OcclusionTextureData = null;
            }
        }
    }

    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string EmissiveTextureName
    {
        get => ActiveMaterial?.EmissiveTextureName ?? string.Empty;
        set
        {
            if (ActiveMaterial is not null)
            {
                ActiveMaterial.EmissiveTextureName = value;
                ActiveMaterial.EmissiveTextureData = null;
            }
        }
    }

    [Range(0f, 2f, 0.01f)]
    public float NormalScale
    {
        get => ActiveMaterial?.NormalScale ?? 1f;
        set { if (ActiveMaterial is not null) ActiveMaterial.NormalScale = value; }
    }

    [Range(0f, 1f, 0.01f)]
    public float OcclusionStrength
    {
        get => ActiveMaterial?.OcclusionStrength ?? 1f;
        set { if (ActiveMaterial is not null) ActiveMaterial.OcclusionStrength = value; }
    }

    /// <summary>A custom shader (<c>.glsl</c>) for this material; empty draws with the standard shading.</summary>
    [DragDropTarget("ASSET_PATH_SHADER")]
    public string ShaderName
    {
        get => ActiveMaterial?.ShaderName ?? string.Empty;
        set { if (ActiveMaterial is not null) ActiveMaterial.ShaderName = value ?? string.Empty; }
    }

    [HideInInspector]
    public object? BackendData { get; set; }

    /// <summary>
    /// The skinning backend's state: the bone texture and the palette buffer, which a static mesh has no use for.
    /// Kept apart from <see cref="BackendData"/> so a mesh that gains or loses a skeleton does not throw away the
    /// vertex buffers it shares between both paths.
    /// </summary>
    [HideInInspector]
    public object? SkinnedBackendData { get; set; }

    /// <summary>What this mesh does in the shadow pass. <see cref="ShadowCastingMode.ShadowsOnly"/> is the invisible
    /// caster: a collider-shaped box standing in for a detailed prop, with no colour draw of its own.</summary>
    public ShadowCastingMode CastShadows { get; set; } = ShadowCastingMode.On;

    /// <summary>Whether the shader samples shadows at all. Off is what makes a fake shadow blob or a baked look
    /// possible, and it is per renderer rather than per light for exactly that reason.</summary>
    public bool ReceiveShadows { get; set; } = true;

    /// <summary>Marks this renderer as fixed scene geometry that can contribute to a baked lightmap.</summary>
    public bool LightmapStatic { get; set; }

    /// <summary>
    /// When a lightmap is assigned, also apply lights marked as realtime-only. Lights that contribute to the bake are
    /// skipped by this renderer to avoid double-counting; material IBL specular remains realtime.
    /// </summary>
    public bool LightmapRealtime { get; set; }

    /// <summary>Project-relative path to this renderer's baked linear-RGB lightmap.</summary>
    [DragDropTarget("ASSET_PATH_TEXTURE")]
    public string LightmapTextureName { get; set; } = string.Empty;

    /// <summary>
    /// This renderer's baked linear-RGB lightmap as encoded PNG bytes, for a world that builds itself in code and has
    /// no asset file to name (<see cref="SceneLightmapBaker.BakeInMemory"/>). Preferred over
    /// <see cref="LightmapTextureName"/> when both are set.
    /// </summary>
    [HideInInspector]
    public byte[]? LightmapTextureData { get; set; }

    /// <summary>Serialized per-index UV seams generated for this renderer when the source mesh lacks UV1.</summary>
    [HideInInspector]
    public string LightmapUvData { get; set; } = string.Empty;

    private void InvalidateBackendData()
    {
        (BackendData as IDisposable)?.Dispose();
        (SkinnedBackendData as IDisposable)?.Dispose();

        BackendData = null;
        SkinnedBackendData = null;
    }

    public void Dispose()
    {
        InvalidateBackendData();
    }

    /// <summary>
    /// A clone drops the backend handles it inherited. <see cref="PendingDestruction.CloneComponent"/> is a shallow
    /// copy, so an instantiated object's renderer starts out holding the original's VAO and buffers; once the original
    /// is destroyed those are gone, and the clone would draw from freed handles. Forgetting them here makes the
    /// renderer build its own on the next frame, which is also what keeps two instances of one mesh from freeing each
    /// other's GPU state.
    /// </summary>
    internal override void OnInstantiated()
    {
        base.OnInstantiated();

        // Not InvalidateBackendData: that would dispose the handles the *original* is still drawing with.
        BackendData = null;
        SkinnedBackendData = null;
    }
}