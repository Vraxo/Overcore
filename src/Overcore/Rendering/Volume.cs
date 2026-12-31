using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>Tone-mapping curve the uber composite applies (docs/render-pipeline.md §4.5). Reinhard is the
/// historic default: existing scenes reproduce their current frame until a <see cref="Volume"/> opts in.</summary>
public enum TonemapperMode
{
    /// <summary><c>x / (1 + x)</c> — today's curve, unchanged.</summary>
    Reinhard,
    /// <summary>ACES filmic (Narkowicz fit).</summary>
    Aces,
    /// <summary>AgX — log-mapped sigmoid approximation (see the composite shaders' note).</summary>
    AgX,
    /// <summary>No curve: linear clamped after exposure. For pipelines that grade entirely in the LUT.</summary>
    None,
}

/// <summary>
/// The scene's finish as data (docs/render-pipeline.md §4.5): tonemapper, exposure, bloom knobs, grading
/// (LUT + saturation/contrast/gain) and vignette/grain/chromatic aberration for the uber composite.
/// Like <see cref="SceneFog"/> and <see cref="Shadows"/>, the first-enabled-wins rule applies at scene scope
/// in v1 — blending across volumes is <see cref="VolumeStack"/>'s pure maths, exercised by tests and ready
/// for trigger volumes later; drivers currently resolve one volume at weight 1.
/// </summary>
/// <remarks>
/// Every effect is an override pair: the <c>*Override</c> flag says this volume speaks for that property,
/// the value is what it speaks. Unflagged properties take the next volume down, then today's constants —
/// which is what makes a Volume that sets only exposure unable to disturb bloom, and vice versa.
/// </remarks>
public class Volume : Component
{
    /// <summary>Whether <see cref="Tonemapper"/> overrides the default curve.</summary>
    public bool TonemapperOverride { get; set; }

    /// <summary>Tone curve. Default <see cref="TonemapperMode.Reinhard"/> (today's picture).</summary>
    public TonemapperMode Tonemapper { get; set; } = TonemapperMode.Reinhard;

    /// <summary>Whether <see cref="Exposure"/> overrides the frame's exposure (Engine.Exposure fallback).</summary>
    public bool ExposureOverride { get; set; }

    /// <summary>Exposure multiplier. Only consulted when <see cref="ExposureOverride"/> is set.</summary>
    [Range(0f, 10f, 0.01f)]
    public float Exposure { get; set; } = 1f;

    /// <summary>Whether <see cref="BloomThreshold"/> overrides the bright-pass threshold.</summary>
    public bool BloomThresholdOverride { get; set; }

    /// <summary>Bright-pass threshold: HDR above this blooms. Today's constant is 1.1.</summary>
    [Range(0f, 10f, 0.01f)]
    public float BloomThreshold { get; set; } = 1.1f;

    /// <summary>Whether <see cref="BloomIntensity"/> overrides the bloom add strength.</summary>
    public bool BloomIntensityOverride { get; set; }

    /// <summary>Bloom add multiplier. Default 1 (today's additive strength).</summary>
    [Range(0f, 5f, 0.01f)]
    public float BloomIntensity { get; set; } = 1f;

    /// <summary>
    /// Whether <see cref="Vibrance"/> overrides. Vibrance stretches saturation where a colour is
    /// unsaturated and leaves already-saturated colours alone — the display-referred grade's
    /// "vivid but not sunburnt" knob, on top of the plain <see cref="Saturation"/> multiplier.
    /// </summary>
    public bool VibranceOverride { get; set; }

    /// <summary>Vibrance amount: 0 leaves saturation as-is, 0.42 is Lootopia's grade. Default 0.</summary>
    [Range(-1f, 2f, 0.01f)]
    public float Vibrance { get; set; }

    /// <summary>
    /// Whether the split-tone pair overrides: <see cref="ShadowTint"/> multiplied into the shadows and
    /// <see cref="HighlightTint"/> into the highlights, blended by display luma (cool shadows against
    /// warm highlights and the like). White tints are the identity.
    /// </summary>
    public bool SplitToneOverride { get; set; }

    /// <summary>Per-channel tint multiplied into shadow values. Default white (no tint).</summary>
    [ColorUsage]
    public Vector3 ShadowTint { get; set; } = Vector3.One;

    /// <summary>Per-channel tint multiplied into highlight values. Default white (no tint).</summary>
    [ColorUsage]
    public Vector3 HighlightTint { get; set; } = Vector3.One;

    /// <summary>
    /// Whether <see cref="Sharpness"/> overrides: the contrast-adaptive sharpening (CAS) the composite
    /// applies to the linear image before tone mapping — it backs off where contrast is already high,
    /// so it restores the edge the upscale softened without haloing the ones that were never lost.
    /// </summary>
    public bool SharpnessOverride { get; set; }

    /// <summary>Sharpening strength, 0 (off) to 1. Lootopia's post uses 0.34. Default 0.</summary>
    [Range(0f, 1f, 0.01f)]
    public float Sharpness { get; set; }

    /// <summary>Whether <see cref="Saturation"/> overrides.</summary>
    public bool SaturationOverride { get; set; }

    /// <summary>Saturation multiplier around luma. Default 1 (unchanged).</summary>
    [Range(0f, 3f, 0.01f)]
    public float Saturation { get; set; } = 1f;

    /// <summary>Whether <see cref="Contrast"/> overrides.</summary>
    public bool ContrastOverride { get; set; }

    /// <summary>Contrast around mid grey. Default 1 (unchanged).</summary>
    [Range(0f, 3f, 0.01f)]
    public float Contrast { get; set; } = 1f;

    /// <summary>Whether <see cref="Gain"/> overrides.</summary>
    public bool GainOverride { get; set; }

    /// <summary>Per-channel gain (tint). Default white.</summary>
    [ColorUsage]
    public Vector3 Gain { get; set; } = Vector3.One;

    /// <summary>Whether <see cref="LutTextureName"/>/<see cref="LutIntensity"/> override.</summary>
    public bool LutOverride { get; set; }

    /// <summary>3D LUT asset name, strip layout (slices along the texture's width), or null for none.</summary>
    public string? LutTextureName { get; set; }

    /// <summary>How strongly the LUT replaces the graded colour (0 = bypass, 1 = full LUT).</summary>
    [Range(0f, 1f, 0.01f)]
    public float LutIntensity { get; set; } = 1f;

    /// <summary>Whether the vignette pair overrides.</summary>
    public bool VignetteOverride { get; set; }

    /// <summary>Vignette strength (0 = off, the default).</summary>
    [Range(0f, 1f, 0.01f)]
    public float VignetteIntensity { get; set; }

    /// <summary>Vignette edge softness (0 = hard edge at the corners' falloff start, 1 = gentle).</summary>
    [Range(0f, 1f, 0.01f)]
    public float VignetteSmoothness { get; set; } = 0.4f;

    /// <summary>Whether <see cref="GrainIntensity"/> overrides.</summary>
    public bool GrainOverride { get; set; }

    /// <summary>Film grain amplitude (0 = off, the default). Animated by time.</summary>
    [Range(0f, 1f, 0.005f)]
    public float GrainIntensity { get; set; }

    /// <summary>Whether <see cref="ChromaticAberration"/> overrides.</summary>
    public bool ChromaticAberrationOverride { get; set; }

    /// <summary>Radial RGB split as a UV fraction at the corners (0 = off, the default).</summary>
    [Range(0f, 0.05f, 0.001f)]
    public float ChromaticAberration { get; set; }

    /// <summary>Whether <see cref="AmbientOcclusion"/> overrides.</summary>
    public bool AmbientOcclusionOverride { get; set; }

    /// <summary>
    /// Screen-space ambient occlusion strength from the §4.4 prepass (0 = off, the default — no pass runs).
    /// 1 is the full hemisphere-sample occlusion; values between blend toward the unoccluded colour.
    /// </summary>
    [Range(0f, 1f, 0.01f)]
    public float AmbientOcclusion { get; set; }

    /// <summary>Whether <see cref="DepthOfField"/> (a switch, top volume wins like the tonemapper) overrides.</summary>
    public bool DepthOfFieldOverride { get; set; }

    /// <summary>Depth-of-field gather from the prepass depth. Off by default; enabling it adds the DOF graph node.</summary>
    public bool DepthOfField { get; set; }

    /// <summary>Whether <see cref="FocusDistance"/> overrides.</summary>
    public bool FocusDistanceOverride { get; set; }

    /// <summary>Focus plane distance from the camera, in metres (the depth the DOF gather holds sharp).</summary>
    [Range(0.1f, 1000f, 0.1f)]
    public float FocusDistance { get; set; } = 10f;

    /// <summary>Whether <see cref="Aperture"/> overrides.</summary>
    public bool ApertureOverride { get; set; }

    /// <summary>Circle-of-confusion gain: 0 sharp everywhere, ~0.5 a gentle lens, 2 a wide-open miniature look.</summary>
    [Range(0f, 2f, 0.01f)]
    public float Aperture { get; set; } = 0.5f;

    /// <summary>
    /// The scene's volume, Shadows-style: the first enabled <see cref="Volume"/> on an active object, or null
    /// when the scene has none (the drivers then reproduce today's constants exactly).
    /// </summary>
    public static Volume? ResolveActive(IEnumerable<GameObject>? gameObjects)
    {
        if (gameObjects is null)
        {
            return null;
        }

        foreach (GameObject gameObject in gameObjects)
        {
            if (!gameObject.ActiveInHierarchy)
            {
                continue;
            }

            foreach (Volume candidate in gameObject.GetComponents<Volume>())
            {
                if (candidate.Enabled)
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}

/// <summary>
/// The uber composite's resolved settings for one frame: every knob final-picture, defaults reproducing
/// today's finish (Reinhard, threshold 1.1, exposure from the frame, no grading/LUT/vignette/grain/CA).
/// Drivers build this through <see cref="VolumeStack"/>; backends upload it to their composite shaders.
/// </summary>
/// <param name="Tonemapper">Tone curve.</param>
/// <param name="Exposure">Exposure multiplier (already resolved against the frame fallback).</param>
/// <param name="BloomThreshold">Bright-pass threshold.</param>
/// <param name="BloomIntensity">Bloom add multiplier.</param>
/// <param name="Saturation">Saturation around luma.</param>
/// <param name="Contrast">Contrast around mid grey.</param>
/// <param name="Gain">Per-channel gain.</param>
/// <param name="LutTextureName">LUT asset name, or null for none (identity).</param>
/// <param name="LutIntensity">LUT blend 0..1.</param>
/// <param name="LutSize">LUT cube edge in slices; resolved by the driver from the loaded texture.</param>
/// <param name="VignetteIntensity">Vignette strength.</param>
/// <param name="VignetteSmoothness">Vignette edge softness.</param>
/// <param name="GrainIntensity">Film grain amplitude.</param>
/// <param name="GrainTime">Seconds for grain animation (driver-supplied clock).</param>
/// <param name="ChromaticAberration">Radial RGB split (UV fraction).</param>
/// <param name="AmbientOcclusion">GTAO strength (0 = the GTAO node does not exist this frame).</param>
/// <param name="DepthOfField">Whether the DOF node exists this frame (top-volume switch, not blended).</param>
/// <param name="FocusDistance">DOF focus plane, metres from the camera.</param>
/// <param name="Aperture">DOF circle-of-confusion gain.</param>
/// <param name="Vibrance">Saturation stretch that fades out on already-saturated colours (0 = off).</param>
/// <param name="Sharpness">Contrast-adaptive sharpening strength on the linear image (0 = off).</param>
/// <param name="ShadowTint">Split-tone multiplier for shadow values; resolved settings always carry a value (white = none).</param>
/// <param name="HighlightTint">Split-tone multiplier for highlight values; resolved settings always carry a value (white = none).</param>
public readonly record struct UberSettings(
    TonemapperMode Tonemapper,
    float Exposure,
    float BloomThreshold,
    float BloomIntensity,
    float Saturation,
    float Contrast,
    Vector3 Gain,
    string? LutTextureName,
    float LutIntensity,
    float LutSize,
    float VignetteIntensity,
    float VignetteSmoothness,
    float GrainIntensity,
    float GrainTime,
    float ChromaticAberration,
    float AmbientOcclusion,
    bool DepthOfField,
    float FocusDistance,
    float Aperture,
    float Vibrance = 0f,
    float Sharpness = 0f,
    Vector3? ShadowTint = null,
    Vector3? HighlightTint = null)
{
    /// <summary>Today's finish at the given frame exposure: the compatibility default §4.5 promises.</summary>
    public static UberSettings Default(float exposure = 1f, float grainTime = 0f) => new(
        TonemapperMode.Reinhard,
        exposure,
        BloomThreshold: 1.1f,
        BloomIntensity: 1f,
        Saturation: 1f,
        Contrast: 1f,
        Gain: Vector3.One,
        LutTextureName: null,
        LutIntensity: 0f,
        LutSize: 32f,
        VignetteIntensity: 0f,
        VignetteSmoothness: 0.4f,
        GrainIntensity: 0f,
        GrainTime: grainTime,
        ChromaticAberration: 0f,
        AmbientOcclusion: 0f,
        DepthOfField: false,
        FocusDistance: 10f,
        Aperture: 0.5f,
        Vibrance: 0f,
        Sharpness: 0f,
        ShadowTint: Vector3.One,
        HighlightTint: Vector3.One);

    /// <summary>Whether a LUT is in play at all (name present and intensity above zero).</summary>
    public bool HasLut => LutTextureName is not null && LutIntensity > 0f;
}

/// <summary>One volume's place in a stack: the volume and its blend weight (0..1, clamped in evaluation).</summary>
/// <param name="Volume">The volume.</param>
/// <param name="Weight">Blend weight toward this volume's overrides.</param>
public readonly record struct VolumeBlend(Volume Volume, float Weight);

/// <summary>
/// The blending maths §4.5 keeps testable in isolation, ready for trigger volumes: a stack ordered
/// lowest→highest priority blends each overridden property toward the volume's value by its weight,
/// starting from today's defaults (exposure from the frame fallback). A property no volume overrides
/// keeps the lower value, then the default — the §10 pin. Non-lerpable choices (tonemapper, which LUT)
/// take the highest-priority volume that overrides them; their weight does not apply.
/// </summary>
public static class VolumeStack
{
    /// <summary>Evaluates a stack (lowest priority first) into one frame's uber settings.</summary>
    /// <param name="stack">Volumes bottom→top with weights.</param>
    /// <param name="fallbackExposure">The frame's exposure (Engine.Exposure) when no volume overrides it.</param>
    /// <param name="grainTime">Seconds for grain animation.</param>
    public static UberSettings Evaluate(IReadOnlyList<VolumeBlend> stack, float fallbackExposure, float grainTime)
    {
        ArgumentNullException.ThrowIfNull(stack);

        UberSettings result = UberSettings.Default(fallbackExposure, grainTime);
        foreach (VolumeBlend blend in stack)
        {
            Volume volume = blend.Volume;
            float w = Math.Clamp(blend.Weight, 0f, 1f);
            if (w <= 0f && !volume.TonemapperOverride && !volume.LutOverride && !volume.DepthOfFieldOverride)
            {
                continue;
            }

            if (volume.TonemapperOverride)
            {
                result = result with { Tonemapper = volume.Tonemapper };
            }

            if (volume.DepthOfFieldOverride)
            {
                result = result with { DepthOfField = volume.DepthOfField };
            }

            if (volume.LutOverride)
            {
                result = result with
                {
                    LutTextureName = volume.LutTextureName,
                    LutIntensity = Lerp(result.LutIntensity, volume.LutIntensity, w),
                };
            }

            if (!volume.ExposureOverride && !volume.BloomThresholdOverride && !volume.BloomIntensityOverride
                && !volume.SaturationOverride && !volume.ContrastOverride && !volume.GainOverride
                && !volume.VignetteOverride && !volume.GrainOverride && !volume.ChromaticAberrationOverride
                && !volume.AmbientOcclusionOverride && !volume.FocusDistanceOverride && !volume.ApertureOverride
                && !volume.VibranceOverride && !volume.SharpnessOverride && !volume.SplitToneOverride)
            {
                continue;
            }

            result = result with
            {
                Exposure = volume.ExposureOverride ? Lerp(result.Exposure, volume.Exposure, w) : result.Exposure,
                BloomThreshold = volume.BloomThresholdOverride ? Lerp(result.BloomThreshold, volume.BloomThreshold, w) : result.BloomThreshold,
                BloomIntensity = volume.BloomIntensityOverride ? Lerp(result.BloomIntensity, volume.BloomIntensity, w) : result.BloomIntensity,
                Saturation = volume.SaturationOverride ? Lerp(result.Saturation, volume.Saturation, w) : result.Saturation,
                Contrast = volume.ContrastOverride ? Lerp(result.Contrast, volume.Contrast, w) : result.Contrast,
                Gain = volume.GainOverride ? Vector3.Lerp(result.Gain, volume.Gain, w) : result.Gain,
                VignetteIntensity = volume.VignetteOverride ? Lerp(result.VignetteIntensity, volume.VignetteIntensity, w) : result.VignetteIntensity,
                VignetteSmoothness = volume.VignetteOverride ? Lerp(result.VignetteSmoothness, volume.VignetteSmoothness, w) : result.VignetteSmoothness,
                GrainIntensity = volume.GrainOverride ? Lerp(result.GrainIntensity, volume.GrainIntensity, w) : result.GrainIntensity,
                ChromaticAberration = volume.ChromaticAberrationOverride ? Lerp(result.ChromaticAberration, volume.ChromaticAberration, w) : result.ChromaticAberration,
                AmbientOcclusion = volume.AmbientOcclusionOverride ? Lerp(result.AmbientOcclusion, volume.AmbientOcclusion, w) : result.AmbientOcclusion,
                FocusDistance = volume.FocusDistanceOverride ? Lerp(result.FocusDistance, volume.FocusDistance, w) : result.FocusDistance,
                Aperture = volume.ApertureOverride ? Lerp(result.Aperture, volume.Aperture, w) : result.Aperture,
                Vibrance = volume.VibranceOverride ? Lerp(result.Vibrance, volume.Vibrance, w) : result.Vibrance,
                Sharpness = volume.SharpnessOverride ? Lerp(result.Sharpness, volume.Sharpness, w) : result.Sharpness,
                ShadowTint = volume.SplitToneOverride
                    ? Vector3.Lerp(result.ShadowTint ?? Vector3.One, volume.ShadowTint, w)
                    : result.ShadowTint,
                HighlightTint = volume.SplitToneOverride
                    ? Vector3.Lerp(result.HighlightTint ?? Vector3.One, volume.HighlightTint, w)
                    : result.HighlightTint,
            };
        }

        return result;
    }

    /// <summary>
    /// The v1 driver resolution: the scene's active volume (first-enabled-wins) at full weight, or today's
    /// defaults when the scene has none.
    /// </summary>
    public static UberSettings ResolveForScene(
        IEnumerable<GameObject>? gameObjects, float fallbackExposure, float grainTime)
        => Volume.ResolveActive(gameObjects) is { } volume
            ? Evaluate([new VolumeBlend(volume, 1f)], fallbackExposure, grainTime)
            : UberSettings.Default(fallbackExposure, grainTime);

    private static float Lerp(float from, float to, float w) => from + (to - from) * w;
}
