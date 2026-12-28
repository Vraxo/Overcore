using AwesomeAssertions;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using Overcore.Rendering;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// What a side looks like on a body: the tint that says "one of mine" and the dot over the head that says it from
/// further away. Sides are arithmetic on the player id, so the rule is testable without a server.
/// </summary>
public class LootopiaTeamMarkTests
{
    // Ids 1 and 2 share a duo, 3 and 4 the next one, 5 and 6 the one after that; solo puts everybody alone.
    [Theory]
    [InlineData(LootopiaPlaylist.Duos, 1, 2, true)]
    [InlineData(LootopiaPlaylist.Duos, 2, 1, true)]
    [InlineData(LootopiaPlaylist.Duos, 1, 3, false)]
    [InlineData(LootopiaPlaylist.Squads, 1, 4, true)]
    [InlineData(LootopiaPlaylist.Squads, 1, 5, false)]
    [InlineData(LootopiaPlaylist.Solo, 1, 2, false)]
    [InlineData(LootopiaPlaylist.Duos, 1, 1, false)]
    [InlineData(LootopiaPlaylist.Duos, 0, 1, false)]
    [InlineData(LootopiaPlaylist.Duos, 1, 0, false)]
    public void IsOnMySide_ReadsThePlaylist(LootopiaPlaylist playlist, int selfId, int otherId, bool expected)
    {
        // Your own body is not a team-mate to mark, an unjoined client has no sides, and a body with no id is nobody.
        LootopiaTeamMark.IsOnMySide(playlist, selfId, otherId).Should().Be(expected);
    }

    [Fact]
    public void Tint_LeavesASurfaceAloneAtZero()
    {
        Vector4 surface = new(0.8f, 0.6f, 0.5f, 0.9f);

        LootopiaSideColours.Tint(surface, LootopiaSideColours.TeamMate, 0f).Should().Be(surface);
    }

    [Fact]
    public void Tint_ReplacesTheColourAtOneAndKeepsTheAlpha()
    {
        Vector4 tinted = LootopiaSideColours.Tint(new Vector4(0.8f, 0.6f, 0.5f, 0.9f), LootopiaSideColours.TeamMate, 1f);

        tinted.X.Should().BeApproximately(0.35f, 1e-6f);
        tinted.Y.Should().BeApproximately(0.9f, 1e-6f);
        tinted.Z.Should().BeApproximately(1f, 1e-6f);
        tinted.W.Should().Be(0.9f, "transparency is the body's, not the side's");
    }

    [Fact]
    public void Tint_IsPartOfTheWayAtHalf()
    {
        Vector4 tinted = LootopiaSideColours.Tint(Vector4.One, LootopiaSideColours.TeamMate, 0.5f);

        tinted.X.Should().BeApproximately((1f + 0.35f) / 2f, 1e-6f);
        tinted.Y.Should().BeApproximately((1f + 0.9f) / 2f, 1e-6f);
        tinted.Z.Should().BeApproximately(1f, 1e-6f);
    }

    [Theory]
    [InlineData(-1f, 0f)]
    [InlineData(4f, 1f)]
    public void Tint_ClampsAStrengthOutsideTheUnitRange(float strength, float expectedFraction)
    {
        Vector4 tinted = LootopiaSideColours.Tint(Vector4.Zero, LootopiaSideColours.Enemy, strength);

        tinted.X.Should().BeApproximately(LootopiaSideColours.Enemy.X * expectedFraction, 1e-6f);
    }

    [Fact]
    public void ATeamMate_IsTintedAndMarked_AndTheTemplateIsNot()
    {
        Material shared = new(null, "Assets/Textures/skin.png");
        GameObject root = Body(shared, out MeshRenderer body);

        LootopiaTeamMark mark = root.AddComponent(new LootopiaTeamMark
        {
            Playlist = LootopiaPlaylist.Duos,
            SelfId = 1,
            PlayerId = 2,
        });
        mark.Start();

        mark.IsTeamMate.Should().BeTrue();
        mark.HasMarker.Should().BeTrue();

        ReferenceEquals(body.Material, shared).Should().BeFalse("the tint belongs to this avatar, not to the template");
        body.Material.BaseColorFactor.X.Should().BeApproximately(
            1f + ((LootopiaSideColours.TeamMate.X - 1f) * 0.45f), 1e-4f);
        body.Material.BaseColorFactor.W.Should().Be(1f);
        shared.BaseColorFactor.Should().Be(Vector4.One, "every other avatar cloned from that template is unchanged");

        root.Transform.Children.Select(child => child.GameObject?.Name).Should()
            .Contain(LootopiaTeamMark.MarkerName);
    }

    [Fact]
    public void AnEnemy_IsLeftExactlyAsItWas()
    {
        Material shared = new(null, "Assets/Textures/skin.png");
        GameObject root = Body(shared, out MeshRenderer body);

        LootopiaTeamMark mark = root.AddComponent(new LootopiaTeamMark
        {
            Playlist = LootopiaPlaylist.Duos,
            SelfId = 1,
            PlayerId = 5,
        });
        mark.Start();
        mark.Update(0.016f);

        mark.IsTeamMate.Should().BeFalse();
        mark.HasMarker.Should().BeFalse("an enemy marker would make the dot useless");
        ReferenceEquals(body.Material, shared).Should().BeTrue();
    }

    [Fact]
    public void AnOfflineIslandMarksNobody()
    {
        // SelfId zero is what an offline match and an unjoined client both have; every bot is against you.
        Material shared = new(null, string.Empty);
        GameObject root = Body(shared, out MeshRenderer body);

        LootopiaTeamMark mark = root.AddComponent(new LootopiaTeamMark
        {
            Playlist = LootopiaPlaylist.Solo,
            SelfId = 0,
            PlayerId = 1,
        });
        mark.Start();

        mark.IsTeamMate.Should().BeFalse();
        ReferenceEquals(body.Material, shared).Should().BeTrue();
    }

    [Fact]
    public void TheMarkerSitsOverTheHeadAndCastsNoShadow()
    {
        GameObject root = Body(new Material(null, string.Empty), out _);
        LootopiaTeamMark mark = root.AddComponent(new LootopiaTeamMark
        {
            Playlist = LootopiaPlaylist.Squads,
            SelfId = 1,
            PlayerId = 3,
            MarkerHeight = 2.4f,
            MarkerRadius = 0.1f,
        });
        mark.Start();

        GameObject marker = root.Transform.Children
            .Select(child => child.GameObject)
            .OfType<GameObject>()
            .First(child => child.Name == LootopiaTeamMark.MarkerName);

        marker.Transform.Position.Y.Should().Be(2.4f);
        marker.Transform.Scale.X.Should().BeApproximately(0.2f, 1e-5f, "the unit sphere is scaled to the radius asked for");
        MeshRenderer renderer = marker.GetComponent<MeshRenderer>()!;
        renderer.CastShadows.Should().Be(ShadowCastingMode.Off, "a marker that shadowed would shade the face it hangs over");
    }

    [Fact]
    public void SwitchingTheMarkOnLaterStillDecides()
    {
        // A scene starts the scripts that are on at the time; one switched on afterwards decides on its first frame
        // rather than staying undecided forever.
        GameObject root = Body(new Material(null, string.Empty), out _);
        LootopiaTeamMark mark = root.AddComponent(new LootopiaTeamMark
        {
            Playlist = LootopiaPlaylist.Duos,
            SelfId = 4,
            PlayerId = 3,
        });

        mark.Update(0.016f);

        mark.IsTeamMate.Should().BeTrue();
        mark.HasMarker.Should().BeTrue();
    }

    private static GameObject Body(Material material, out MeshRenderer renderer)
    {
        GameObject root = new("Player 2");

        GameObject body = new("Body");
        body.Transform.Parent = root.Transform;
        renderer = body.AddComponent(new MeshRenderer
        {
            Mesh = Mesh.CreateCube(),
            MeshName = string.Empty,
            Material = material,
        });

        return root;
    }
}
