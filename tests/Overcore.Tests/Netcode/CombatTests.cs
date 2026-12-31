using AwesomeAssertions;
using Overcore.Core;
using Overcore.Netcode;
using Overcore.Networking;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Netcode;

/// <summary>Shooting as the server judges it. Player 1 shoots, player 2 is shot at.</summary>
public sealed class CombatTests : IDisposable
{
    private const float Down = -0.1f;

    private readonly ServerSimulation _simulation = new(new ServerSimulationOptions
    {
        ProjectDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "ProjectTemplates", "lootopia"),
        Rules = new LootopiaCombat(),
        CreatePlayer = id =>
        {
            GameObject player = new($"Player {id}");
            player.AddComponent(new LootopiaPawn());
            return player;
        },
    });

    private uint _sequence;

    private LootopiaPawn Shooter => (LootopiaPawn)_simulation.GetPawn(1);

    private LootopiaPawn Target => (LootopiaPawn)_simulation.GetPawn(2);

    private void Place(Vector3 shooter, Vector3 target)
    {
        _simulation.AddPlayer(1, shooter);
        _simulation.AddPlayer(2, target);
        Step();
    }

    /// <summary>One tick. Player 1 holds <paramref name="buttons"/>; player 2 strafes by <paramref name="strafe"/>.</summary>
    private void Step(PlayerButtons buttons = PlayerButtons.None, float yaw = 0f, uint view = 0, sbyte strafe = 0)
    {
        _sequence++;
        _simulation.Submit(1, new PlayerCommand(_sequence, 0, 0, yaw, Down, buttons, view));
        _simulation.Submit(2, new PlayerCommand(_sequence, strafe, 0, 0f, 0f, PlayerButtons.None));
        _simulation.Step();
    }

    [Fact]
    public void AShotOnTargetTakesShieldFirst()
    {
        Place(new Vector3(0f, 0f, -2f), new Vector3(0f, 0f, 4f));

        Step(PlayerButtons.Fire);

        Target.Vitals.Shield.Should().Be(24);
        Target.Vitals.Health.Should().Be(100);
        Shooter.Vitals.Hits.Should().Be(1);
        Shooter.State.Arsenal.Ammo.Should().Be(29);
    }

    [Fact]
    public void AShotBesideTheTargetMisses()
    {
        Place(new Vector3(0f, 0f, -2f), new Vector3(0f, 0f, 4f));

        Step(PlayerButtons.Fire, yaw: 0.2f);

        Target.Vitals.Shield.Should().Be(50);
        Shooter.State.Arsenal.Ammo.Should().Be(29);
    }

    [Fact]
    public void AMountainIsCover()
    {
        // Either side of SouthPeak.
        Place(new Vector3(-14f, 0f, 29f), new Vector3(-14f, 0f, 55f));

        Step(PlayerButtons.Fire);

        Shooter.State.Arsenal.Ammo.Should().Be(29, "the shot was fired");
        Target.Vitals.Shield.Should().Be(50);
    }

    [Fact]
    public void HoldingFireKeepsTheCadenceAndReloadingRefills()
    {
        Place(new Vector3(0f, 0f, -2f), new Vector3(20f, 0f, 0f));

        for (int i = 0; i < 84; i++) Step(PlayerButtons.Fire);

        // 1.4 seconds at one shot each 0.14.
        Shooter.State.Arsenal.Ammo.Should().BeInRange(19, 20);
        Step(PlayerButtons.Reload);
        Shooter.State.Arsenal.Ammo.Should().Be(30);
        Shooter.State.Arsenal.Reserve.Should().BeLessThan(90);
    }

    [Fact]
    public void TheEliminatedStayDownThenComeBackWhole()
    {
        Vector3 spawn = new(0f, 0f, 4f);
        Place(new Vector3(0f, 0f, -2f), spawn);

        // Six rifle hits get through 50 shield and 100 health.
        for (int i = 0; i < 60; i++) Step(PlayerButtons.Fire);

        Target.State.Dead.Should().BeTrue();
        Shooter.Vitals.Elims.Should().Be(1);
        Vector3 fell = Target.State.Position;
        for (int i = 0; i < 30; i++) Step(strafe: 127);
        Target.State.Position.Should().Be(fell);

        for (int i = 0; i < LootopiaCombat.RespawnTicks; i++) Step();
        Target.State.Dead.Should().BeFalse();
        // Back at spawn, settled on the heightfield there rather than the old flat-world origin.
        Target.State.Position.X.Should().BeApproximately(spawn.X, 0.01f);
        Target.State.Position.Y.Should().BeApproximately(LootopiaIsland.HeightAt(spawn.X, spawn.Z), 0.05f);
        Target.State.Position.Z.Should().BeApproximately(spawn.Z, 0.01f);
        Target.Vitals.Health.Should().Be(100);
        Shooter.Vitals.Elims.Should().Be(1);
    }

    [Theory]
    // Aiming at where the target was on a screen a quarter of a second behind: rewound, it hits.
    [InlineData(15, true, true)]
    // The same aim without saying what was on screen is judged against the present, and misses.
    [InlineData(15, false, false)]
    // Further back than the server will rewind.
    [InlineData(55, true, false)]
    public void ShotsAreJudgedAgainstWhatTheShooterSaw(int ticksAgo, bool reportsView, bool hits)
    {
        Vector3 shooter = new(0f, 0f, -4f);
        Place(shooter, new Vector3(3f, 0f, 6f));
        List<Vector3> seen = [];
        for (int i = 0; i < 70; i++)
        {
            Step(strafe: 127);
            seen.Add(Target.State.Position);
        }

        uint view = _simulation.Tick - (uint)ticksAgo;
        Vector3 was = seen[^(ticksAgo + 1)];
        Vector3 aim = was - shooter;

        Step(PlayerButtons.Fire, yaw: MathF.Atan2(aim.X, aim.Z), view: reportsView ? view : 0, strafe: 127);

        (Target.Vitals.Shield < 50).Should().Be(hits);
    }

    [Fact]
    public void AmmoIsPickedUpOnceAndThenGone()
    {
        Place(new Vector3(0f, 0f, 5f), new Vector3(1f, 0f, 6f));

        Step(PlayerButtons.Use);

        Shooter.State.Arsenal.ShotgunReserve.Should().Be(36);
        Shooter.Vitals.Pickups.Should().Be(0b110);
        Step(PlayerButtons.Use);
        Shooter.State.Arsenal.ShotgunReserve.Should().Be(36);
    }

    public void Dispose() => _simulation.Dispose();
}
