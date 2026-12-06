using Overcore.Components;
using Overcore.Core;
using Overcore.InputSystem;
using Overcore.Serialization;
using Overcore.Utils;
using Xunit;

namespace Overcore.Tests.Scenes;

public class InputAssetReferenceTests
{
    [Fact]
    public void SceneRoundTrip_PreservesPlayerConfigurationAssetGuidAndUiModuleReference()
    {
        string root = Path.Combine(Path.GetTempPath(), "OvercoreInputScene-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); string? previous = ProjectFiles.ProjectRoot;
        try
        {
            ProjectFiles.ProjectRoot = root;
            using InputActionAsset asset = InputActionDefaults.Create();
            string path = Path.Combine(root, "Input/Controls.inputactions"); asset.Save(path);
            string guid = AssetMeta.GetOrCreate(path);
            GameObject actor = new("Actor");
            PlayerInput player = actor.AddComponent(new PlayerInput { ActionsPath = path, DefaultActionMap = "UI", AutoSwitchControlSchemes = false });
            GameObject canvas = new("Canvas"); canvas.AddComponent(new Canvas());
            canvas.AddComponent(new InputSystemUIInputModule { PlayerInput = player });
            SceneSerializer serializer = new(); string yaml = serializer.SerializeSceneToString([actor, canvas]);
            Assert.Contains(guid, yaml); Assert.Contains("Input/Controls.inputactions", yaml);
            Assert.DoesNotContain("CurrentActionMap", yaml); Assert.DoesNotContain("PairedDevices", yaml);

            SceneLoader loader = new(null!); ComponentDeserializer.RegisterFactories(loader, null!);
            List<GameObject> loaded = loader.LoadSceneFromYaml(yaml);
            PlayerInput restored = loaded.Single(gameObject => gameObject.Name == "Actor").GetComponent<PlayerInput>()!;
            InputSystemUIInputModule module = loaded.Single(gameObject => gameObject.Name == "Canvas").GetComponent<InputSystemUIInputModule>()!;
            Assert.Equal(guid, restored.ActionsGuid); Assert.Equal("Input/Controls.inputactions", restored.ActionsPath);
            Assert.Equal("UI", restored.DefaultActionMap); Assert.False(restored.AutoSwitchControlSchemes);
            Assert.Same(restored, module.PlayerInput);

            // A move with its sidecar should resolve by identity, without editing the scene's old path.
            string renamed = Path.Combine(root, "Input/Renamed.inputactions"); File.Move(path, renamed); File.Move(path + ".meta", renamed + ".meta");
            List<GameObject> moved = loader.LoadSceneFromYaml(yaml);
            Assert.Equal("Input/Renamed.inputactions", moved.Single(gameObject => gameObject.Name == "Actor").GetComponent<PlayerInput>()!.ActionsPath);
        }
        finally { ProjectFiles.ProjectRoot = previous; Directory.Delete(root, true); }
    }
}
