using AwesomeAssertions;
using Overcore.Addressables;
using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Serialization;
using Overcore.Utils;
using System.Text;
using Xunit;

namespace Overcore.Tests;

/// <summary>
/// Headless coverage for the content-delivery layer: dependency graph, CHPK v2 bundles,
/// the content catalog, ref-counted async handles, and additive scene loading.
/// </summary>
[Collection("Addressables")]
public sealed class AddressablesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Overcore.Addressables.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _output;

    public AddressablesTests()
    {
        Directory.CreateDirectory(_root);
        _output = Path.Combine(_root, "Build");
    }

    public void Dispose()
    {
        ProjectFiles.ClearBundles();
        ProjectFiles.ProjectRoot = null;
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void WriteAsset(string relativePath, string content, string? guid = null)
    {
        string full = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, Encoding.UTF8);
        if (guid is not null)
        {
            File.WriteAllText(full + ".meta", "guid: " + guid + Environment.NewLine);
        }
    }

    private void CreateSampleProject()
    {
        const string itemGuid = "11111111111111111111111111111111";
        const string prefabGuid = "22222222222222222222222222222222";

        WriteAsset("Assets/Data/ItemData.asset", "Name: IronSword\nDamage: 12\n", itemGuid);
        WriteAsset("Assets/Textures/goblin.png", "fake-png-bytes", "33333333333333333333333333333333");
        WriteAsset("Assets/Prefabs/Goblin.prefab",
            $"GameObjects:\n- Name: Goblin\n  Asset: {itemGuid}\n  Path: Assets/Textures/goblin.png\n", prefabGuid);
        WriteAsset("Assets/Scenes/Main.yaml", $"GameObjects:\n- Name: Root\n  Prefab: {prefabGuid}\n");
        WriteAsset("project.yaml", "Name: Sample\nStartScene: Scenes/Main.yaml\n");

        AddressablesConfig config = new()
        {
            Groups =
            [
                new AddressGroup
                {
                    Name = "Characters",
                    Entries = [new AddressEntry { Address = "Enemies/Goblin", Path = "Assets/Prefabs/Goblin.prefab", Labels = ["Enemy"] }]
                },
                new AddressGroup
                {
                    Name = "Data",
                    Entries = [new AddressEntry { Address = "Items/Sword", Path = "Assets/Data/ItemData.asset", Labels = ["Item"] }]
                }
            ]
        };
        config.Save(Path.Combine(_root, AddressablesConfig.FileName));
    }

    [Fact]
    public void DependencyGraphFollowsGuidsPathsAndGltfUris()
    {
        WriteAsset("Assets/Textures/albedo.png", "png", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        WriteAsset("Assets/Models/box.bin", "bin");
        WriteAsset("Assets/Models/Box.gltf",
            "{\"buffers\":[{\"uri\":\"box.bin\"}],\"images\":[{\"uri\":\"../Textures/albedo.png\"}]}");
        WriteAsset("Assets/Data/Config.asset", "Texture: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        WriteAsset("Assets/Scenes/Main.yaml", "Asset: bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\nPath: Assets/Models/Box.gltf\n");

        AssetDependencyGraph graph = AssetDependencyGraph.Build(_root);

        graph.GetDependencies("Assets/Scenes/Main.yaml").Should().Contain("Assets/Data/Config.asset");
        graph.GetDependencies("Assets/Scenes/Main.yaml").Should().Contain("Assets/Models/Box.gltf");
        graph.GetDependencies("Assets/Data/Config.asset").Should().Contain("Assets/Textures/albedo.png");
        graph.GetDependencies("Assets/Models/Box.gltf").Should().Contain("Assets/Models/box.bin");
        graph.GetDependencies("Assets/Models/Box.gltf").Should().Contain("Assets/Textures/albedo.png");
        graph.GetClosure(["Assets/Scenes/Main.yaml"]).Should().HaveCount(5);
        graph.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void DependencyGraphReportsMissingReferencesAndCycles()
    {
        WriteAsset("Assets/A.yaml", "Path: Assets/B.yaml\nAsset: deadbeefdeadbeefdeadbeefdeadbeef\n");
        WriteAsset("Assets/B.yaml", "Path: Assets/A.yaml\n");

        AssetDependencyGraph graph = AssetDependencyGraph.Build(_root);

        graph.Warnings.Should().Contain(w => w.Contains("deadbeef"));
        graph.Warnings.Should().Contain(w => w.Contains("Dependency cycle"));
    }

    [Fact]
    public void BundleV2RoundTripsDependenciesHashesAndCompression()
    {
        string largeText = string.Concat(Enumerable.Repeat("compressible-asset-payload-", 500));
        WriteAsset("Assets/Data/big.txt", largeText);
        string payloadPath = Path.Combine(_root, "Assets", "Data", "big.txt");

        string bundlePath = Path.Combine(_output, "test.pak");
        AssetBundle.CreateBundle(bundlePath, "test.pak", ["dep.pak"],
            new Dictionary<string, string> { ["Assets/Data/big.txt"] = payloadPath });

        using AssetBundle? bundle = AssetBundle.Load(bundlePath);
        bundle.Should().NotBeNull();
        bundle!.Name.Should().Be("test.pak");
        bundle.Dependencies.Should().ContainSingle().Which.Should().Be("dep.pak");
        bundle.HasFile("Assets/Data/big.txt").Should().BeTrue();
        bundle.GetEntryHash("Assets/Data/big.txt").Should().HaveLength(16);

        using Stream? stream = bundle.Open("Assets/Data/big.txt");
        stream.Should().NotBeNull();
        using var reader = new StreamReader(stream!);
        reader.ReadToEnd().Should().Be(largeText);
    }

    [Fact]
    public void BuilderEmitsDeterministicSplitBundlesAndCatalog()
    {
        CreateSampleProject();

        BundleBuildResult first = AddressablesBuilder.Build(new BundleBuildOptions
        {
            ProjectRoot = _root,
            OutputDirectory = _output
        });

        first.Warnings.Should().BeEmpty();
        first.BundleCount.Should().BeGreaterThanOrEqualTo(3);
        first.Catalog.FindByAddress("Enemies/Goblin").Should().NotBeNull();
        first.Catalog.FindByAddress("Items/Sword").Should().NotBeNull();
        first.Catalog.FindByGuid("11111111111111111111111111111111")!.Path.Should().Be("Assets/Data/ItemData.asset");

        // The scene (Scenes group) and prefab (Characters group) live in separate bundles,
        // so the scene bundle must declare a dependency on the prefab bundle.
        CatalogAsset goblin = first.Catalog.FindByAddress("Enemies/Goblin")!;
        CatalogAsset scene = first.Catalog.FindByPath("Assets/Scenes/Main.yaml")!;
        scene.Bundle.Should().NotBe(goblin.Bundle);
        first.Catalog.FindBundle(scene.Bundle)!.Dependencies.Should().Contain(goblin.Bundle);

        string[] before = Directory.GetFiles(_output, "*.pak").OrderBy(p => p).ToArray();
        BundleBuildResult second = AddressablesBuilder.Build(new BundleBuildOptions
        {
            ProjectRoot = _root,
            OutputDirectory = _output
        });

        second.BundleCount.Should().Be(first.BundleCount);
        Directory.GetFiles(_output, "*.pak").OrderBy(p => p).ToArray().Should().Equal(before);
        second.Catalog.FindByAddress("Enemies/Goblin")!.Bundle.Should().Be(goblin.Bundle);
    }

    [Fact]
    public async Task AssetServiceLoadsTypedHandlesFromBundlesAndReleasesBundlesByRefCount()
    {
        CreateSampleProject();
        BundleBuildResult built = AddressablesBuilder.Build(new BundleBuildOptions
        {
            ProjectRoot = _root,
            OutputDirectory = _output
        });

        // Delete the loose assets: everything must come out of the split bundles.
        File.Delete(Path.Combine(_root, "Assets", "Data", "ItemData.asset"));
        File.Delete(Path.Combine(_root, "Assets", "Prefabs", "Goblin.prefab"));

        using AssetService service = new();
        service.Initialize(_output, built.Catalog);

        AssetHandle<string> text = await service.LoadTextAsync("Items/Sword");
        text.Value.Should().Contain("IronSword");
        service.LoadedBundleRefCounts.Should().NotBeEmpty();

        AssetHandle<string> second = await service.LoadTextAsync("Items/Sword");
        second.Value.Should().BeSameAs(text.Value); // shared cache instance
        service.ActiveHandleKeys.Should().ContainSingle();

        text.Release();
        service.LoadedBundleRefCounts.Should().NotBeEmpty(); // second handle still holds the bundle
        second.Dispose();
        service.LoadedBundleRefCounts.Should().BeEmpty();
        service.ActiveHandleKeys.Should().BeEmpty();
        text.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task AssetServiceSupportsCustomLoadersAndLooseEditorSimulation()
    {
        CreateSampleProject();
        using AssetService service = new();
        service.Initialize(_root);
        service.RegisterLoader<int>((bytes, _) => bytes.Length);

        AssetHandle<int> length = await service.LoadAssetAsync<int>("Items/Sword");
        length.Value.Should().BeGreaterThan(0);

        AssetHandle<string> byPath = await service.LoadTextAsync("Data/ItemData.asset");
        byPath.Value.Should().Contain("IronSword");

        AssetHandle<string> byGuid = await service.LoadTextAsync("11111111111111111111111111111111");
        byGuid.Value.Should().BeSameAs(byPath.Value);

        await Assert.ThrowsAsync<FileNotFoundException>(() => service.LoadTextAsync("Does/Not/Exist"));
    }

    [Fact]
    public async Task SceneManagerSupportsAdditiveAsyncLoadingAndUnloading()
    {
        WriteAsset("Assets/Scenes/Base.yaml", "GameObjects:\n- Name: BaseObject\n");
        WriteAsset("Assets/Scenes/AddOn.yaml", "GameObjects:\n- Name: AddOnObject\n");

        ProjectFiles.ProjectRoot = _root;
        using SceneManager manager = new() { SceneLoader = new SceneLoader(new TestResourceManager()) };
        Scene? baseScene = await manager.LoadSceneAsync("Assets/Scenes/Base.yaml");
        baseScene.Should().NotBeNull();
        manager.Start();

        Scene? addOn = await manager.LoadSceneAsync("Assets/Scenes/AddOn.yaml", LoadSceneMode.Additive);
        addOn.Should().NotBeNull();
        manager.OpenScenes.Should().HaveCount(2);
        manager.GameObjects.Select(go => go.Name).Should().Contain(new[] { "BaseObject", "AddOnObject" });
        addOn!.IsStarted.Should().BeTrue();

        (await manager.UnloadSceneAsync(addOn)).Should().BeTrue();
        manager.OpenScenes.Should().ContainSingle();
        manager.GameObjects.Select(go => go.Name).Should().Contain("BaseObject");
        manager.GameObjects.Select(go => go.Name).Should().NotContain("AddOnObject");
    }

    private sealed class TestResourceManager : ResourceManagerBase
    {
        public override void LoadInitialAssets() { }
        public override ITexture GetTexture(string name) => null!;
        public override Skybox GetSkybox(string name) => null!;
        public override AudioClip GetAudioClip(string name) => null!;
        public override void Dispose() { }
    }
}
