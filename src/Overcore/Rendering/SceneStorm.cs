using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// The storm volume: the atmosphere outside a shrinking circular eye, rebuilt from Lootopia's
/// <c>stormFog.ts</c> as a scene-level effect both lit backends apply after ordinary fog. Inside the
/// eye nothing changes; looking out of it, the air itself turns — an overcast that desaturates and
/// dims what stands in the storm, a violet murk that thickens with the length of view ray spent
/// outside the circle, and a charged crackling line where the wall meets the ground. Like
/// <see cref="SceneFog"/>, the first enabled one found in the scene is the scene's storm; disabling
/// it (or having none, or an <see cref="EyeRadius"/> of 0) turns the volume off entirely.
/// </summary>
/// <remarks>
/// The numbers are Lootopia's match storm by default: haze 0.0045/m ramping to at most 0.6 of the
/// storm colour, in the violet <c>(0.10, 0.09, 0.27)</c>. <see cref="ApplyStorm"/> is the CPU mirror
/// of the shader curve, so a test (or a gameplay read of "is this pixel inside the murk") can ask
/// the same question the framebuffer answered.
/// </remarks>
public class SceneStorm : Component
{
    /// <summary>World-space centre of the eye on the XZ plane. Lootopia's island centre.</summary>
    public Vector2 Center { get; set; } = Vector2.Zero;

    /// <summary>Radius of the clear eye in metres. Zero disables the storm, as in Lootopia.</summary>
    [Range(0f, 10000f, 0.1f)]
    public float EyeRadius { get; set; }

    /// <summary>How fast the murk thickens per metre of view ray outside the eye. Lootopia's is 0.0045.</summary>
    [Range(0f, 1f, 0.0001f)]
    public float Density { get; set; } = 0.0045f;

    /// <summary>How far the murk saturates toward <see cref="Color"/>, at most. Lootopia's is 0.6.</summary>
    [Range(0f, 1f, 0.01f)]
    public float MaxHaze { get; set; } = 0.6f;

    /// <summary>The storm's colour (linear), <c>(0.10, 0.09, 0.27)</c> in Lootopia.</summary>
    [ColorUsage]
    public Vector3 Color { get; set; } = new(0.10f, 0.09f, 0.27f);

    /// <summary>Whether the volume is doing anything this frame: enabled component, positive eye.</summary>
    public bool IsActive => Enabled && EyeRadius > 0f;

    /// <summary>
    /// The length of the view ray from <paramref name="from"/> along <paramref name="ray"/> (both XZ)
    /// that runs outside the eye circle — the exact integral the murk exponentiates. A ray that never
    /// leaves the eye returns 0; one starting outside returns its whole length.
    /// </summary>
    public static float StormPathLength(Vector2 from, Vector2 ray, Vector2 center, float radius)
    {
        Vector2 rel = from - center;
        float a = MathF.Max(Vector2.Dot(ray, ray), 1e-4f);
        float b = Vector2.Dot(rel, ray);
        float d = (b * b) - (a * (Vector2.Dot(rel, rel) - (radius * radius)));
        float inside = 0f;
        if (d > 0f)
        {
            float q = MathF.Sqrt(d);
            inside = MathF.Max(0f, MathF.Min(1f, (q - b) / a) - MathF.Max(0f, (-b - q) / a));
        }

        return ray.Length() * (1f - inside);
    }

    /// <summary>
    /// One fragment's storm: the overcast shade, the murk and the charged line, applied to
    /// <paramref name="color"/> as seen from <paramref name="cameraPosition"/> looking at
    /// <paramref name="fragmentPosition"/> at storm-clock <paramref name="time"/>. The CPU mirror of
    /// the fragment chunk both backends evaluate.
    /// </summary>
    public Vector3 ApplyStorm(Vector3 color, Vector3 cameraPosition, Vector3 fragmentPosition, float time)
    {
        if (!IsActive)
        {
            return color;
        }

        Vector2 ray = new(fragmentPosition.X - cameraPosition.X, fragmentPosition.Z - cameraPosition.Z);
        Vector2 at = new Vector2(fragmentPosition.X, fragmentPosition.Z) - Center;
        float past = at.Length() - EyeRadius;

        // Fully inside the eye, and the camera inside too: a ray can only exit the far wall, which
        // Lootopia still shades — the shortcut is only for the whole segment being comfortably in.
        Vector2 camRel = new Vector2(cameraPosition.X, cameraPosition.Z) - Center;
        if (past < -2.5f && Vector2.Dot(camRel, camRel) < EyeRadius * EyeRadius)
        {
            return color;
        }

        // Overcast: the sun does not reach what stands in the storm.
        float shade = Smoothstep(0f, 6f, past);
        float luma = DotLuma(color);
        Vector3 overcast = Vector3.Lerp(new Vector3(luma), color, 0.55f) * new Vector3(0.44f, 0.45f, 0.70f);
        color = Vector3.Lerp(color, overcast, shade * 0.85f);

        float path = StormPathLength(new Vector2(cameraPosition.X, cameraPosition.Z), ray, Center, EyeRadius);
        float murk = MaxHaze * (1f - MathF.Exp(-path * Density));
        color = Vector3.Lerp(color, Color, murk);

        // Charged line where the wall meets the ground and anything standing in it.
        float turn = MathF.Atan2(at.Y, at.X);
        float crackle = 0.72f + (0.28f * MathF.Sin((turn * 41f) + (time * 2.3f)) * MathF.Sin((turn * 97f) - (time * 3.7f)));
        float line = (MathF.Exp(-past * past * 26f) * 1.7f) + (MathF.Exp(-MathF.Abs(past) * 1.5f) * 0.36f);
        return color + (new Vector3(0.42f, 0.36f, 1.0f) * line * crackle);
    }

    private static float DotLuma(Vector3 color) =>
        (color.X * 0.2126f) + (color.Y * 0.7152f) + (color.Z * 0.0722f);

    private static float Smoothstep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }
}
