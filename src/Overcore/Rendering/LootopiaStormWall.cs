using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// Lootopia's storm boundary: the translucent cyan torus ring (0x78d6e8 at 42% opacity,
/// floating 0.35 m up) that marks the shrinking eye. Feed <see cref="Radius"/> from
/// <see cref="LootopiaMatch.StormRadius"/> (or leave the lobby default of 58); the torus is
/// rebuilt only when the radius moves by more than Lootopia's own 0.45 m threshold. The
/// component owns the <see cref="MeshRenderer"/> on its object and drives its world position
/// to <see cref="Center"/> — keep the object otherwise untransformed.
/// </summary>
public class LootopiaStormWall : Script
{
    public float Radius { get; set; } = 58f;

    public Vector3 Center { get; set; } = Vector3.Zero;

    /// <summary>Tube radius of the ring; Lootopia's is 0.22 m.</summary>
    [Range(0.01f, 5f, 0.01f)]
    public float TubeRadius { get; set; } = 0.22f;

    /// <summary>Ring colour (Lootopia <c>0x78d6e8</c>).</summary>
    [ColorUsage]
    public Vector3 Color { get; set; } = new(0x78 / 255f, 0xD6 / 255f, 0xE8 / 255f);

    /// <summary>Ring opacity; Lootopia's is 0.42.</summary>
    [Range(0f, 1f, 0.01f)]
    public float Alpha { get; set; } = 0.42f;

    private MeshRenderer? _renderer;
    private float _builtRadius = -1f;
    private float _builtTube = -1f;
    private Vector3 _placedCenter = new(float.NaN);

    public override void Update(float deltaTime)
    {
        EnsureRenderer();
        if (_renderer is null || GameObject is null)
        {
            return;
        }

        if (Center != _placedCenter)
        {
            _placedCenter = Center;
            Transform.WorldPosition = new Vector3(Center.X, 0.35f, Center.Z);
        }

        if (MathF.Abs(Radius - _builtRadius) > 0.45f || TubeRadius != _builtTube)
        {
            _builtRadius = Radius;
            _builtTube = TubeRadius;
            _renderer.Mesh = Mesh.CreateTorus(Radius, TubeRadius, tubularSegments: 160, radialSegments: 8);
        }
    }

    private void EnsureRenderer()
    {
        if (_renderer is not null || GameObject is null)
        {
            return;
        }

        _renderer = GameObject.GetComponent<MeshRenderer>()
            ?? GameObject.AddComponent(new MeshRenderer
            {
                Mesh = Mesh.CreateTorus(Radius, TubeRadius, tubularSegments: 160, radialSegments: 8),
                MeshName = string.Empty,
            });
        _renderer.CastShadows = ShadowCastingMode.Off;
        _renderer.Material = new Material(null, string.Empty)
        {
            BaseColorFactor = new Vector4(Color, Alpha),
            AlphaMode = MaterialAlphaMode.Blend,
            DoubleSided = true,
            RoughnessFactor = 1f,
        };
        _builtRadius = Radius;
        _builtTube = TubeRadius;
    }
}
