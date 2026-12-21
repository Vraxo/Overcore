using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>How scene fog thickens with distance: <see cref="ExponentialSquared"/> is Lootopia's FogExp2.</summary>
public enum FogMode
{
    /// <summary><c>1 − exp(−(density·depth)²)</c> — soft near the camera, then a wall. Lootopia's match fog.</summary>
    ExponentialSquared,

    /// <summary><c>1 − exp(−density·depth)</c> — a steadier ramp than squared.</summary>
    Exponential,

    /// <summary>Nothing before <see cref="SceneFog.StartDistance"/>, full fog at <see cref="SceneFog.EndDistance"/>.</summary>
    Linear,
}

/// <summary>
/// Distance fog for the scene — the atmosphere Lootopia ships its island in (pale blue
/// exponential-squared at density 0.0038 in a match; near-black at 0.028 in the lobby). Like the
/// skybox, the first enabled one found in the scene is the scene's fog; disabling the component
/// (or having none) turns fog off entirely. Both render backends fold it into the lit materials'
/// final colour by camera distance; the skybox itself is drawn unfogged behind everything.
/// </summary>
public class SceneFog : Component
{
    /// <summary>The colour distant fragments blend toward. Lootopia's match sky, 0xaadcf2.</summary>
    [ColorUsage]
    public Vector3 Color { get; set; } = new(0xAA / 255f, 0xDC / 255f, 0xF2 / 255f);

    public FogMode Mode { get; set; } = FogMode.ExponentialSquared;

    /// <summary>Thickness for the exponential modes. Lootopia's match density is 0.0038.</summary>
    [Range(0f, 1f, 0.0001f)]
    public float Density { get; set; } = 0.0038f;

    /// <summary>Linear mode: fog begins at this distance from the camera.</summary>
    [Range(0f, float.MaxValue, 0.1f)]
    public float StartDistance { get; set; } = 10f;

    /// <summary>Linear mode: fog is total at this distance from the camera.</summary>
    [Range(0f, float.MaxValue, 0.1f)]
    public float EndDistance { get; set; } = 100f;

    /// <summary>
    /// The fog factor at a camera distance: 0 clear, 1 fully fogged. Negative depths read as at
    /// the camera. This is the CPU mirror of the shader curve both backends evaluate.
    /// </summary>
    public float FactorAt(float depth)
    {
        depth = MathF.Max(depth, 0f);
        return Mode switch
        {
            FogMode.ExponentialSquared => 1f - MathF.Exp(-Density * Density * depth * depth),
            FogMode.Exponential => 1f - MathF.Exp(-Density * depth),
            FogMode.Linear => EndDistance > StartDistance
                ? Math.Clamp((depth - StartDistance) / (EndDistance - StartDistance), 0f, 1f)
                : (depth >= EndDistance ? 1f : 0f),
            _ => 0f,
        };
    }

    /// <summary>Blends a colour toward <see cref="Color"/> by the fog factor at <paramref name="depth"/>.</summary>
    public Vector3 Blend(Vector3 color, float depth) =>
        Vector3.Lerp(color, Color, Math.Clamp(FactorAt(depth), 0f, 1f));
}
