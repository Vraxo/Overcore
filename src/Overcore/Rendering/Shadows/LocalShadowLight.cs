using Overcore.Components;
using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>Perspective views and receiver data for one point or spot light's local shadow map.</summary>
/// <param name="Light">The light casting.</param>
/// <param name="Type">Point or spot.</param>
/// <param name="LightIndex">The light's index within its type, counted over every enabled light of that type; the identity the tiled table and the receivers match on.</param>
/// <param name="FirstSlot">This light's first face slot in the receivers' matrix/rect data, in atlas admission order.</param>
/// <param name="FaceCount">Six for a point light (cube faces), one for a spot.</param>
/// <param name="ViewProjections">One view-projection per face, in face order.</param>
/// <param name="Tiles">One atlas texel rect (x, y, w, h; origin bottom-left) per face, matching <paramref name="ViewProjections"/>.</param>
/// <param name="TileTexels">The square texel size every tile was negotiated to.</param>
/// <param name="Position">The light's world position.</param>
/// <param name="Direction">The light's normalized forward (the spot axis; unused for points).</param>
/// <param name="Range">The light's range, clamped positive.</param>
/// <param name="Strength">Shadow strength in [0, 1].</param>
/// <param name="Bias">World-units shadow bias.</param>
/// <param name="NormalBias">Normal offset bias, in texels of the light's tile.</param>
/// <param name="ShadowType">Hard or soft (PCF) sampling.</param>
public sealed record LocalShadowLight(
    Light Light,
    LightType Type,
    int LightIndex,
    int FirstSlot,
    int FaceCount,
    Matrix4x4[] ViewProjections,
    Vector4[] Tiles,
    int TileTexels,
    Vector3 Position,
    Vector3 Direction,
    float Range,
    float Strength,
    float Bias,
    float NormalBias,
    ShadowType ShadowType);
