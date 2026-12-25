using AwesomeAssertions;
using Overcore.Rendering;
using Xunit;

namespace Overcore.Tests.Rendering;

/// <summary>
/// The GPU timing window: what a driver's readings become once they are averaged. The queries themselves need a GPU;
/// this is the half that decides what the readout says, and it is the half that can be wrong without anyone noticing.
/// </summary>
public class GpuFrameTimerTests
{
    [Fact]
    public void StartsEmpty()
    {
        GpuFrameTimer timer = new();

        timer.HasSample.Should().BeFalse();
        timer.Count.Should().Be(0);
        timer.LastMs.Should().Be(0.0);
        timer.AverageMs.Should().Be(0.0);
        timer.Capacity.Should().Be(32);
    }

    [Fact]
    public void RecordsTheLastFrameAndTheMeanOfTheWindow()
    {
        GpuFrameTimer timer = new(4);

        timer.Record(10.0);
        timer.HasSample.Should().BeTrue();
        timer.LastMs.Should().Be(10.0);
        timer.AverageMs.Should().Be(10.0);

        timer.Record(20.0);
        timer.LastMs.Should().Be(20.0);
        timer.AverageMs.Should().Be(15.0);
        timer.Count.Should().Be(2);
    }

    [Fact]
    public void ForgetsTheOldestSampleAtCapacity()
    {
        GpuFrameTimer timer = new(3);
        timer.Record(100.0);
        timer.Record(10.0);
        timer.Record(20.0);
        timer.Record(30.0);

        // The 100 ms outlier has rolled out; the mean is the three that remain.
        timer.Count.Should().Be(3);
        timer.LastMs.Should().Be(30.0);
        timer.AverageMs.Should().BeApproximately(20.0, 0.001);
    }

    [Fact]
    public void IgnoresAMeasurementThatIsNotAFrame()
    {
        GpuFrameTimer timer = new(4);
        timer.Record(8.0);

        timer.Record(0.0);
        timer.Record(-3.0);
        timer.Record(double.NaN);
        timer.Record(double.PositiveInfinity);

        timer.Count.Should().Be(1);
        timer.LastMs.Should().Be(8.0);
        timer.AverageMs.Should().Be(8.0);
    }

    [Fact]
    public void HoldsAtLeastOneSample()
    {
        // A caller asking for a zero-length window gets a window of one, not an exception on the first record.
        GpuFrameTimer timer = new(0);
        timer.Capacity.Should().Be(1);
        timer.Record(5.0);
        timer.Record(7.0);
        timer.LastMs.Should().Be(7.0);
        timer.AverageMs.Should().Be(7.0);
    }

    [Fact]
    public void ClearEmptiesTheWindow()
    {
        GpuFrameTimer timer = new(2);
        timer.Record(12.0);
        timer.Clear();

        timer.HasSample.Should().BeFalse();
        timer.Count.Should().Be(0);
        timer.AverageMs.Should().Be(0.0);

        // ...and the window still works afterwards, from the start.
        timer.Record(4.0);
        timer.LastMs.Should().Be(4.0);
        timer.AverageMs.Should().Be(4.0);
    }
}
