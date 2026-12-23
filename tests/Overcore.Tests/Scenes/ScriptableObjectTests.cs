using AwesomeAssertions;
using Overcore.Attributes;
using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;
using Overcore.Utils;
using System.Numerics;
using Xunit;

namespace Overcore.Tests.Scenes;

/// <summary>
/// The data-asset layer: <see cref="ScriptableObject"/> instances, the <c>.asset</c> YAML file, the
/// shared-instance cache, the registry a <c>Type:</c> line resolves through, and the Create menu a
/// <see cref="CreateAssetMenuAttribute"/> builds.
/// </summary>
public sealed class ScriptableObjectTests : IDisposable
{
    private sealed class ItemData : ScriptableObject
    {
        public int Damage { get; set; } = 10;
        public float Weight { get; set; }
        public bool Equippable { get; set; } = true;
        public string Description { get; set; } = string.Empty;
        public Vector3 SpawnOffset { get; set; } = new(0f, 1f, 0f);
        public LayerMask Layers { get; set; }
        [HideInInspector]
        public string EditorOnly { get; set; } = "secret";
        public ItemData? UpgradeTo { get; set; }
        public PrefabAsset? SpawnPrefab { get; set; }
    }

    [CreateAssetMenu("Items/Weapon", "NewWeapon", 1)]
    private sealed class WeaponData : ScriptableObject
    {
        public float Damage { get; set; }
    }

    private sealed class MeleeData : ScriptableObject
    {
        public int Swing { get; set; }
    }

    private sealed class TrackedData : ScriptableObject
    {
        // Hidden: lifecycle state is not data, and a serialized count would make the loaded instance's
        // counts depend on what the original held.
        [HideInInspector]
        public int EnabledCount { get; private set; }

        [HideInInspector]
        public int ValidatedCount { get; private set; }

        public override void OnEnable() => EnabledCount++;
        public override void OnValidate() => ValidatedCount++;
    }

    private readonly string? _previousRoot;
    private TempAssets _assets = null!;

    public ScriptableObjectTests()
    {
        _previousRoot = ProjectFiles.ProjectRoot;
        ScriptableObjectRegistry.Clear();
        ScriptableObjectAsset.ClearCache();
    }

    public void Dispose()
    {
        _assets?.Dispose();
        ProjectFiles.ProjectRoot = _previousRoot;
        ScriptableObjectRegistry.Clear();
        ScriptableObjectAsset.ClearCache();
    }

    private TempAssets NewProject(out string root)
    {
        _assets = new TempAssets();
        root = _assets.Root;
        ProjectFiles.ProjectRoot = root;
        return _assets;
    }

    [Fact]
    public void CreateInstance_MakesATransientInstance_AndEnablesIt()
    {
        TrackedData data = ScriptableObject.CreateInstance<TrackedData>();

        data.EnabledCount.Should().Be(1, "CreateInstance runs OnEnable, the way a loaded asset does");
        data.Name.Should().Be(string.Empty);
        data.AssetGuid.Should().Be(string.Empty);
        data.IsAsset.Should().BeFalse("a freshly created instance is not backed by a file yet");
    }

    [Fact]
    public void Instantiate_ClonesValues_AndEnablesTheClone()
    {
        TrackedData original = ScriptableObject.CreateInstance<TrackedData>();

        TrackedData clone = ScriptableObject.Instantiate(original);

        clone.Should().NotBeSameAs(original);
        clone.EnabledCount.Should().Be(2, "the clone carries the copied state, then runs its own OnEnable");
    }

    [Fact]
    public void Instantiate_OfAnAsset_ClearsTheAssetLink()
    {
        using TempAssets assets = NewProject(out _);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset handle = ScriptableObjectAsset.Create<ItemData>(assets.Path("Sword.asset"));
        ItemData shared = handle.Load<ItemData>()!;
        shared.Damage = 42;

        ItemData copy = ScriptableObject.Instantiate(shared);

        copy.Should().NotBeSameAs(shared);
        copy.Damage.Should().Be(42, "the clone carries the original's values");
        copy.IsAsset.Should().BeFalse("a clone is its own object, not a link to the file");
        shared.IsAsset.Should().BeTrue();
    }

    [Fact]
    public void LoadFromString_EnablesAndValidatesTheAssetOnce()
    {
        using TempAssets assets = NewProject(out _);
        ScriptableObjectRegistry.Register(typeof(TrackedData));

        string yaml = new ScriptableObjectSerializer().SerializeToString(ScriptableObject.CreateInstance<TrackedData>());

        // LoadFromString resolves the type through the registry and returns the base; the cast is what a
        // caller of the API does with the result.
        TrackedData? loaded = new ScriptableObjectSerializer().LoadFromString(yaml) as TrackedData;

        loaded.Should().NotBeNull();
        loaded!.EnabledCount.Should().Be(1, "loading enables the asset once");
        loaded.ValidatedCount.Should().Be(1, "loading validates the asset once");
    }

    [Fact]
    public void Registry_ResolvesClassNames_AndRejectsNonAssets()
    {
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectRegistry.TryGet(nameof(ItemData), out Type? type).Should().BeTrue();
        type.Should().Be(typeof(ItemData));
        ScriptableObjectRegistry.TryGet("Unknown", out _).Should().BeFalse();
        ScriptableObjectRegistry.AllTypes.Should().ContainSingle().Which.Should().Be(typeof(ItemData));

        Action registerNonAsset = () => ScriptableObjectRegistry.Register(typeof(GameObject));
        registerNonAsset.Should().Throw<ArgumentException>("only concrete data-asset types may be registered");
    }

    [Fact]
    public void Serializer_OmitsDefaultValues_AndRoundTripsTheRest()
    {
        using TempAssets assets = NewProject(out _);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ItemData item = ScriptableObject.CreateInstance<ItemData>();
        item.Name = "IronSword";
        item.Damage = 33;
        item.Description = "Heavy.";
        item.SpawnOffset = new Vector3(0.5f, 0f, 0f);
        item.Layers = new LayerMask(7);

        string yaml = new ScriptableObjectSerializer().SerializeToString(item);

        yaml.Should().Contain("Type: ItemData").And.Contain("Name: IronSword");
        yaml.Should().Contain("Damage: 33");
        yaml.Should().Contain("Description: Heavy.");
        yaml.Should().NotContain("Weight:", "the default 0 is not written");
        yaml.Should().NotContain("Equippable:", "the default true is not written");
        yaml.Should().NotContain("EditorOnly", "HideInInspector keeps the value out of the file");

        ItemData? loaded = new ScriptableObjectSerializer().LoadFromString(yaml, "guid1", "Items/IronSword.asset") as ItemData;
        loaded.Should().NotBeNull();
        loaded!.Name.Should().Be("IronSword");
        loaded.Damage.Should().Be(33);
        loaded.Weight.Should().Be(0f);
        loaded.Equippable.Should().BeTrue();
        loaded.Description.Should().Be("Heavy.");
        loaded.SpawnOffset.Should().Be(new Vector3(0.5f, 0f, 0f));
        loaded.Layers.Should().Be(new LayerMask(7));
        loaded.AssetGuid.Should().Be("guid1");
        loaded.AssetPath.Should().Be("Items/IronSword.asset");
    }

    [Fact]
    public void Serializer_RejectsAnUnknownType()
    {
        using TempAssets assets = NewProject(out _);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ItemData item = ScriptableObject.CreateInstance<ItemData>();
        string yaml = new ScriptableObjectSerializer().SerializeToString(item)
            .Replace("Type: ItemData", "Type: NotRegistered");

        new ScriptableObjectSerializer().LoadFromString(yaml).Should().BeNull();
    }

    [Fact]
    public void Create_WritesFileAndMeta_AndLoadReturnsTheCachedSharedInstance()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset handle = ScriptableObjectAsset.Create<ItemData>(
            "Items/Sword.asset", root);

        File.Exists(Path.Combine(root, "Items/Sword.asset")).Should().BeTrue();
        File.Exists(Path.Combine(root, "Items/Sword.asset" + AssetMeta.Suffix)).Should().BeTrue();
        handle.AssetGuid.Should().HaveLength(32);

        ItemData first = handle.Load<ItemData>()!;
        ItemData second = handle.Load<ItemData>()!;

        first.Should().BeSameAs(second, "every reference to the asset sees the same instance");
        first.Name.Should().Be("Sword");
        first.AssetPath.Should().Be("Items/Sword.asset");
        first.AssetGuid.Should().Be(handle.AssetGuid);
    }

    [Fact]
    public void Invalidate_ForcesAReReadFromDisk()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset handle = ScriptableObjectAsset.Create<ItemData>("Sword.asset", root);
        ItemData shared = handle.Load<ItemData>()!;
        shared.Damage = 55;

        // An edit made elsewhere (another editor window) rewrites the file; invalidating makes the cache let go.
        ItemData onDisk = ScriptableObject.CreateInstance<ItemData>();
        onDisk.Name = "Sword";
        onDisk.Damage = 11;
        new ScriptableObjectSerializer().Save(onDisk, Path.Combine(root, "Sword.asset"));

        ScriptableObjectAsset.Invalidate(handle.AssetGuid, handle.AssetPath);
        ItemData reloaded = handle.Load<ItemData>()!;

        reloaded.Should().NotBeSameAs(shared);
        reloaded.Damage.Should().Be(11, "the value on disk, not the one the cached instance held");
    }

    [Fact]
    public void Instantiate_FromHandle_ReturnsACloneNotTheSharedInstance()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset handle = ScriptableObjectAsset.Create<ItemData>("Sword.asset", root);
        ItemData shared = handle.Load<ItemData>()!;
        shared.Damage = 77;

        ItemData clone = handle.Instantiate<ItemData>()!;

        clone.Should().NotBeSameAs(shared);
        clone.Damage.Should().Be(77);
        shared.Damage.Should().Be(77, "the shared instance is untouched by the clone");
        shared.IsAsset.Should().BeTrue();
        clone.IsAsset.Should().BeFalse();
    }

    [Fact]
    public void AssetReferences_RoundTripThroughTheFile_AndResolveToSharedInstances()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset sword = ScriptableObjectAsset.Create<ItemData>("Items/Sword.asset", root);
        ScriptableObjectAsset shield = ScriptableObjectAsset.Create<ItemData>("Items/Shield.asset", root);

        ItemData swordData = sword.Load<ItemData>()!;
        ItemData shieldData = shield.Load<ItemData>()!;
        swordData.UpgradeTo = shieldData;

        new ScriptableObjectSerializer().Save(swordData, Path.Combine(root, "Items/Sword.asset"));

        // Forget everything and read the file back: the link must come from disk.
        ScriptableObjectAsset.ClearCache();

        ItemData loadedSword = ScriptableObjectAsset.FromPath("Items/Sword.asset", root).Load<ItemData>()!;
        ItemData loadedShield = ScriptableObjectAsset.FromPath("Items/Shield.asset", root).Load<ItemData>()!;

        loadedSword.UpgradeTo.Should().BeSameAs(loadedShield,
            "the reference names the file, and both loads get the same shared instance");
    }

    [Fact]
    public void CyclicAssetReferences_LoadToTheSamePartiallyInitializedInstances()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset a = ScriptableObjectAsset.Create<ItemData>("Items/A.asset", root);
        ScriptableObjectAsset b = ScriptableObjectAsset.Create<ItemData>("Items/B.asset", root);

        ItemData aData = a.Load<ItemData>()!;
        ItemData bData = b.Load<ItemData>()!;
        aData.UpgradeTo = bData;
        bData.UpgradeTo = aData;

        new ScriptableObjectSerializer().Save(aData, Path.Combine(root, "Items/A.asset"));
        new ScriptableObjectSerializer().Save(bData, Path.Combine(root, "Items/B.asset"));
        ScriptableObjectAsset.ClearCache();

        ItemData loadedA = a.Load<ItemData>()!;
        ItemData loadedB = b.Load<ItemData>()!;

        loadedA.UpgradeTo.Should().BeSameAs(loadedB, "A's link resolves to the one B instance");
        loadedB.UpgradeTo.Should().BeSameAs(loadedA, "B's link resolves back to the same A instance");
    }

    [Fact]
    public void Resources_LoadsByPath_WithOrWithoutExtension_AndCachesTheInstance()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset.Create<ItemData>("Items/Sword.asset", root);

        ItemData byPath = Resources.Load<ItemData>("Items/Sword.asset")!;
        ItemData byName = Resources.Load<ItemData>("Items/Sword")!;

        byPath.Should().BeSameAs(byName, "the extension is optional and the instance is shared");
        Resources.Load<ItemData>("Items/Missing").Should().BeNull();
        Resources.Load<WeaponData>("Items/Sword.asset").Should().BeNull("a wrong type resolves to null");
    }

    [Fact]
    public void Resources_LoadAll_FindsEveryAssetUnderAFolder()
    {
        using TempAssets assets = NewProject(out string root);
        ScriptableObjectRegistry.Register(typeof(ItemData));

        ScriptableObjectAsset.Create<ItemData>("Items/A.asset", root);
        ScriptableObjectAsset.Create<ItemData>("Items/Deep/B.asset", root);
        ScriptableObjectAsset.Create<ItemData>("Other/C.asset", root);

        ItemData[] items = Resources.LoadAll<ItemData>("Items");

        items.Should().HaveCount(2, "the folder is searched recursively, and siblings stay out");
    }

    [Fact]
    public void Catalog_UsesTheAttribute_ForMenuPathFileNameAndOrder()
    {
        var entries = ScriptableObjectCatalog.ForAssetTypes([typeof(WeaponData), typeof(MeleeData)]);

        entries.Should().Contain(e => e.AssetType == typeof(WeaponData))
            .Which.MenuPath.Should().Be("Items/Weapon");
        entries.Should().Contain(e => e.AssetType == typeof(WeaponData))
            .Which.FileName.Should().Be("NewWeapon");
        entries.Should().Contain(e => e.AssetType == typeof(MeleeData))
            .Which.MenuPath.Should().Be("Melee Data", "without an attribute the class name is split into words");

        ScriptableObjectCatalog.Find("Items/Weapon", [typeof(WeaponData)]).Should().NotBeNull();
        ScriptableObjectCatalog.Find("Nope", [typeof(WeaponData)]).Should().BeNull();
    }

    [Fact]
    public void Catalog_SortsByMenuPathThenOrderThenName()
    {
        var entries = ScriptableObjectCatalog.ForAssetTypes([typeof(MeleeData), typeof(WeaponData)]);

        entries.Should().HaveCount(6, "built-in AudioMixer, AudioRandomContainer, RenderTexture, and TerrainData assets are offered in every project");
        entries.Select(entry => entry.AssetType).Should().Contain(
        [
            typeof(Overcore.Audio.AudioMixer),
            typeof(Overcore.Audio.AudioRandomContainer),
            typeof(WeaponData),
            typeof(MeleeData),
            typeof(Overcore.Rendering.RenderTexture),
            typeof(Overcore.Terrain.TerrainData)
        ]);
        entries[0].AssetType.Should().Be(typeof(Overcore.Audio.AudioMixer), "'Audio/Audio Mixer' sorts first");
        entries[1].AssetType.Should().Be(typeof(Overcore.Audio.AudioRandomContainer), "then 'Audio/Audio Random Container'");
        entries[2].AssetType.Should().Be(typeof(WeaponData), "then 'Items/Weapon'");
        entries[3].AssetType.Should().Be(typeof(MeleeData), "then 'Melee Data'");
        entries[4].AssetType.Should().Be(typeof(Overcore.Rendering.RenderTexture), "then 'Rendering/Render Texture'");
        entries[5].AssetType.Should().Be(typeof(Overcore.Terrain.TerrainData), "then 'Terrain/Terrain Data'");
    }
}
