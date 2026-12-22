using Overcore;
using Overcore.Components;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Serialization;
using Overcore.Utils;
using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace OvercoreRuntime;

public class RuntimeGame : Engine
{
    private const string GameScriptsDll = "GameScripts.dll";
    private const string ConfigFile = "project.yaml";
    private Overcore.Addressables.SceneHandle? _startSceneHandle;

    public RuntimeGame() : base("Overcore Game", true, GraphicsAPI.OpenTK)
    {
    }

    protected override void LoadContent()
    {
        // Initialize Virtual File System and the Addressables catalog (if the build shipped split bundles).
        ProjectFiles.Initialize(AppContext.BaseDirectory);
        AssetService.Initialize(AppContext.BaseDirectory);
        AssetService.ResourceManager = ResourceManager;
        AssetService.SceneManager = SceneManager;

        ResourceManager.LoadInitialAssets();
        RegisterInternalComponents();
        LoadGameScripts();
        LoadProjectAndScene();
    }

    private void RegisterInternalComponents()
    {
        ComponentDeserializer.RegisterFactories(SceneLoader, ResourceManager);
    }

    private void LoadGameScripts()
    {
        string dllPath = Path.Combine(AppContext.BaseDirectory, GameScriptsDll);

        if (!File.Exists(dllPath))
        {
            return;
        }

        try
        {
            ScriptableObjectRegistry.RegisterBuiltIns();
            Assembly assembly = Assembly.LoadFrom(dllPath);
            var scriptTypes = assembly.GetTypes()
                .Where(t => typeof(Script).IsAssignableFrom(t) && !t.IsAbstract);

            foreach (Type type in scriptTypes)
            {
                SceneLoader.RegisterComponentFactory(type.Name, _ => (Component)Activator.CreateInstance(type)!);
            }

            var soTypes = assembly.GetTypes()
                .Where(t => typeof(ScriptableObject).IsAssignableFrom(t) && !t.IsAbstract);

            foreach (Type type in soTypes)
            {
                ScriptableObjectRegistry.Register(type);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"[Runtime] Failed to load game scripts: {ex.Message}");
        }
    }

    private void LoadProjectAndScene()
    {
        string configPath = Path.Combine(AppContext.BaseDirectory, ConfigFile);
        string startScenePath = "Scenes/Main.yaml";

        if (File.Exists(configPath))
        {
            try
            {
                var deserializer = new DeserializerBuilder()
                    .WithNamingConvention(PascalCaseNamingConvention.Instance)
                    .Build();

                var config = deserializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(configPath));

                if (config.TryGetValue("StartScene", out string? configuredScene) && !string.IsNullOrEmpty(configuredScene))
                {
                    startScenePath = configuredScene;
                }
            }
            catch { }
        }

        // Loading through AssetService acquires the start scene's bundle (and its dependency closure)
        // for split-bundle builds, and falls back to disk for loose and legacy Assets.pak builds.
        Logger.Info($"[Runtime] Loading scene: {startScenePath}");
        try
        {
            _startSceneHandle = AssetService.LoadSceneAsync(startScenePath, LoadSceneMode.Single)
                .GetAwaiter().GetResult();

            if (_startSceneHandle is null)
            {
                Logger.Error($"[Runtime] Could not load start scene '{startScenePath}'.");
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"[Runtime] Failed to load start scene '{startScenePath}': {ex.Message}");
            return;
        }

        // A standalone game always advances, so generated terrain collision belongs in the world from the start.
        Overcore.Terrain.TerrainRuntime.SetPhysicsEnabled(true);
        Overcore.Terrain.TerrainRuntime.SyncPhysics();
    }
}