using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The minimap's world-to-rect maths and marker plumbing: dots are child graphics the
/// component positions from world coordinates, Lootopia-style (+X right, +Z down-screen).
/// </summary>
public class MinimapTests
{
    [Fact]
    public void Mapping_ScalesByTheSmallerDimensionAndDropsHeight()
    {
        Minimap.PixelsPerMetre(new Vector2(256f, 128f), 88f)
            .Should().BeApproximately(64f / 88f, 1e-6f);
        Minimap.PixelsPerMetre(new Vector2(256f, 256f), 88f)
            .Should().BeApproximately(128f / 88f, 1e-6f);

        Minimap.WorldToMapOffset(new Vector3(10f, 99f, -5f), 2f)
            .Should().Be(new Vector2(20f, -10f));
    }

    [Fact]
    public void Markers_ArePositionedTintedAndHiddenOffMap()
    {
        (GameObject mapObject, Minimap minimap) = BuildMap();

        minimap.SetMarker("peer", new Vector3(44f, 0f, -44f), new Vector3(1f, 0f, 0f));
        minimap.SetMarker("far", new Vector3(1000f, 0f, 0f), Vector3.One);
        minimap.LocalPlayerWorld = new Vector3(0f, 0f, 22f);
        minimap.Update(0f);

        // 256px map, 88m radius: 44m east / 44m north-west waits at (+64, -64).
        Image peerImage = FindMarkerImage(mapObject, new Vector2(64f, -64f));
        peerImage.Color.Should().Be(new Vector3(1f, 0f, 0f));
        peerImage.Enabled.Should().BeTrue();

        Image localImage = FindMarkerImage(mapObject, new Vector2(0f, 32f));
        localImage.Enabled.Should().BeTrue();

        // The far marker sits beyond the rect: hidden, not clamped.
        bool foundFar = false;
        foreach (Transform child in mapObject.Transform.Children)
        {
            RectTransform? rect = child.GameObject.GetComponent<RectTransform>();
            Image? image = child.GameObject.GetComponent<Image>();
            if (rect is not null && image is not null && MathF.Abs(rect.AnchoredPosition.X) > 256f)
            {
                foundFar = true;
                image.Enabled.Should().BeFalse();
            }
        }

        foundFar.Should().BeTrue();
    }

    [Fact]
    public void StormRing_ScalesToTheRadiusAndHidesWithoutAStorm()
    {
        (GameObject mapObject, Minimap minimap) = BuildMap();
        GameObject ring = new("Storm Ring");
        RectTransform ringRect = ring.AddComponent(new RectTransform());
        ring.Transform.Parent = mapObject.Transform;

        minimap.StormCenter = new Vector3(22f, 0f, 0f);
        minimap.StormRadius = 11f;
        minimap.Update(0f);

        ringRect.Enabled.Should().BeTrue();
        ringRect.AnchoredPosition.X.Should().BeApproximately(32f, 1e-3f);
        ringRect.AnchoredPosition.Y.Should().BeApproximately(0f, 1e-3f);
        float diameter = 2f * 11f * (128f / 88f);
        ringRect.SizeDelta.X.Should().BeApproximately(diameter, 1e-3f);
        ringRect.SizeDelta.Y.Should().BeApproximately(diameter, 1e-3f);

        minimap.StormRadius = -1f;
        minimap.Update(0f);
        ringRect.Enabled.Should().BeFalse();
    }

    [Fact]
    public void RemoveMarker_DetachesItsGraphic()
    {
        (GameObject mapObject, Minimap minimap) = BuildMap();
        minimap.SetMarker("peer", Vector3.Zero, Vector3.One);
        minimap.Update(0f);
        int childrenWithMarkers = CountMarkerChildren(mapObject);
        childrenWithMarkers.Should().Be(2); // local dot + peer

        minimap.RemoveMarker("peer");
        CountMarkerChildren(mapObject).Should().Be(1);
    }

    [Fact]
    public void Catalog_OffersMinimap()
    {
        ComponentCatalog.Find("Minimap")!.ComponentType.Should().Be(typeof(Minimap));
    }

    private static (GameObject MapObject, Minimap Minimap) BuildMap()
    {
        GameObject mapObject = new("Map");
        mapObject.AddComponent(new RectTransform { SizeDelta = new Vector2(256f, 256f) });
        Minimap minimap = mapObject.AddComponent(new Minimap());
        return (mapObject, minimap);
    }

    private static Image FindMarkerImage(GameObject mapObject, Vector2 expectedOffset)
    {
        foreach (Transform child in mapObject.Transform.Children)
        {
            RectTransform? rect = child.GameObject.GetComponent<RectTransform>();
            Image? image = child.GameObject.GetComponent<Image>();
            if (rect is not null && image is not null
                && MathF.Abs(rect.AnchoredPosition.X - expectedOffset.X) < 0.01f
                && MathF.Abs(rect.AnchoredPosition.Y - expectedOffset.Y) < 0.01f)
            {
                return image;
            }
        }

        throw new InvalidOperationException($"No marker at offset {expectedOffset}.");
    }

    private static int CountMarkerChildren(GameObject mapObject)
    {
        int count = 0;
        foreach (Transform child in mapObject.Transform.Children)
        {
            if (child.GameObject.Name == "Marker")
            {
                count++;
            }
        }

        return count;
    }

}
