using AwesomeAssertions;
using Overcore.Components;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The fixed benchmark cameras: named, distinct, inside the island, and pointing where the controller's yaw and pitch
/// convention says they point.
/// </summary>
/// <remarks>
/// These are the native stand-in for <c>?benchmark=meadow</c> in the browser build, and everything they are worth comes
/// from being reproducible: a view off the edge of the island, underground, or aimed at the sky would still "work" and
/// would still be useless. That is what the first test checks, against the same bound the player controller enforces.
/// </remarks>
public class LootopiaBenchmarkViewsTests
{
    [Fact]
    public void EveryViewIsNamedDistinctAndInsideTheIsland()
    {
        LootopiaBenchmarkViews.All.Should().HaveCount(5);
        LootopiaBenchmarkViews.All.Select(view => view.Name).Should().OnlyHaveUniqueItems();

        foreach (LootopiaBenchmarkView view in LootopiaBenchmarkViews.All)
        {
            view.Name.Should().NotBeNullOrWhiteSpace();

            // On the flat top, inside the movement bound — a view is reproducible only if a player could stand there.
            float distance = new Vector2(view.Position.X, view.Position.Z).Length();
            distance.Should().BeLessThan(LootopiaPlayerController.IslandBound, $"{view.Name} is off the island");
            view.Position.Y.Should().BeInRange(0.4f, 3f, $"{view.Name} is not at eye height");

            view.Pitch.Should().BeInRange(-0.5f, 0.5f);
            view.FieldOfView.Should().BeInRange(Camera.MinimumFieldOfView, Camera.MaximumFieldOfView);
            view.FieldOfView.Should().Be(LootopiaBenchmarkViews.FieldOfView);

            float.IsFinite(view.Target.X).Should().BeTrue();
            float.IsFinite(view.Target.Y).Should().BeTrue();
            float.IsFinite(view.Target.Z).Should().BeTrue();
        }
    }

    [Fact]
    public void ForwardFollowsTheControllersYawAndPitchConvention()
    {
        // The same convention the player controller builds its aim vector with: yaw from +Z, pitch up positive. A view
        // whose yaw meant something else would look plausible and be aimed somewhere nobody intended.
        AssertDirection(new LootopiaBenchmarkView("t", Vector3.Zero, 0f, 0f, 64f), Vector3.UnitZ);
        AssertDirection(new LootopiaBenchmarkView("t", Vector3.Zero, MathF.PI / 2f, 0f, 64f), Vector3.UnitX);
        AssertDirection(new LootopiaBenchmarkView("t", Vector3.Zero, 0f, MathF.PI / 4f, 64f),
            Vector3.Normalize(new Vector3(0f, 1f, 1f)));

        foreach (LootopiaBenchmarkView view in LootopiaBenchmarkViews.All)
        {
            view.Forward.Length().Should().BeApproximately(1f, 1e-5f, "a unit aim vector is what the camera takes");
            Vector3.Distance(view.Target, view.Position).Should().BeApproximately(1f, 1e-5f);
        }
    }

    private static void AssertDirection(LootopiaBenchmarkView view, Vector3 expected)
    {
        Vector3 forward = view.Forward;
        forward.X.Should().BeApproximately(expected.X, 1e-5f);
        forward.Y.Should().BeApproximately(expected.Y, 1e-5f);
        forward.Z.Should().BeApproximately(expected.Z, 1e-5f);
    }

    [Fact]
    public void TryGetIgnoresCaseAndRejectsUnknownNames()
    {
        LootopiaBenchmarkViews.TryGet("meadow", out LootopiaBenchmarkView meadow).Should().BeTrue();
        meadow.Name.Should().Be("meadow");
        LootopiaBenchmarkViews.TryGet("  PEAKS  ", out LootopiaBenchmarkView peaks).Should().BeTrue();
        peaks.Name.Should().Be("peaks");

        // An unknown name is "no view" rather than an exception: the caller is a key binding or a launch argument, and
        // neither is a place to throw over a typo.
        LootopiaBenchmarkViews.TryGet("village", out _).Should().BeFalse();
        LootopiaBenchmarkViews.TryGet(string.Empty, out _).Should().BeFalse();
        LootopiaBenchmarkViews.TryGet(null, out _).Should().BeFalse();
    }

    [Fact]
    public void NextCyclesEveryViewOnceAndHandsTheCameraBack()
    {
        List<string> seen = [];
        string? current = null;
        for (int step = 0; step < LootopiaBenchmarkViews.All.Count; step++)
        {
            current = LootopiaBenchmarkViews.Next(current);
            current.Should().NotBeNull();
            seen.Add(current!);
        }

        seen.Should().Equal(LootopiaBenchmarkViews.All.Select(view => view.Name));
        seen.Should().OnlyHaveUniqueItems();

        // ...and then the player gets the camera back, which is what makes the mode leaveable.
        LootopiaBenchmarkViews.Next(current).Should().BeNull();
        LootopiaBenchmarkViews.Next("no-such-view").Should().Be("meadow", "an unknown current view starts the cycle");
    }
}
