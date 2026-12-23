using AwesomeAssertions;
using Overcore.Netcode;
using Xunit;

namespace Overcore.Tests.Netcode;

public class CommandTests
{
    private static PlayerCommand Forward(uint tick, PlayerButtons buttons = PlayerButtons.None) =>
        new(tick, 0, 127, 0.5f, 0f, buttons);

    [Fact]
    public void Command_SurvivesItsWireEncoding()
    {
        var command = new PlayerCommand(123456u, -127, 64, -2.5f, 0.75f, PlayerButtons.Jump | PlayerButtons.Weapon3);
        byte[] bytes = new byte[PlayerCommand.Size];

        command.Write(bytes);

        PlayerCommand.TryRead(bytes, out PlayerCommand read).Should().BeTrue();
        read.Should().Be(command);
    }

    [Fact]
    public void Command_RefusesShortAndNonFiniteInput_AndClampsTheRest()
    {
        byte[] bytes = new byte[PlayerCommand.Size];
        new PlayerCommand(1, -128, 0, float.NaN, 0f, PlayerButtons.None).Write(bytes);
        PlayerCommand.TryRead(bytes, out _).Should().BeFalse();
        PlayerCommand.TryRead(bytes.AsSpan(0, 5), out _).Should().BeFalse();

        new PlayerCommand(1, -128, 0, 0f, 9f, PlayerButtons.None).Write(bytes);
        PlayerCommand.TryRead(bytes, out PlayerCommand read).Should().BeTrue();
        read.Pitch.Should().Be(PlayerCommand.MaxPitch);
        read.Move.X.Should().Be(-1f, "an out-of-range axis byte must not buy extra speed");
    }

    [Fact]
    public void Buffer_ConsumesOneCommandPerTickInOrder()
    {
        CommandBuffer buffer = new();
        buffer.Add(Forward(2));
        buffer.Add(Forward(1));

        buffer.Consume().Tick.Should().Be(1u);
        buffer.Consume().Tick.Should().Be(2u);
    }

    [Fact]
    public void Buffer_RefusesDuplicatesAndLateCommands_AndStaysBounded()
    {
        CommandBuffer buffer = new(capacity: 4);
        buffer.Add(Forward(5)).Should().BeTrue();
        buffer.Add(Forward(5)).Should().BeFalse();
        buffer.Consume();
        buffer.Add(Forward(4)).Should().BeFalse();

        for (uint tick = 6; tick < 106; tick++) buffer.Add(Forward(tick));

        buffer.Count.Should().Be(4);
        buffer.Consume().Tick.Should().Be(102u);
    }

    [Fact]
    public void Buffer_HoldsInputBrieflyWithoutRepeatingPresses_ThenIdles()
    {
        CommandBuffer buffer = new(holdTicks: 2);
        buffer.Add(Forward(1, PlayerButtons.Jump | PlayerButtons.Sprint));
        buffer.Consume();

        for (int i = 0; i < 2; i++)
        {
            PlayerCommand held = buffer.Consume();
            held.MoveY.Should().Be((sbyte)127);
            held.Buttons.Should().Be(PlayerButtons.Sprint);
        }

        PlayerCommand idle = buffer.Consume();
        idle.MoveY.Should().Be((sbyte)0);
        idle.Buttons.Should().Be(PlayerButtons.None);
        idle.Yaw.Should().Be(0.5f);
    }

    [Fact]
    public void Clock_AccumulatesPartialFrames_AndDropsWhatItCannotCatchUp()
    {
        FixedTickClock clock = new(60, maxCatchUp: 5);

        clock.Advance(1.0 / 144).Should().Be(0);
        clock.Advance(1.0 / 144).Should().Be(0);
        clock.Advance(1.0 / 144).Should().Be(1);
        clock.Advance(1.0).Should().Be(5);
        clock.DroppedTicks.Should().BeInRange(54, 56);
    }
}
