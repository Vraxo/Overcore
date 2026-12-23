using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// Combat visuals: the player's own fire (<see cref="LootopiaMatch.Fired"/>) and other players' shots become
/// Lootopia's 70 ms muzzle flash (a small warm sphere) plus tracer ribbon (0xffd868 at half opacity). Other
/// players' tracers run the full 12 m, since a snapshot does not say what they hit.
/// </summary>
public class LootopiaEffects : Script
{
    /// <summary>Flash/tracer lifetime in seconds (Lootopia: 70 ms).</summary>
    [Range(0.01f, 1f, 0.005f)]
    public float LifetimeSeconds { get; set; } = 0.07f;

    /// <summary>Rifle tracer full width in metres (Lootopia's are 1 px lines; ribbons need body).</summary>
    [Range(0.005f, 0.5f, 0.005f)]
    public float RifleTracerWidth { get; set; } = 0.03f;

    /// <summary>Shotgun tracer full width in metres.</summary>
    [Range(0.005f, 0.5f, 0.005f)]
    public float ShotgunTracerWidth { get; set; } = 0.06f;

    /// <summary>Hard cap on concurrent transient effects (remote spam guard).</summary>
    public int MaxLiveEffects { get; set; } = 128;

    private static readonly Mesh s_flashMesh = Mesh.CreateSphere(0.12f, radialSegments: 6, heightSegments: 6);

    private static readonly Material s_flashMaterial = new(null, string.Empty)
    {
        BaseColorFactor = new Vector4(1f, 0xEA / 255f, 0xB0 / 255f, 1f),
        EmissiveColor = new Vector3(1f, 0xEA / 255f, 0xB0 / 255f),
        EmissiveStrength = 1.5f,
    };

    private static readonly Material s_tracerMaterial = new(null, string.Empty)
    {
        BaseColorFactor = Vector4.One,
        AlphaMode = MaterialAlphaMode.Blend,
        DoubleSided = true,
        RoughnessFactor = 1f,
    };

    private static readonly Vector4 s_tracerColor = new(1f, 0xD8 / 255f, 0x68 / 255f, 0.5f);

    private LootopiaMatch? _match;
    private readonly List<float> _expiries = [];
    private float _clock;

    /// <summary>The match whose local shots to draw. Setting subscribes immediately.</summary>
    public LootopiaMatch? Match
    {
        get => _match;
        set
        {
            if (_match is not null)
            {
                _match.Fired -= OnLocalShot;
            }

            _match = value;
            if (_match is not null)
            {
                _match.Fired += OnLocalShot;
            }
        }
    }

    public override void OnDestroy()
    {
        Match = null;
        base.OnDestroy();
    }

    public override void Update(float deltaTime)
    {
        _clock += deltaTime;
        _expiries.RemoveAll(expiry => expiry <= _clock);
    }

    /// <summary>Draws another player's shot.</summary>
    public void ShowRemoteShot(Vector3 origin, Vector3 direction, int weapon) =>
        Spawn(origin, direction, 12f, weapon);

    private void OnLocalShot(LootopiaShotInfo info) =>
        Spawn(info.MuzzlePosition, info.Direction, info.BeamLength, info.Weapon);

    private void Spawn(Vector3 origin, Vector3 direction, float beamLength, int weapon)
    {
        Scene? scene = GameObject?.scene;
        if (scene is null || _expiries.Count >= MaxLiveEffects)
        {
            return;
        }

        float width = weapon == 1 ? ShotgunTracerWidth : RifleTracerWidth;
        Vector3 end = origin + (direction * beamLength);
        Vector3 cameraPosition = scene.MainCamera?.GameObject?.Transform.WorldPosition
            ?? (origin - (direction * 8f));

        GameObject tracer = new("Tracer");
        tracer.AddComponent(new MeshRenderer
        {
            Mesh = LineBeam.BuildRibbon([origin, end], width, cameraPosition, s_tracerColor),
            MeshName = string.Empty,
            Material = s_tracerMaterial,
            CastShadows = ShadowCastingMode.Off,
        });
        scene.AddGameObject(tracer);
        GameObject.Destroy(tracer, LifetimeSeconds);
        _expiries.Add(_clock + LifetimeSeconds);

        GameObject flash = new("MuzzleFlash");
        flash.AddComponent(new MeshRenderer
        {
            Mesh = s_flashMesh,
            MeshName = string.Empty,
            Material = s_flashMaterial,
            CastShadows = ShadowCastingMode.Off,
        });
        flash.Transform.WorldPosition = origin;
        scene.AddGameObject(flash);
        GameObject.Destroy(flash, LifetimeSeconds);
        _expiries.Add(_clock + LifetimeSeconds);
    }
}
