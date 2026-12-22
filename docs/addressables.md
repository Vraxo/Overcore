# Addressables: content delivery, streamed bundles & additive scenes

> **Status: runtime + builder + editor implemented.** `AssetDependencyGraph`, `AddressablesBuilder`,
> `CHPK` v2 bundles, `AddressCatalog`, `AssetService`/`AssetHandle<T>`, `SceneManager.LoadSceneAsync`
> with additive scenes, and the ImGui **Window > Addressables...** panel are in place.

Overcore had the legs of asset delivery and no load-bearing system: `.meta` guids, YAML scene/prefab/data-asset
references, `Resources.Load`, and a flat `CHPK` packer that shipped an entire project as one `Assets.pak`.
This layer is the missing half — Unity's Addressables + asset bundle dependency graph + additive scene
loading, built on the guids and YAML we already own.

## 1. The mapping

| Unity | Overcore |
| :--- | :--- |
| Addressable address / label / group | `AddressablesConfig` in `.addressables.yaml`; any asset is also addressable by path |
| `AssetDatabase.GetDependencies` | `AssetDependencyGraph.Build` — pure static scan of `.meta` guids, YAML references, glTF/Sprite JSON URIs |
| `BuildPipeline.BuildAssetBundles` | `AddressablesBuilder.Build` — deterministic, content-addressed `CHPK` v2 bundles + `content_catalog.yaml` |
| `AssetBundle` + dependency graph | `CHPK` version 2 with bundle name, dependency list, per-entry SHA-256 prefixes, optional Deflate |
| `AsyncOperationHandle<T>` / `Release` | `AssetHandle<T>` (`await`, `IDisposable`, ref-counted) and `SceneHandle` (releasing unloads the scene) |
| `Addressables.LoadSceneAsync(..., Additive)` | `SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive)` and `AssetService.LoadSceneAsync` |
| Addressables Simulation Mode | `AssetService.Initialize(projectRoot)` with no catalog: resolves loose files, `.addressables.yaml` and `.meta` guids |
| Addressables window | **Window > Addressables...** (`AddressablesPanel`) |

## 2. Addresses and `.addressables.yaml`

An address is a normalized, case-insensitive key (`Enemies/Goblin`, `Items/Sword`). Explicit entries add
short names, labels and bundle groups; **entries are optional** — every asset is already addressable by its
project-relative path (`Assets/Prefabs/Goblin.prefab`, extension optional) and by its `.meta` guid.
That is deliberately friendlier than Unity, where an unregistered asset has no address at all.

```yaml
Groups:
- Name: Characters
  Entries:
  - Address: Enemies/Goblin
    Path: Assets/Prefabs/Goblin.prefab
    Labels:
    - Enemy
- Name: Data
  Entries:
  - Address: Items/Sword
    Path: Assets/Data/ItemData.asset
    Labels:
    - Item
```

When no entry names a group, the group is derived from the asset's folder (`Assets/Prefabs/...` → `Prefabs`,
`Assets/Textures/...` → `Textures`), so a project gets useful bundle boundaries without authoring anything.

## 3. The dependency graph

`AssetDependencyGraph.Build(root)` is a pure function over a project folder:

1. Index every file under the root and build a guid→path map from `<file>.meta` sidecars, falling back to
   `AssetMeta.StableFromPath` for assets without sidecars (the same guid `GetOrCreate` would produce).
2. For YAML-shaped assets (`.yaml`, `.prefab`, `.asset`, `.mixer`, `.behavior`, `.inputactions`,
   animation/avatar files), scan `Asset:`, `Prefab:`, `Path:`, `Texture:`, `Font:`, `SourcePath:` and
   related keys for 32-hex guids and project-relative paths. Also scan `asset:<guid>` / `prefab:<guid>`
   tokens.
3. For `.gltf`, resolve relative `"uri"` values (embedded `data:` and remote URLs are ignored); for
   `.json` sprite sidecars, resolve `"texture"`.
4. Report unresolved guids/paths and dependency cycles as warnings, and expose `GetDependencies` and
   `GetClosure`.

Because the walker is deterministic and headless, the editor panel, the build pipeline and unit tests all
see the exact same graph.

## 4. Bundles and the content catalog

`AddressablesBuilder.Build` assigns each asset to exactly one bundle (no duplicated payloads), derives
bundle edges from asset-level dependencies, computes a content hash over each bundle's sorted
`path:guid:size` material, and names the bundle `{group}-{hash12}.pak`. An identical bundle already in
the output directory is skipped, so rebuilds are incremental. Groups over `MaxBundleSizeMb` (64 by
default) split deterministically into numbered bundles.

`CHPK` version 2 keeps the v1 magic and entry index shape so `AssetBundle.Load` reads both versions. A v2
archive adds the bundle name, its dependency names, a 16-hex SHA-256 prefix per entry and per-entry Deflate
when it saves at least 16 bytes on payloads ≥ 256 bytes. `content_catalog.yaml` records each bundle's file
hash, size and dependencies plus each asset's path, guid, address and labels.

When **File > Split Bundles on Build (Addressables)** is enabled, `GameBuilder` emits these bundles and the
catalog instead of a single `Assets.pak`. `RuntimeGame` initializes `AssetService` from that catalog; the
first load of an asset acquires its bundle and transitive dependency bundles, registering them with
`ProjectFiles` so *every existing loader* (`SceneLoader`, `ResourceManager`, `Resources`, `AudioLoader`,
`ScriptableObjectAsset`, `PrefabAsset`) finds streamed assets without modification. Releasing the last
handle to a bundle unregisters and disposes it.

## 5. Handles and lifetime

```csharp
// Short address, path or guid all work; IO runs off-thread and the handle owns the bundle closure.
using AssetHandle<ScriptableObject> weapon = await AssetService.Current!.LoadAssetAsync<ScriptableObject>("Items/Sword");
using AssetHandle<string> yaml = await AssetService.Current.LoadTextAsync("Enemies/Goblin");
using SceneHandle level = await AssetService.Current.LoadSceneAsync("Scenes/Dungeon.yaml", LoadSceneMode.Additive);
// level.Release() unloads the additive scene and releases the bundle holding its YAML.
```

Built-in typed loads: `byte[]`, `string`, `object` (bytes), `PrefabAsset`, `ScriptableObjectAsset`,
`ScriptableObject` subclasses, `IReadOnlyList<GameObject>`/`List<GameObject>`/`GameObject` (prefab
hierarchy), plus `TextAsset`-style custom types via `RegisterLoader<T>((bytes, path) => ...)`.

Handles are reference-counted by cache key. Two loads of the same key return the same cached value and hold
one ref each; disposing a handle decrements its ref and releases its bundle closure only when the last ref
goes. `AssetService.ActiveHandleKeys` and `LoadedBundleRefCounts` feed the editor's **Live Handles &
Bundles** diagnostics — Unity's #1 Addressables footgun (lost or double `Release`) is made visible, and
`using` makes it hard to forget in the first place.

## 6. Additive scenes

`SceneManager` already kept an `_openScenes` list, but `LoadScene` replaced the active scene and `Update`
only ticked it. Now:

- `LoadSceneAsync(scenePath, LoadSceneMode.Single | Additive)` reads the YAML on a thread-pool thread and
  constructs the objects on the caller's thread.
- `LoadSceneFromYamlAsync` lets `AssetService.LoadSceneAsync` open a buffered scene without reading twice.
- `UnloadSceneAsync` wraps the synchronous teardown so state is consistent immediately.
- `GameObjects`, `Lights`, `MainCamera`, `Skybox` and `Fog` aggregate across open scenes, with the active
  scene winning for globals.
- `Update` ticks every started open scene, `Start` starts every open scene, and `Scene.Dispose` detaches
  that scene's fixed-step ticker.
- `DontDestroyOnLoad` continues to carry objects across `Single` loads.

## 7. Where this beats Unity

| Unity Addressables | Overcore |
| :--- | :--- |
| Dependency data gathered by an opaque `AssetDatabase` query | Derived deterministically from `.meta` guids and YAML references in a pure, headless function |
| Addresses must be authored before an asset is loadable | Path and guid addressing work out of the box; short addresses/labels/grouping are opt-in |
| `Release` is manual and easy to leak or double-call | `IDisposable` handles with shared ref counting and live leak diagnostics in the editor |
| Separate Simulation Mode settings that can diverge from the build | The same resolver works against loose files and split bundles; identical catalog format |
| Catalog + handle lifetime are runtime-managed | Content-addressed deterministic bundle names and incremental builds with a diffable YAML catalog |

## 8. Honest gaps — what this is not yet

- **Incremental patch updates / remote catalogs.** Bundles are content-addressed and the catalog records
  hashes, so a delta updater is straightforward, but no download/install/patch service is included.
- **Compression formats beyond Deflate**, bundle encryption, and asset-level encryption are not included.
- **Large-bundle streaming with partial reads.** Every opened bundle is loaded into memory on demand;
  `AssetBundle.Open` still materializes an entry as a `byte[]`.
- **Non-YAML dependencies** are limited to glTF URIs and `.sprite.json` textures; custom loader types that
  reference other assets by private formats need a custom dependency provider.
- **Web editor UI.** The web/Blazor front end initializes `AssetService` for the current project and can
  use all load APIs from scripts, but only the ImGui editor has the Addressables authoring panel so far.
- **Scene-thread affinity.** Load APIs should be called from the scene thread; IO is off-thread but scene
  construction happens on the caller's context. There is no built-in job graph or frame budget scheduler.
