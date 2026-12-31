using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using Veldrid;

namespace Overcore.Components;

/// <summary>
/// Lootopia's storm boundary: a translucent violet wall (42% opacity at the ring's foot,
/// rising past the treetops) that marks the shrinking eye, over terrain of any height.
/// Feed <see cref="Radius"/> from <see cref="LootopiaMatch.StormRadius"/> (or leave the
/// lobby default of 58); the band is rebuilt only when the radius moves by more than
/// Lootopia's own 0.45 m threshold. The component owns the <see cref="MeshRenderer"/> on its
/// object and drives its world position to <see cref="Center"/> — keep the object otherwise
/// untransformed. The violet murk the wall stands in is <see cref="SceneStorm"/>'s doing.
/// </summary>
public class LootopiaStormWall : Script
{
    public float Radius { get; set; } = 58f;

    public Vector3 Center { get; set; } = Vector3.Zero;

    /// <summary>Kept for compatibility with the ring this wall replaced; the band ignores it.</summary>
    [Range(0.01f, 5f, 0.01f)]
    public float TubeRadius { get; set; } = 0.22f;

    /// <summary>Wall colour: the storm's violet murk, lightened so the boundary reads against the island.</summary>
    [ColorUsage]
    public Vector3 Color { get; set; } = new(0.42f, 0.40f, 0.74f);

    /// <summary>Wall opacity; Lootopia's ring runs at 0.42.</summary>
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
            Transform.WorldPosition = new Vector3(Center.X, 0f, Center.Z);
        }

        if (MathF.Abs(Radius - _builtRadius) > 0.45f || TubeRadius != _builtTube)
        {
            _builtRadius = Radius;
            _builtTube = TubeRadius;
            _renderer.Mesh = BuildBand(Radius);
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
                Mesh = BuildBand(Radius),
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

    /// <summary>The wall itself: an open cylinder band from below the shore into the murk, rebuilt as the eye shrinks.</summary>
    private static Mesh BuildBand(float radius)
    {
        const int segments = 128;
        const float baseY = -2f;
        const float topY = 16f;
        Vertex[] vertices = new Vertex[(segments + 1) * 2];
        uint[] indices = new uint[segments * 6];
        for (int i = 0; i <= segments; i++)
        {
            float angle = (i / (float)segments) * MathF.Tau;
            Vector3 dir = new(MathF.Sin(angle), 0f, MathF.Cos(angle));
            vertices[i * 2] = new Vertex(
                new Vector3(dir.X * radius, baseY, dir.Z * radius), dir, RgbaFloat.White, new Vector2(i, 0f));
            vertices[(i * 2) + 1] = new Vertex(
                new Vector3(dir.X * radius, topY, dir.Z * radius), dir, RgbaFloat.White, new Vector2(i, 1f));
        }

        for (int i = 0; i < segments; i++)
        {
            uint a0 = (uint)(i * 2);
            uint b0 = a0 + 1;
            uint a1 = a0 + 2;
            uint b1 = a0 + 3;
            int t = i * 6;
            indices[t] = a0;
            indices[t + 1] = a1;
            indices[t + 2] = b0;
            indices[t + 3] = b0;
            indices[t + 4] = a1;
            indices[t + 5] = b1;
        }

        return new Mesh(vertices, indices);
    }
}
