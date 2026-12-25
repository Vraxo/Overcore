using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The adaptive policy: drop when a frame overruns, raise when it has room, hold in between, and never leave the
/// range it was given. The hysteresis is the part that decides whether a build sits calmly at the edge of its budget
/// or flickers between two resolutions.
/// </summary>
public class AdaptiveQualityTests
{
    private static AdaptiveQualityPolicy SixtyFps => AdaptiveQualityPolicy.ForFrameRate(60f);

    [Fact]
    public void ForFrameRate_TurnsAFrameRateIntoABudget()
    {
        SixtyFps.TargetFrameMs.Should().BeApproximately(16.6667f, 0.001f);
        AdaptiveQualityPolicy.ForFrameRate(30f).TargetFrameMs.Should().BeApproximately(33.3333f, 0.001f);
    }

    [Fact]
    public void Next_DropsAStepWhenTheFrameOverrunsItsBudget()
    {
        // 25 ms against a 16.67 ms budget: over by half again, so the resolution goes.
        SixtyFps.Next(1f, 25f).Should().BeApproximately(0.9f, 0.001f);
        SixtyFps.Next(0.9f, 20f).Should().BeApproximately(0.8f, 0.001f);
    }

    [Fact]
    public void Next_RaisesAStepWhenTheFrameHasRoom()
    {
        // 10 ms is comfortably inside 85 % of the budget, so there is resolution to give back.
        SixtyFps.Next(0.8f, 10f).Should().BeApproximately(0.85f, 0.001f);
        SixtyFps.Next(0.95f, 10f).Should().BeApproximately(1f, 0.001f);
    }

    [Fact]
    public void Next_HoldsInsideTheHysteresisBand()
    {
        // Between 85 % and 100 % of the budget: neither over nor comfortable. Raising here would walk the scale up
        // into the overrun it just left; dropping would walk it down into headroom it does not need.
        SixtyFps.Next(0.8f, 15.5f).Should().BeApproximately(0.8f, 0.001f);
        SixtyFps.Next(0.85f, 16.0f).Should().BeApproximately(0.85f, 0.001f);
    }

    [Fact]
    public void Next_ClampsToTheConfiguredRange()
    {
        // Over budget at the floor stays at the floor rather than going to zero.
        SixtyFps.Next(0.5f, 60f).Should().Be(0.5f);
        // Under budget at the ceiling stays at the ceiling rather than inventing pixels.
        SixtyFps.Next(1f, 1f).Should().Be(1f);

        AdaptiveQualityPolicy custom = new(TargetFrameMs: 16f, MinimumScale: 0.7f, MaximumScale: 0.9f);
        custom.Next(0.5f, 60f).Should().Be(0.7f, "below the floor is clamped up to it");
        custom.Next(1f, 1f).Should().Be(0.9f, "above the ceiling is clamped down to it");
    }

    [Fact]
    public void Next_StaysOnTheQuantum()
    {
        // Every scale the policy returns is a multiple of its granularity, so the renderer rebuilds its targets a
        // handful of times rather than on every measurement.
        foreach (float average in new[] { 1f, 10f, 16f, 17f, 40f, 200f })
        {
            float next = SixtyFps.Next(0.75f, average);
            float steps = next / SixtyFps.Quantum;
            steps.Should().BeApproximately(MathF.Round(steps), 0.001f, $"scale {next} from {average} ms");
        }
    }

    [Fact]
    public void Next_IgnoresAMeasurementThatIsNotAFrame()
    {
        // A paused frame, a zero delta or a NaN is not evidence about the cost of a frame.
        SixtyFps.Next(0.8f, 0f).Should().Be(0.8f);
        SixtyFps.Next(0.8f, -1f).Should().Be(0.8f);
        SixtyFps.Next(0.8f, float.NaN).Should().Be(0.8f);
        SixtyFps.Next(0.8f, float.PositiveInfinity).Should().Be(0.8f);
    }

    [Fact]
    public void Scale_ClampsAndSizesTheScene()
    {
        float original = RenderQuality.Scale;
        try
        {
            RenderQuality.Scale = 1f;
            RenderQuality.IsFullResolution.Should().BeTrue();
            RenderQuality.RenderSize(1920, 1080).Should().Be((1920, 1080));

            RenderQuality.Scale = 0.75f;
            RenderQuality.IsFullResolution.Should().BeFalse();
            RenderQuality.RenderSize(1920, 1080).Should().Be((1440, 810));

            // A scale the renderer never honours: above one would invent pixels, zero would divide the window by it.
            RenderQuality.Scale = 4f;
            RenderQuality.Scale.Should().Be(RenderQuality.MaximumScale);
            RenderQuality.Scale = 0f;
            RenderQuality.Scale.Should().Be(RenderQuality.MinimumScale);

            // A window too small for the scale still gets a target to draw into.
            RenderQuality.RenderSize(1, 1).Should().Be((1, 1));
            RenderQuality.RenderSize(0, 0).Should().Be((1, 1));
        }
        finally
        {
            RenderQuality.Scale = original;
        }
    }
}
