using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>What a ground pickup grants: shotgun shells, or a shield potion.</summary>
public enum PickupKind
{
    Ammo,
    Shield,
}

/// <summary>
/// A Lootopia ground pickup — the bobbing, spinning, glowing drop (amber ammo, blue shield)
/// built from primitives: a faceted core, a flat ring, and a point light in the kind's
/// colour. Author it at the island's pickup spots (Lootopia puts ammo at (0, 6) and
/// (−30, −20), a shield potion at (29, 18)); <see cref="LootopiaMatch"/> owns collection
/// rules and resets every registered pickup at match start. Set <see cref="Kind"/> before
/// play — the visuals are built from it once.
/// </summary>
public class Pickup : Script
{
    /// <summary>Ammo-orange of the tactical shells (Lootopia <c>0xffc35e</c>).</summary>
    public static readonly Vector3 AmmoColor = new(0xFF / 255f, 0xC3 / 255f, 0x5E / 255f);

    /// <summary>Shield blue (Lootopia <c>0x63c9ff</c>).</summary>
    public static readonly Vector3 ShieldColor = new(0x63 / 255f, 0xc9 / 255f, 1f);

    public PickupKind Kind { get; set; } = PickupKind.Ammo;

    /// <summary>Whether it can be collected (and is drawn). Match start sets this back on.</summary>
    public bool Available { get; private set; } = true;

    /// <summary>The pickup's world position (its bobbing transform), for distance tests.</summary>
    public Vector3 WorldPosition => GameObject?.Transform.WorldPosition ?? Vector3.Zero;

    private float _baseLocalY;
    private float _phase;
    private float _clock;
    private bool _built;
    private readonly List<GameObject> _visuals = [];

    public override void Start()
    {
        base.Start();
        BuildVisuals();
        _baseLocalY = Transform.Position.Y;
        _phase = Random.Shared.NextSingle() * MathF.Tau;
    }

    public override void Update(float deltaTime)
    {
        if (!_built || !Available)
        {
            return;
        }

        _clock += deltaTime;
        Vector3 position = Transform.Position;
        position.Y = _baseLocalY + (MathF.Sin((_clock + _phase) * 2.2f) * 0.12f);
        Transform.Position = position;
        Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f * deltaTime) * Transform.Rotation;
    }

    /// <summary>Shows or hides the drop and its light (collection, match reset).</summary>
    public void SetAvailable(bool available)
    {
        Available = available;
        foreach (GameObject visual in _visuals)
        {
            visual.SetActive(available);
        }
    }

    private void BuildVisuals()
    {
        if (_built || GameObject is null)
        {
            return;
        }

        _built = true;
        Vector3 color = Kind == PickupKind.Ammo ? AmmoColor : ShieldColor;
        var color4 = new Vector4(color, 1f);

        GameObject core = new("Core");
        core.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateSphere(0.34f, radialSegments: 10, heightSegments: 7),
            MeshName = string.Empty,
            Material = new Material(null, string.Empty)
            {
                BaseColorFactor = color4,
                MetallicFactor = 0.3f,
                RoughnessFactor = 0.28f,
                EmissiveColor = color,
                EmissiveStrength = 0.42f,
            },
        });
        core.Transform.Parent = Transform;
        _visuals.Add(core);

        GameObject ring = new("Ring");
        ring.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateTorus(0.56f, 0.035f, tubularSegments: 24, radialSegments: 6),
            MeshName = string.Empty,
            Material = new Material(null, string.Empty)
            {
                BaseColorFactor = new Vector4(color, 0.8f),
                AlphaMode = MaterialAlphaMode.Blend,
                DoubleSided = true,
            },
        });
        ring.Transform.Parent = Transform;
        _visuals.Add(ring);

        GameObject lightObject = new("Glow");
        lightObject.AddComponent(new Light
        {
            Type = LightType.Point,
            Color = color,
            Intensity = 1.6f,
            Range = 5f,
            Shadows = ShadowType.None,
        });
        lightObject.Transform.Parent = Transform;
        _visuals.Add(lightObject);
    }
}
