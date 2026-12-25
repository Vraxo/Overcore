using System.Numerics;

namespace Overcore.Networking;

/// <summary>
/// One fixed camera: where it stands, which way it looks — yaw from +Z, pitch up positive, the controller's
/// convention — and its field of view.
/// </summary>
public readonly record struct LootopiaBenchmarkView(string Name, Vector3 Position, float Yaw, float Pitch,
    float FieldOfView)
{
    /// <summary>The direction the camera looks, unit length.</summary>
    public Vector3 Forward
    {
        get
        {
            float cosPitch = MathF.Cos(Pitch);
            return new Vector3(MathF.Sin(Yaw) * cosPitch, MathF.Sin(Pitch), MathF.Cos(Yaw) * cosPitch);
        }
    }

    /// <summary>The point the camera is aimed at, one unit ahead of it.</summary>
    public Vector3 Target => Position + Forward;
}

/// <summary>
/// The template's fixed benchmark cameras: the native stand-in for the three.js build's <c>?benchmark=meadow</c>
/// and friends, which a browser build reads from the URL and a native one gets from a key.
/// </summary>
/// <remarks>
/// <para>
/// A benchmark that measures whatever the player happened to be looking at is a measurement of the player. Two builds
/// compared that way differ by geometry, by materials, *and* by where somebody happened to stand — and the third term
/// is usually the largest. Fixing the camera, the field of view and the frame's content is what makes two numbers, or
/// two captures, comparable at all.
/// </para>
/// <para>
/// The five views are the island's own landmarks rather than a copy of the browser build's: its <c>village</c> and
/// <c>frost</c> are places this island does not have. Each one is chosen to put a different part of the frame under
/// load — meadow grass, snow-lit peaks, the ocean and sky, the storm wall's transparency, and a pickup's point light —
/// and every position is on the flat top inside the movement bound, so a view cannot be reproduced from inside a
/// mountain or off the edge of the world.
/// </para>
/// </remarks>
public static class LootopiaBenchmarkViews
{
    /// <summary>The field of view every view uses: the same 64° the browser build fixes, so frames line up.</summary>
    public const float FieldOfView = 64f;

    /// <summary>
    /// Every fixed camera, in the order the key cycles them. Left to right: the meadow and its grass, the snowy peaks
    /// across the water, the shore looking out to sea, the storm wall closing in, and the shield pickup's glow.
    /// </summary>
    public static IReadOnlyList<LootopiaBenchmarkView> All { get; } =
    [
        new("meadow", new Vector3(0.8f, 1.9f, -3.4f), Yaw: 0f, Pitch: 0.02f, FieldOfView),
        new("peaks", new Vector3(8f, 1.75f, -10f), Yaw: 2.24f, Pitch: 0.10f, FieldOfView),
        new("shore", new Vector3(58f, 1.7f, 16f), Yaw: 1.05f, Pitch: -0.03f, FieldOfView),
        new("storm", new Vector3(0f, 1.8f, 20f), Yaw: 0f, Pitch: 0.03f, FieldOfView),
        new("loot", new Vector3(24f, 1.8f, 14f), Yaw: 0.90f, Pitch: -0.05f, FieldOfView),
    ];

    /// <summary>The view a benchmark runs in when nothing else was chosen.</summary>
    public static LootopiaBenchmarkView Default => All[0];

    /// <summary>Finds a view by name, ignoring case. False for an unknown name, which the caller treats as "no view".</summary>
    public static bool TryGet(string? name, out LootopiaBenchmarkView view)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            foreach (LootopiaBenchmarkView candidate in All)
            {
                if (string.Equals(candidate.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    view = candidate;
                    return true;
                }
            }
        }

        view = default;
        return false;
    }

    /// <summary>
    /// The view after <paramref name="current"/>, wrapping to <c>null</c> after the last one — a key that cycles the
    /// fixed cameras and then hands the camera back to the player, which is what a comparison needs to be able to leave.
    /// </summary>
    public static string? Next(string? current)
    {
        if (string.IsNullOrWhiteSpace(current))
        {
            return All[0].Name;
        }

        for (int i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i].Name, current.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return i + 1 < All.Count ? All[i + 1].Name : null;
            }
        }

        return All[0].Name;
    }
}
