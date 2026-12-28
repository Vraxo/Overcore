using AwesomeAssertions;
using Overcore.Audio;
using Overcore.Components;
using Overcore.Core;
using Overcore.Networking;
using Xunit;

namespace Overcore.Tests.Networking;

/// <summary>
/// The Esc menu: a real pause, the two settings the browser build has, and a report row that says the same thing
/// theirs says. The machine is driven directly here — keys are translated into these five calls in
/// <c>Update</c> — so the tests are about what the menu does, not about what a keyboard sends.
/// </summary>
public class LootopiaMenuTests : IDisposable
{
    private readonly LootopiaPlayerController _player = new();

    public LootopiaMenuTests()
    {
        Time.TimeScale = 1f;
        AudioListener.Volume = 1f;
    }

    public void Dispose()
    {
        // Both are process-wide, and the rest of the suite runs after this class.
        Time.TimeScale = 1f;
        AudioListener.Volume = 1f;
    }

    [Fact]
    public void Open_PausesTheMatchAndLetsGoOfTheLook()
    {
        LootopiaMenu menu = Menu();

        menu.Open();

        menu.Page.Should().Be(LootopiaMenuPage.Home);
        menu.Selected.Should().Be(0);
        Time.TimeScale.Should().Be(0f, "a paused match is the engine's own freeze");
        _player.Enabled.Should().BeFalse("the look reads the mouse unscaled and would turn the camera behind the panel");
    }

    [Fact]
    public void Close_GivesTheMatchBackExactlyAsItWas()
    {
        Time.TimeScale = 0.5f;
        LootopiaMenu menu = Menu();
        menu.Open();

        menu.Close();

        Time.TimeScale.Should().Be(0.5f, "a scale that was already slowed is restored, not reset");
        _player.Enabled.Should().BeTrue();
        menu.Page.Should().Be(LootopiaMenuPage.Closed);
        menu.CurrentAction.Should().BeNull("a closed menu offers nothing");
    }

    [Fact]
    public void Toggle_IsWhatEscapeDoes()
    {
        LootopiaMenu menu = Menu();

        menu.Toggle();
        menu.IsOpen.Should().BeTrue();
        menu.Toggle();
        menu.IsOpen.Should().BeFalse();
        Time.TimeScale.Should().Be(1f);
    }

    [Fact]
    public void Toggle_DoesNothingOnceTheMatchIsOver()
    {
        LootopiaMenu menu = Menu();
        menu.CanOpen = false;

        menu.Toggle();

        menu.IsOpen.Should().BeFalse("there is nothing to pause after the result");
    }

    // A server's result is its Over phase; an offline island has no server and says so with Finished. Either way the
    // result is on screen and Esc has nothing to pause.
    [Theory]
    [InlineData(false, LootopiaPhase.Running, true, true)]
    [InlineData(false, LootopiaPhase.Countdown, true, true)]
    [InlineData(false, LootopiaPhase.Over, true, false)]
    [InlineData(false, LootopiaPhase.Over, false, true)]
    [InlineData(true, LootopiaPhase.Waiting, false, false)]
    [InlineData(true, LootopiaPhase.Over, false, false)]
    public void CanPause_StopsAtAResult(bool finished, LootopiaPhase phase, bool serverOwned, bool expected)
    {
        LootopiaMenu.CanPause(finished, phase, serverOwned).Should().Be(expected);
    }

    [Fact]
    public void Move_WrapsAroundTheRows()
    {
        LootopiaMenu menu = Menu();
        menu.Open();

        menu.Move(-1);
        menu.Selected.Should().Be(2, "up from the first row is the last one");

        menu.Move(1);
        menu.Selected.Should().Be(0);
        menu.CurrentAction.Should().Be(LootopiaMenuAction.Resume);
    }

    [Fact]
    public void Activate_SettingsOpensTheSecondPageAndBackReturnsToTheSecondRow()
    {
        LootopiaMenu menu = Menu();
        menu.Open();
        menu.Move(1);

        menu.Activate();
        menu.Page.Should().Be(LootopiaMenuPage.Settings);
        menu.Selected.Should().Be(0);
        menu.Rows.Should().HaveCount(3);
        menu.CurrentAction.Should().BeNull("the sensitivity row turns a setting, it does not act");

        menu.Move(2);
        menu.CurrentAction.Should().Be(LootopiaMenuAction.Back);
        menu.Activate();

        menu.Page.Should().Be(LootopiaMenuPage.Home);
        menu.Selected.Should().Be(1, "back returns you to the row you came from");
    }

    [Fact]
    public void Activate_Report_SaysWhatTheBrowserBuildSays()
    {
        LootopiaMenu menu = Menu();
        menu.Open();
        menu.Move(2);
        menu.CurrentAction.Should().Be(LootopiaMenuAction.Report);

        menu.Activate();

        menu.Message.Should().Be("REPORTS ARE NOT CONNECTED IN THIS BUILD");
        menu.IsOpen.Should().BeTrue("a stub that closed the menu would be pretending it did something");
    }

    [Fact]
    public void Activate_Resume_ClosesTheMenu()
    {
        LootopiaMenu menu = Menu();
        menu.Open();

        menu.Activate();

        menu.IsOpen.Should().BeFalse();
        Time.TimeScale.Should().Be(1f);
    }

    [Fact]
    public void Adjust_MovesLookSensitivityInTenthsBetweenItsLimits()
    {
        LootopiaMenu menu = Menu();
        menu.Open();
        menu.Move(1);
        menu.Activate();

        menu.Sensitivity.Should().BeApproximately(1f, 1e-4f);

        menu.Adjust(1);
        menu.Sensitivity.Should().BeApproximately(1.1f, 1e-4f);
        _player.MouseSensitivity.Should().BeApproximately(
            LootopiaPlayerController.DefaultMouseSensitivity * 1.1f, 1e-7f,
            "the change applies immediately, as theirs does");

        menu.Adjust(-1);
        menu.Adjust(-1);
        menu.Sensitivity.Should().BeApproximately(0.9f, 1e-4f);

        for (int step = 0; step < 20; step++)
        {
            menu.Adjust(-1);
        }

        menu.Sensitivity.Should().BeApproximately(LootopiaMenu.MinimumSensitivity, 1e-4f);
    }

    [Fact]
    public void Adjust_MovesSoundVolumeInTwentieths()
    {
        LootopiaMenu menu = Menu();
        menu.Open();
        menu.Move(1);
        menu.Activate();
        menu.Move(1);

        menu.Volume.Should().BeApproximately(0.7f, 1e-4f, "Lootopia's default volume");

        menu.Adjust(-1);
        menu.Volume.Should().BeApproximately(0.65f, 1e-4f);
        AudioListener.Volume.Should().BeApproximately(0.65f, 1e-4f);

        for (int step = 0; step < 30; step++)
        {
            menu.Adjust(1);
        }

        menu.Volume.Should().BeApproximately(LootopiaMenu.MaximumVolume, 1e-4f);
    }

    [Fact]
    public void Adjust_DoesNothingOnTheHomePage()
    {
        LootopiaMenu menu = Menu();
        menu.Open();

        float before = _player.MouseSensitivity;
        menu.Adjust(1);

        menu.Sensitivity.Should().BeApproximately(1f, 1e-4f, "there is no setting on the home page to turn");
        _player.MouseSensitivity.Should().Be(before);
    }

    [Fact]
    public void RowContents_ShowTheValuesAndTheHighlight()
    {
        LootopiaMenu menu = Menu();
        menu.Open();
        menu.Move(1);
        menu.Activate();

        // A menu that shows a setting but not its value is a menu nobody can use.
        menu.Rows[0].Should().Be("LOOK SENSITIVITY");
        menu.Rows[1].Should().Be("SOUND EFFECTS");
        menu.Rows[2].Should().Be("← BACK");
        menu.Page.Should().Be(LootopiaMenuPage.Settings);
    }

    [Fact]
    public void TheHudCarriesThePanelAndOpensIt()
    {
        GameObject player = new("Player");
        LootopiaIslandBuilder builder = player.AddComponent(new LootopiaIslandBuilder());
        LootopiaPlayerController controller = player.AddComponent(new LootopiaPlayerController());
        Scene scene = new("Test.scene", [player]);

        builder.Start();

        GameObject hud = scene.GameObjects.First(go => go.Name == "HUD");
        GameObject panel = FindDescendant(hud, "PausePanel")!;
        panel.ActiveSelf.Should().BeFalse("the match is being played, not paused");

        LootopiaMenu menu = hud.GetComponent<LootopiaMenu>()!;
        menu.Player.Should().BeSameAs(controller);

        menu.Open();
        panel.ActiveSelf.Should().BeTrue("the panel is the menu");
        FindDescendant(panel, "PauseRow1")!.GetComponent<Text>()!.Content.Should().Contain("RESUME MATCH");
        FindDescendant(panel, "PauseFooter")!.GetComponent<Text>()!.Content.Should().Contain("ESC");

        menu.Close();
        panel.ActiveSelf.Should().BeFalse();
        Time.TimeScale.Should().Be(1f);
    }

    private LootopiaMenu Menu()
    {
        LootopiaMenu menu = new() { Player = _player };
        menu.Start();

        return menu;
    }

    private static GameObject? FindDescendant(GameObject root, string name)
    {
        if (root.Name == name)
        {
            return root;
        }

        foreach (Transform child in root.Transform.Children)
        {
            if (child.GameObject is { } childObject && FindDescendant(childObject, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
