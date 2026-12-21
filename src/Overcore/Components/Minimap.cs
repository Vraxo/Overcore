using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// A small-map HUD: positions coloured marker dots (and a storm ring) over a background
/// map graphic, driven by world-space positions the game feeds in each frame — the
/// UI-quads equivalent of Lootopia's canvas map. Author it on a UI object with a
/// <see cref="RectTransform"/> (<b>point anchors + fixed SizeDelta</b>: the component reads
/// its pixel size from there) and a background <see cref="Image"/> (an island texture, say);
/// markers are child graphic objects the component creates and moves. World +X maps right
/// and world +Z maps down-screen, exactly like Lootopia's map; the island's
/// <see cref="WorldRadius"/> spans the smaller rect dimension.
/// </summary>
/// <remarks>
/// Feed it from a game script: <see cref="SetMarker"/>/<see cref="RemoveMarker"/> for peers
/// and points of interest, <see cref="LocalPlayerWorld"/> for the centred self-dot, and
/// <see cref="StormCenter"/>/<see cref="StormRadius"/> for the storm. The storm ring is an
/// authored child graphic (a ring texture on an <see cref="Image"/>) named by
/// <see cref="StormRingChildName"/>; the component scales and moves it, and hides it while
/// <see cref="StormRadius"/> is negative. Markers outside the rect are hidden.
/// </remarks>
public class Minimap : Script
{
    /// <summary>World radius (metres) that spans half the map — Lootopia's island is 88 m.</summary>
    [Range(1f, float.MaxValue, 1f)]
    public float WorldRadius { get; set; } = 88f;

    /// <summary>Marker dot size in pixels.</summary>
    [Range(1f, 512f, 1f)]
    public float MarkerSize { get; set; } = 12f;

    /// <summary>Where the local player is, in world space. The self-dot is centred on it.</summary>
    public Vector3 LocalPlayerWorld { get; set; }

    /// <summary>Colour of the local player's dot.</summary>
    public Vector3 LocalPlayerColor { get; set; } = Vector3.One;

    /// <summary>Storm centre in world space.</summary>
    public Vector3 StormCenter { get; set; }

    /// <summary>Storm radius in metres; negative hides the ring (no storm).</summary>
    public float StormRadius { get; set; } = -1f;

    /// <summary>Name of the authored child graphic used as the storm ring.</summary>
    public string StormRingChildName { get; set; } = "Storm Ring";

    private sealed class Marker
    {
        public required RectTransform Rect;
        public required Image Image;
        public Vector3 World;
    }

    private readonly Dictionary<string, Marker> _markers = [];
    private Marker? _localMarker;

    /// <summary>Creates or moves the named marker (a peer, a loot crate, a drop point…).</summary>
    public void SetMarker(string id, Vector3 worldPosition, Vector3 color)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        Marker marker = GetOrCreate(id, _markers);
        marker.World = worldPosition;
        marker.Image.Color = color;
    }

    /// <summary>Removes a marker and its graphic.</summary>
    public void RemoveMarker(string id)
    {
        if (_markers.Remove(id, out Marker? marker))
        {
            DestroyMarkerObject(marker);
        }
    }

    /// <summary>Removes every gameplay marker (the local player's dot stays).</summary>
    public void ClearMarkers()
    {
        foreach (Marker marker in _markers.Values)
        {
            DestroyMarkerObject(marker);
        }

        _markers.Clear();
    }

    /// <summary>Pixels per world metre for a map rect of <paramref name="mapSizePx"/>.</summary>
    public static float PixelsPerMetre(Vector2 mapSizePx, float worldRadius)
    {
        float half = MathF.Min(mapSizePx.X, mapSizePx.Y) * 0.5f;
        return half > 0f && worldRadius > 0f ? half / worldRadius : 0f;
    }

    /// <summary>
    /// The marker's anchored offset from the map centre for a world position:
    /// +X right, +Z down-screen, the orientation Lootopia's map draws.
    /// </summary>
    public static Vector2 WorldToMapOffset(Vector3 world, float pixelsPerMetre) =>
        new(world.X * pixelsPerMetre, world.Z * pixelsPerMetre);

    public override void Update(float deltaTime)
    {
        if (GameObject?.GetComponent<RectTransform>() is not { } rect)
        {
            return;
        }

        Vector2 size = rect.SizeDelta;
        float scale = PixelsPerMetre(size, WorldRadius);

        _localMarker ??= CreateMarker();
        _localMarker.World = LocalPlayerWorld;
        _localMarker.Image.Color = LocalPlayerColor;
        Place(_localMarker, size, scale);

        foreach (Marker marker in _markers.Values)
        {
            Place(marker, size, scale);
        }

        LayoutStormRing(size, scale);
    }

    private void Place(Marker marker, Vector2 mapSize, float pixelsPerMetre)
    {
        Vector2 offset = WorldToMapOffset(marker.World, pixelsPerMetre);
        marker.Rect.AnchoredPosition = offset;
        marker.Rect.SizeDelta = new Vector2(MarkerSize, MarkerSize);

        bool inside = pixelsPerMetre > 0f
            && MathF.Abs(offset.X) <= mapSize.X * 0.5f
            && MathF.Abs(offset.Y) <= mapSize.Y * 0.5f;
        marker.Image.Enabled = inside;
    }

    private void LayoutStormRing(Vector2 mapSize, float pixelsPerMetre)
    {
        GameObject? ringObject = null;
        foreach (Transform child in Transform.Children)
        {
            if (child.GameObject.Name == StormRingChildName)
            {
                ringObject = child.GameObject;
                break;
            }
        }

        if (ringObject?.GetComponent<RectTransform>() is not { } ringRect)
        {
            return;
        }

        ringRect.Enabled = StormRadius >= 0f && pixelsPerMetre > 0f;
        ringRect.AnchoredPosition = WorldToMapOffset(StormCenter, pixelsPerMetre);
        float diameter = MathF.Max(StormRadius, 0f) * 2f * pixelsPerMetre;
        ringRect.SizeDelta = new Vector2(diameter, diameter);
    }

    private Marker GetOrCreate(string id, Dictionary<string, Marker> markers)
    {
        if (!markers.TryGetValue(id, out Marker? marker))
        {
            marker = CreateMarker();
            markers[id] = marker;
        }

        return marker;
    }

    private Marker CreateMarker()
    {
        GameObject dot = new("Marker");
        RectTransform markerRect = dot.AddComponent(new RectTransform
        {
            AnchorMin = new Vector2(0.5f, 0.5f),
            AnchorMax = new Vector2(0.5f, 0.5f),
            Pivot = new Vector2(0.5f, 0.5f),
            SizeDelta = new Vector2(MarkerSize, MarkerSize),
        });
        Image image = dot.AddComponent(new Image());
        dot.Transform.Parent = Transform;
        return new Marker { Rect = markerRect, Image = image, World = Vector3.Zero };
    }

    private static void DestroyMarkerObject(Marker marker)
    {
        // The dot object is component-owned scratch space; detach it from the hierarchy.
        marker.Rect.GameObject!.Transform.Parent = null;
        marker.Image.Enabled = false;
        marker.Rect.Enabled = false;
    }
}
