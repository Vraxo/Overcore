using Overcore.Attributes;
using Overcore.Core;
using Overcore.Rendering;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A camera-facing sprite: draws a textured quad that always turns to face the main camera
/// (spherical) or yaws to it (cylindrical — the tree/banner look). Set <see cref="SpriteName"/>
/// to a `.sprite.json` sidecar for a pivot-anchored, pixels-per-unit-sized sprite, or
/// <see cref="TextureName"/> for a plain texture quad scaled by the object's transform.
/// The component owns the <see cref="MeshRenderer"/> on its object (creating one if missing):
/// it keeps the quad mesh, material and cast-shadow setting in sync and drives the object's
/// rotation toward the camera every frame, so position and scale stay yours to animate.
/// </summary>
public class SpriteRenderer : Component
{
    /// <summary>Sprite sidecar (`.sprite.json`, extension optional); empty means plain-texture mode.</summary>
    public string SpriteName { get; set; } = string.Empty;

    /// <summary>Plain texture used when no sprite sidecar resolves. A texture stops shorthand authorship of alpha: sprites blend.</summary>
    public string TextureName { get; set; } = string.Empty;

    /// <summary>Tint multiplied into the texture.</summary>
    public Vector3 Color { get; set; } = Vector3.One;

    /// <summary>Opacity multiplier (0 invisible, 1 opaque).</summary>
    [Range(0f, 1f, 0.01f)]
    public float Alpha { get; set; } = 1f;

    public BillboardMode Mode { get; set; } = BillboardMode.Cylindrical;

    public bool FlipX { get; set; }

    public bool FlipY { get; set; }

    private MeshRenderer? _renderer;
    private string _builtKey = string.Empty;
    private string _builtTexture = string.Empty;
    private Vector4 _builtTint = new(float.NaN);

    /// <summary>One frame of billboard work, driven by the scene's billboard step.</summary>
    internal void Step(Camera? camera)
    {
        EnsureRenderer();
        if (_renderer is null || GameObject is null)
        {
            return;
        }

        _renderer.Enabled = Enabled;
        if (!Enabled)
        {
            return;
        }

        RefreshMeshAndMaterial();

        if (camera?.GameObject is not null)
        {
            Transform camTransform = camera.GameObject.Transform;
            Transform.WorldRotation = BillboardSprite.Facing(
                Transform.WorldPosition, camTransform.WorldPosition, camTransform.Up, Mode);
        }
    }

    private void EnsureRenderer()
    {
        if (_renderer is not null || GameObject is null)
        {
            return;
        }

        _renderer = GameObject.GetComponent<MeshRenderer>()
            ?? GameObject.AddComponent(new MeshRenderer { Mesh = Mesh.CreateQuad(), MeshName = string.Empty });
        _renderer.CastShadows = ShadowCastingMode.Off;
    }

    private void RefreshMeshAndMaterial()
    {
        SpriteMetadata? sprite = SpriteAssetLoader.Load(SpriteName);
        string texture = sprite?.TextureName ?? TextureName;
        Vector4 tint = new(Color, Alpha);
        string key = $"{SpriteName}|{FlipX}|{FlipY}|{(sprite is null ? "plain" : "sprite")}";

        if (key != _builtKey)
        {
            _builtKey = key;
            _renderer!.Mesh = sprite is not null
                ? BillboardSprite.BuildQuad(sprite, FlipX, FlipY)
                : BillboardSprite.BuildQuad(new Vector2(0f), Vector2.One, FlipX, FlipY);
        }

        if (texture != _builtTexture || tint != _builtTint)
        {
            _builtTexture = texture;
            _builtTint = tint;
            _renderer!.Material = new Material(null, texture)
            {
                BaseColorFactor = tint,
                AlphaMode = string.IsNullOrEmpty(texture) ? MaterialAlphaMode.Opaque : MaterialAlphaMode.Blend,
                DoubleSided = true,
            };
        }
    }
}
