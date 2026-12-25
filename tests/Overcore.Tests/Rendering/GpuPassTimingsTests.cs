using AwesomeAssertions;
using Overcore.Rendering;
using System.Globalization;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The per-pass GPU bookkeeping: one window per pass, the totals as sums of those windows, the report in frame order,
/// and a report that follows the frame rather than its history.
/// </summary>
/// <remarks>
/// None of this needs a GPU: a driver hands the class finished numbers, and the arithmetic is what a benchmark quotes.
/// The parts that would rot silently are the ordering (a breakdown that reads alphabetically hides the expensive pass),
/// the totals (a frame total that disagreed with its passes would be a lie about both) and eviction (a window that grew
/// without bound would average in last minute's frame).
/// </remarks>
public class GpuPassTimingsTests
{
    [Fact]
    public void Record_AveragesEachPassAndTotalsThem()
    {
        GpuPassTimings timings = new(capacity: 8);

        timings.Record("scene", 2.0);
        timings.Record("scene", 4.0);
        timings.Record("shadow", 1.0);

        timings.Count.Should().Be(2);
        timings.HasSamples.Should().BeTrue();
        timings.Samples.Should().Contain(new GpuPassSample("scene", 3.0, 4.0));
        timings.Samples.Should().Contain(new GpuPassSample("shadow", 1.0, 1.0));

        timings.AverageTotalMs.Should().BeApproximately(4.0, 1e-9);
        timings.LastTotalMs.Should().BeApproximately(5.0, 1e-9);
    }

    [Fact]
    public void Record_KeepsTheOrderTheFrameRanIn()
    {
        GpuPassTimings timings = new();
        timings.Record("composite", 0.4);
        timings.Record("bloom", 0.8);
        timings.Record("scene", 6.0);

        timings.Samples.Select(sample => sample.Pass).Should().Equal("composite", "bloom", "scene");
    }

    [Fact]
    public void Record_ForgetsTheOldestSampleBeyondCapacity()
    {
        GpuPassTimings timings = new(capacity: 2);
        timings.Record("scene", 10.0);
        timings.Record("scene", 20.0);
        timings.Record("scene", 30.0);

        GpuPassSample scene = timings.Samples.Should().ContainSingle().Which;
        scene.LastMs.Should().Be(30.0);
        scene.AverageMs.Should().BeApproximately(25.0, 1e-9, "10 ms fell out of a two-sample window");
    }

    [Fact]
    public void Record_DropsNonsenseRatherThanAveragingIt()
    {
        // A driver reporting a negative span, or a NaN from a divide, must not move a number a benchmark quotes.
        GpuPassTimings timings = new();
        timings.Record("scene", double.NaN);
        timings.Record("scene", -1.0);
        timings.Record("scene", double.PositiveInfinity);
        timings.Record(string.Empty, 1.0);
        timings.Record("  ", 1.0);

        timings.Count.Should().Be(0);
        timings.HasSamples.Should().BeFalse();
        timings.AverageTotalMs.Should().Be(0.0);
        timings.Describe().Should().BeEmpty();
    }

    [Fact]
    public void Retain_FollowsTheFramesPassSetInsteadOfItsHistory()
    {
        GpuPassTimings timings = new();
        timings.Record("shadow", 1.0);
        timings.Record("scene", 5.0);
        timings.Record("bloom", 0.5);

        // A frame whose graph lost bloom and runs scene before shadow: the report says so, and the caller learns which
        // windows to drop so its queries go with them.
        List<string> removed = timings.Retain(["scene", "shadow"]);

        removed.Should().Equal("bloom");
        timings.Samples.Select(sample => sample.Pass).Should().Equal("scene", "shadow");

        // A frame repeating the same graph changes nothing, and keeps the windows' history.
        timings.Retain(["scene", "shadow"]).Should().BeEmpty();
        timings.Samples.Should().Contain(new GpuPassSample("scene", 5.0, 5.0));
    }

    [Fact]
    public void Clear_ForgetsEveryPass()
    {
        GpuPassTimings timings = new();
        timings.Record("scene", 1.0);
        timings.Clear();

        timings.Count.Should().Be(0);
        timings.HasSamples.Should().BeFalse();
        timings.Samples.Should().BeEmpty();
    }

    [Fact]
    public void Describe_NamesTheExpensivePassFirstAndCapsTheLine()
    {
        GpuPassTimings timings = new();
        timings.Record("scene", 3.4);
        timings.Record("shadow", 1.1);
        timings.Record("ui", 0.5);
        timings.Record("bloom", 0.2);
        timings.Record("composite", 0.1);

        timings.Describe(3).Should().Be("scene 3.40 · shadow 1.10 · ui 0.50");
        timings.Describe(0).Should().BeEmpty();
        timings.Describe(1).Should().Be("scene 3.40");
    }

    [Fact]
    public void Describe_FormatsWithTheInvariantCultureWhateverTheMachineUses()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            // A benchmark line that printed 3,40 on one machine and 3.40 on another would not be comparable, and a
            // readout is a thing people paste into a bug report.
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            GpuPassTimings timings = new();
            timings.Record("scene", 3.4);

            timings.Describe().Should().Be("scene 3.40");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
