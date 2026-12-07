using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

public enum LightType
{
    Directional,
    Point,
    Spot
}

/// <summary>How a light casts a shadow. <see cref="Soft"/> is the one that reads as a shadow rather than an edge.</summary>
public enum ShadowType
{
    /// <summary>Nothing occludes this light. It still receives other lights' shadows.</summary>
    None,

    /// <summary>A single depth comparison: a crisp, stair-stepped edge.</summary>
    Hard,

    /// <summary>A weighted tap set around the fragment: a soft edge, and the default.</summary>
    Soft
}

/// <summary>How many texels a light's shadow map is on a side.</summary>
public enum ShadowResolution
{
    Low,
    Medium,
    High,
    VeryHigh
}

public class Light : Component
{
    public LightType Type { get; set; } = LightType.Directional;

    [ColorUsage]
    public Vector3 Color { get; set; } = Vector3.One;

    [Range(0f, float.MaxValue, 0.1f)]
    public float Intensity { get; set; } = 1.0f;

    [Range(0f, 1f, 0.01f)]
    public float AmbientStrength { get; set; } = 0.3f;

    [Range(0.1f, float.MaxValue, 0.1f)]
    public float Range { get; set; } = 50.0f;

    [Range(0f, 89f, 0.1f)]
    public float InnerConeAngle { get; set; } = 12.5f;

    [Range(0f, 89f, 0.1f)]
    public float OuterConeAngle { get; set; } = 17.5f;

    // ---------------------------------------------------------------- shadows

    /// <summary>
    /// How this light casts. The default is <see cref="ShadowType.Soft"/> on every light whatever its
    /// <see cref="Type"/>, so switching a light from point to directional does not silently leave it casting nothing.
    /// Directional lights use cascaded maps; point lights use six perspective faces; spot lights use one perspective map.
    /// </summary>
    public ShadowType Shadows { get; set; } = ShadowType.Soft;

    /// <summary>
    /// How dark the shadow is, where <c>0</c> is no shadow and <c>1</c> is black. A value below 1 is the stand-in for
    /// the bounce light a scene has and a real-time shadow map does not: it lets a little of the ambient through.
    /// </summary>
    [Range(0f, 1f, 0.01f)]
    public float ShadowStrength { get; set; } = 1f;

    /// <summary>
    /// Constant depth bias, in light-space units, before the slope term. Too little is acne; too much detaches a
    /// shadow from the feet of the thing casting it.
    /// </summary>
    [Range(0f, 0.2f, 0.001f)]
    public float ShadowBias { get; set; } = 0.02f;

    /// <summary>
    /// The normal offset, in shadow-map texels, applied to a receiver's world position before it is projected. This is
    /// the bias that fixes acne on a curved surface without darkening the contact point.
    /// </summary>
    [Range(0f, 4f, 0.01f)]
    public float ShadowNormalBias { get; set; } = 0.4f;

    /// <summary>Depth in front of the camera inside which no shadow is sampled, in world units.</summary>
    [Range(0f, 10f, 0.01f)]
    public float ShadowNearPlane { get; set; } = 0.2f;

    /// <summary>
    /// This light's shadow-map size. The one setting that decides it: the scene's <c>Shadows</c> component has no
    /// resolution of its own, because a map belongs to the light that casts into it, and a scene-level value that only
    /// the one directional light ever read would be a setting with a single reader. <c>ShadowFrame.Build</c> takes an
    /// explicit override for tests, which is not a scene feature.
    /// </summary>
    public ShadowResolution ShadowResolution { get; set; } = ShadowResolution.High;

    /// <summary>
    /// The layers this light affects, Unity's <c>Light.cullingMask</c>: a bit set means the light lights that layer,
    /// and <see cref="LayerMask.Everything"/> — the default — lights all 32.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the mask the colour pass applies when it gathers the frame's lights, and the mask the shadow pass
    /// applies when it gathers casters: a light that does not see a layer casts no shadow from it, the same two rules
    /// Unity applies. It closes the gap <c>docs/shadows.md</c> §2.1 left open — the document says the field is
    /// "deliberately not on this list" because <see cref="Light"/> had no mask; this is that mask.
    /// </para>
    /// <para>
    /// It does not multiply with the light's <c>Intensity</c> or anything else: a light either reaches a layer or it
    /// does not. The colour pass loops over the layers the camera draws and drops a light that reaches none of them,
    /// which is why a single <see cref="LayerMask"/> is enough and no per-layer intensity table exists.
    /// </para>
    /// </remarks>
    public LayerMask CullingMask { get; set; } = LayerMask.Everything;

    /// <summary>Whether this light contributes to static lightmaps. Disable to keep it realtime-only.</summary>
    public bool ContributeToLightmap { get; set; } = true;

    /// <summary>Whether this light reaches an object on the given layer — Unity's
    /// <c>(light.cullingMask &amp; (1 &lt;&lt; layer)) != 0</c>.</summary>
    /// <param name="layer">A layer number.</param>
    public bool LightsLayer(int layer) => CullingMask.Contains(layer);
}
