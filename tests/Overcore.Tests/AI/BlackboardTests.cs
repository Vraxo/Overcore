using AwesomeAssertions;
using Overcore.AI;
using Overcore.Core;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.AI;

/// <summary>
/// The typed blackboard (docs/ai.md §3): schema defaults seed reads, each kind round-trips through
/// its own accessor, a wrong-kind read throws instead of converting, and change events fire only
/// when a value actually changes.
/// </summary>
public sealed class BlackboardTests
{
    [Fact]
    public void SchemaDefaults_SeedEveryTypedRead()
    {
        GameObject target = new("Target");
        Blackboard blackboard = new(
        [
            BlackboardEntryDefinition.Float("Speed", 3.5f),
            BlackboardEntryDefinition.Int("Count", 2),
            BlackboardEntryDefinition.Bool("Ready", true),
            BlackboardEntryDefinition.Vector("Home", new Vector3(1f, 2f, 3f)),
            BlackboardEntryDefinition.String("Name", "bot"),
            BlackboardEntryDefinition.Object("Target"),
        ]);

        blackboard.GetFloat("Speed").Should().Be(3.5f);
        blackboard.GetInt("Count").Should().Be(2);
        blackboard.GetBool("Ready").Should().BeTrue();
        blackboard.GetVector("Home").Should().Be(new Vector3(1f, 2f, 3f));
        blackboard.GetString("Name").Should().Be("bot");
        blackboard.GetObject("Target").Should().BeNull();

        blackboard.SetObject("Target", target);
        blackboard.GetObject("Target").Should().BeSameAs(target);
    }

    [Fact]
    public void UndeclaredKeys_RoundTripAndFallBack()
    {
        Blackboard blackboard = new();

        blackboard.Has("Speed").Should().BeFalse();
        blackboard.GetFloat("Speed").Should().Be(0f);
        blackboard.GetFloat("Speed", 9f).Should().Be(9f);

        blackboard.SetFloat("Speed", 4.25f);
        blackboard.Has("Speed").Should().BeTrue();
        blackboard.GetFloat("Speed").Should().Be(4.25f);

        blackboard.Remove("Speed").Should().BeTrue();
        blackboard.GetFloat("Speed", 9f).Should().Be(9f);
    }

    [Fact]
    public void WrongKindRead_ThrowsInsteadOfConverting()
    {
        Blackboard blackboard = new();
        blackboard.SetFloat("Speed", 1f);
        blackboard.SetBool("Ready", true);

        Assert.Throws<InvalidOperationException>(() => blackboard.GetBool("Speed"));
        Assert.Throws<InvalidOperationException>(() => blackboard.GetFloat("Ready"));
        Assert.Throws<InvalidOperationException>(() => blackboard.GetObject("Speed"));
    }

    [Fact]
    public void IntAndFloatPromoteWithinNumericReadsOnly()
    {
        Blackboard blackboard = new();
        blackboard.SetInt("Count", 3);
        blackboard.SetFloat("Ratio", 2.9f);

        blackboard.GetFloat("Count").Should().Be(3f);
        blackboard.GetInt("Ratio").Should().Be(2);
    }

    [Fact]
    public void ValueChanged_FiresOnlyWhenTheValueActuallyChanges()
    {
        Blackboard blackboard = new([BlackboardEntryDefinition.Float("Speed", 1f)]);
        List<string> changes = [];
        blackboard.ValueChanged += changes.Add;

        blackboard.SetFloat("Speed", 1f);
        blackboard.SetFloat("Speed", 2f);
        blackboard.SetFloat("Speed", 2f);
        blackboard.SetBool("Ready", true);

        changes.Should().Equal("Speed", "Ready");
    }

    [Fact]
    public void KeyHash_IsTheDocumentedFnv1a()
    {
        Blackboard.KeyHash("Target").Should().Be(-1956122264);
        Blackboard.KeyHash("Target").Should().Be(Blackboard.KeyHash("Target"));
        Blackboard.KeyHash("TargetKnown").Should().NotBe(Blackboard.KeyHash("Target"));
    }
}
