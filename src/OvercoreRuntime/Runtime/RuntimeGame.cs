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

    public RuntimeGame() : base("Overcore Game", true, GraphicsAPI.OpenTK)
    {
    }

    protected override void LoadContent()
    {
        // Initialize Virtual File System
        ProjectFiles.Initialize(AppContext.BaseDirectory);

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

        // ProjectFiles.Open finds it in pack or disk
        Logger.Info($"[Runtime] Loading scene: {startScenePath}");
        var gameObjects = SceneLoader.LoadScene(startScenePath);
        var scene = new Scene(startScenePath, gameObjects);
        SceneManager.OpenScene(scene);
        SceneManager.Start();

        // A standalone game always advances, so generated terrain collision belongs in the world from the start.
        Overcore.Terrain.TerrainRuntime.SetPhysicsEnabled(true);
        Overcore.Terrain.TerrainRuntime.SyncPhysics();
    }
}