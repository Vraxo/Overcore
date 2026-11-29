using Overcore.Components;
using System.Numerics;

namespace Overcore.Rendering.Shadows;

/// <summary>Perspective views and receiver data for one point or spot light's local shadow map.</summary>
public sealed record LocalShadowLight(
    Light Light,
    LightType Type,
    int LightIndex,
    int FirstLayer,
    int FaceCount,
    Matrix4x4[] ViewProjections,
    Vector3 Position,
    Vector3 Direction,
    float Range,
    float Strength,
    float Bias,
    float NormalBias,
    ShadowType ShadowType);
