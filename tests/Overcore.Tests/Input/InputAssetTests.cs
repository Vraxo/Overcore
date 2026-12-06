using Overcore.InputSystem;
using Overcore.Utils;
using Xunit;

namespace Overcore.Tests.InputActions;

public class InputAssetTests
{
    [Fact]
    public void YamlRoundTrip_PreservesIdsProcessorsInteractionsAndSchemes_ButNotRuntimeState()
    {
        using InputRuntime runtime = new();
        using InputActionAsset asset = InputActionDefaults.Create();
        asset["Gameplay/Interact"].Interaction = new() { Type = InputInteractionType.Hold, Duration = 0.75 };
        asset.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        string yaml = asset.ToYaml();
        using InputActionAsset loaded = InputActionAsset.FromYaml(yaml);
        Assert.Equal(yaml, loaded.ToYaml()); Assert.Equal(asset.Id, loaded.Id);
        Assert.Equal(asset["Gameplay/Move"].Bindings[0].Parts[0].Id, loaded["Gameplay/Move"].Bindings[0].Parts[0].Id);
        Assert.Equal(0.75, loaded["Gameplay/Interact"].Interaction.Duration);
        Assert.Equal(2, loaded.ControlSchemes.Count);
        Assert.False(loaded["Gameplay/Jump"].Enabled); Assert.False(loaded["Gameplay/Jump"].IsPressed);
        Assert.DoesNotContain("ActiveControl", yaml); Assert.DoesNotContain("OverridePath", yaml);
    }

    [Fact]
    public void BuiltInDefaults_HaveStableIdsForPersistentOverrides_WhileNewAuthoredAssetsAreDistinct()
    {
        using InputActionAsset first = InputActionDefaults.CreateBuiltIn(), nextSession = InputActionDefaults.CreateBuiltIn();
        InputAction jump = first["Gameplay/Jump"]; jump.ApplyBindingOverride(jump.Bindings[0].Id, "<Keyboard>/j");
        nextSession.LoadBindingOverridesFromJson(first.SaveBindingOverridesAsJson());
        Assert.Equal("<Keyboard>/j", nextSession["Gameplay/Jump"].Bindings[0].EffectivePath);
        Assert.Equal(first["Gameplay/Move"].Bindings[0].Parts[0].Id, nextSession["Gameplay/Move"].Bindings[0].Parts[0].Id);
        using InputActionAsset authored = InputActionDefaults.Create(), another = InputActionDefaults.Create();
        Assert.False(authored.Id == first.Id); Assert.False(authored.Id == another.Id);
    }

    [Fact]
    public void Clone_IsolatesSettingsStateAndCallbacks()
    {
        using InputRuntime runtime = new(); using InputActionAsset source = InputActionDefaults.Create();
        using InputActionAsset clone = source.Clone();
        bool sourceCalled = false; source["Gameplay/Jump"].Performed += _ => sourceCalled = true;
        clone["Gameplay/Jump"].Interaction.Duration = 2;
        clone["Gameplay/Jump"].Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0);
        Assert.False(sourceCalled); Assert.False(source["Gameplay/Jump"].IsPressed);
        Assert.Equal(0.4, source["Gameplay/Jump"].Interaction.Duration);
    }

    [Fact]
    public void UserOverrides_RoundTripByBindingId_WithoutChangingAuthoredYaml()
    {
        using InputActionAsset source = InputActionDefaults.Create(); string authored = source.ToYaml();
        InputAction action = source["Gameplay/Jump"];
        Guid id = action.Bindings[0].Id;
        action.ApplyBindingOverride(id, "<Keyboard>/j");
        Guid partId = source["Gameplay/Move"].Bindings[0].Parts[0].Id;
        source["Gameplay/Move"].ApplyBindingOverride(partId, "");
        string json = source.SaveBindingOverridesAsJson();
        using InputActionAsset target = InputActionAsset.FromYaml(authored);
        target.LoadBindingOverridesFromJson(json);
        Assert.Equal("<Keyboard>/j", target["Gameplay/Jump"].Bindings[0].EffectivePath);
        Assert.Equal("", target["Gameplay/Move"].Bindings[0].Parts[0].EffectivePath);
        Assert.Equal(authored, source.ToYaml()); Assert.Equal(authored, target.ToYaml());
        target.RemoveAllBindingOverrides();
        Assert.Equal("<Keyboard>/space", target["Gameplay/Jump"].Bindings[0].EffectivePath);
    }

    [Fact]
    public void InvalidOverrides_AreRejectedAtomically_AndOtherAssetsCannotApplyThem()
    {
        using InputActionAsset source = InputActionDefaults.Create();
        InputAction jump = source["Gameplay/Jump"]; Guid id = jump.Bindings[0].Id;
        jump.ApplyBindingOverride(id, "<Keyboard>/j");
        string json = source.SaveBindingOverridesAsJson();
        Assert.Throws<FormatException>(() => source.LoadBindingOverridesFromJson(json.Replace("/j", "invalid")));
        Assert.Equal("<Keyboard>/j", jump.Bindings[0].EffectivePath);
        using InputActionAsset unrelated = InputActionDefaults.Create();
        Assert.Throws<FormatException>(() => unrelated.LoadBindingOverridesFromJson(json));
    }

    [Fact]
    public void InvalidAssetVersionDuplicateIdsAndInvalidPaths_AreRejected()
    {
        using InputActionAsset source = InputActionDefaults.Create(); string yaml = source.ToYaml();
        Assert.Throws<FormatException>(() => InputActionAsset.FromYaml(yaml.Replace("Version: 1", "Version: 99")));
        Assert.Throws<FormatException>(() => InputActionAsset.FromYaml(yaml.Replace(source["Gameplay/Jump"].Id.ToString(), source["Gameplay/Move"].Id.ToString())));
        Assert.Throws<FormatException>(() => InputActionAsset.FromYaml(yaml.Replace("<Keyboard>/space", "Keyboard/space")));
    }

    [Fact]
    public void DiskAsset_SavesAtomicallyWithMeta_AndLoadsThroughProjectFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "OvercoreInput-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); string? previous = ProjectFiles.ProjectRoot;
        try
        {
            ProjectFiles.ProjectRoot = root;
            using InputActionAsset asset = InputActionDefaults.Create(); asset.Save("Input/Controls.inputactions");
            Assert.True(File.Exists(Path.Combine(root, "Input/Controls.inputactions.meta")));
            using InputActionAsset loaded = InputActionAsset.Load("Input/Controls.inputactions");
            Assert.Equal(asset.ToYaml(), loaded.ToYaml());
            Assert.Empty(Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories));
        }
        finally { ProjectFiles.ProjectRoot = previous; Directory.Delete(root, true); }
    }

    [Fact]
    public void InputActionsAndMetadata_AreIncludedInTheNormalGameAssetBundle()
    {
        string root = Path.Combine(Path.GetTempPath(), "OvercoreInputBundle-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using InputActionAsset source = InputActionDefaults.Create(); source.Save(Path.Combine(root, "Controls.inputactions"));
            string pak = Path.Combine(root, "Assets.pak"); Overcore.Core.AssetBundle.Create(pak, root);
            using Overcore.Core.AssetBundle bundle = Overcore.Core.AssetBundle.Load(pak)!;
            Assert.True(bundle.HasFile("Controls.inputactions")); Assert.True(bundle.HasFile("Controls.inputactions.meta"));
            using StreamReader reader = new(bundle.Open("Controls.inputactions")!);
            using InputActionAsset loaded = InputActionAsset.FromYaml(reader.ReadToEnd()); Assert.Equal(source.ToYaml(), loaded.ToYaml());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void BindingGroups_AllowSharedBindings_AndSelectTheActiveScheme()
    {
        using InputRuntime runtime = new(); using InputActionMap map = new("Gameplay");
        InputAction action = map.AddAction("Jump");
        action.AddBinding("<Keyboard>/space", "KeyboardMouse"); action.AddBinding("<Keyboard>/j", "Gamepad"); action.AddBinding("<Keyboard>/k");
        map.SetBindingMask("Gamepad"); map.Enable(runtime);
        runtime.QueueStateEvent(runtime.Keyboard, "space", 1, 0); runtime.Update(0); Assert.False(action.IsPressed);
        runtime.QueueStateEvent(runtime.Keyboard, "k", 1, 0.1); runtime.Update(0.1); Assert.True(action.IsPressed);
    }
}
