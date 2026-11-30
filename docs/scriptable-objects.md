# ScriptableObjects: data assets and the Create menu

Overcore's data-asset layer is Unity's `ScriptableObject` model, reimplemented: a **data asset** is a
plain C# object that lives **outside the scene** — an item, a weapon stat block, a level config, a
dialogue node — stored as a `.asset` YAML file, referenced from scripts and components, and shared by
every reference that points at it. This document is the format and the semantics; the code and tests
follow it.

## The type: `ScriptableObject`

A data asset is a class that inherits `ScriptableObject` (`Overcore/Scripting/ScriptableObject.cs`).
It is deliberately **not** a `Component`: no `GameObject`, no `Transform`, no `Update` — data has no
tick. Public read/write properties are its serialized state, edited in the inspector and read at run
time.

The lifecycle hooks mirror Unity's:

- `OnEnable()` — runs when an instance is created (`CreateInstance`) or loaded from disk.
- `OnValidate()` — runs after the inspector changes a value, or after the asset is loaded.
- `Reset()` — runs when a new asset is created from the Create menu; set the type's defaults here.

Two factory entry points:

- `ScriptableObject.CreateInstance<T>()` — a **transient** instance: no file, no guid. It is data you
  compute and pass around; it is not written anywhere and cannot be referenced from a scene.
- `ScriptableObject.Instantiate(original)` — a **clone** with the original's values but no asset
  identity: per-instance tweaks without touching the shared file. Clones are what
  `GameObject`-style copy-on-write means for data.

## Asset identity: the `.asset` file and its `.meta` sidecar

A data asset is one file, one object:

```
Items/IronSword.asset
Items/IronSword.asset.meta   ←  guid: 3f2b1c4e5d6a7b8c9d0e1f2a3b4c5d6e
```

The sidecar is the same `AssetMeta` mechanism prefabs use (see [Prefabs](prefabs.md)): a 32-character
guid, created once, stable across renames and moves. The handle type is `ScriptableObjectAsset`
(`Overcore/Scenes/ScriptableObjectAsset.cs`) — the counterpart of `PrefabAsset`.

### The file format

An `.asset` file is readable YAML, in the same spirit as scenes and prefabs — **defaults are omitted**,
`[HideInInspector]` properties are never written, `LayerMask` is a number, references are links:

```yaml
Type: ItemData        # the class name — what the registry resolves it back to
Name: IronSword
Properties:
  Damage: 33          # a non-default value
  Description: Heavy. # a non-default value
  Layers: 7           # a LayerMask as a plain number
  SpawnOffset: [0.5, 0, 0]
  UpgradeTo:          # a reference to another data asset
    Asset: 9a1c…      # the target's guid
    Path: Items/SteelSword.asset
    Type: ItemData
```

`Type:` names the class (not a namespace-qualified name) and is resolved through
`ScriptableObjectRegistry` — the same "name a type by class name" rule scenes use for components.
`Name:` is the display name, Unity's `Object.name`; it is the file name without extension unless the
author changed it in the inspector. A property equal to the type's default is not written at all, so a
file that holds only defaults is just `Type` and `Name` — small, and diff-friendly.

### References between assets

A property typed as a concrete `ScriptableObject` subclass (or as `ScriptableObjectAsset`) is a
**data-asset reference**. It serializes as the `{Asset, Path, Type}` link above and resolves, on load,
to the **shared instance** of the target — the same object every other reference to that file sees.
Reference graphs may be **cyclic** (A points at B and B points at A): the loader registers each
instance in the cache as soon as it is constructed, before its own references resolve, so a cycle
comes back to the partially-initialized instance rather than recursing.

What an asset **cannot** reference: scene objects. An asset is not in a scene, so a
`GameObject`/`Transform`/`Component` property on a data asset is skipped on save with a logged
warning rather than written as a dangling link.

## Loading: shared instances, `Resources`, and clones

`ScriptableObjectAsset.Load()` returns the **shared** instance — cached by guid, so every reference to
the same file resolves to one object, the way Unity's asset database hands out one instance per
asset. `Load<T>()` type-checks; `Instantiate()` returns a **clone** for per-instance use
(`MemberwiseClone` — value copies, not a new link).

Scripts read assets without holding a handle through `Resources`
(`Overcore/Scenes/Resources.cs`), Unity's `Resources` folder API, pointed at the project instead of a
`Resources/` folder:

```csharp
ItemData sword = Resources.Load<ItemData>("Items/IronSword");   // extension optional
ItemData[] items = Resources.LoadAll<ItemData>("Items");        // recursive
```

Loading an asset whose `Type:` names an unregistered class fails with a logged error and a null
result — a missing registration is a visible failure, not a silent null.

### Where the registry is filled

- **Editor (both front ends):** the project's `Scripts/` folder is compiled with Roslyn
  (`ProjectScriptCompiler`), which reports the concrete `ScriptableObject` subclasses it found;
  `ScriptManager` (desktop editor) and the web session (`EditorSession.LoadProjectScripts`) register
  them in `ScriptableObjectRegistry` and offer them in the Create menu.
- **Runtime:** the published `GameScripts.dll` is scanned for the same types on startup
  (`Engine.LoadRuntimeScripts`, `RuntimeGame.LoadGameScripts`).

## What the editor does with it

- **Create menu** (content browser: right-click a folder → *Create*, or the desktop editor's browser
  context menu): one row per `[CreateAssetMenu]`-marked type, in menu order. A type without the
  attribute still appears, named by its split class name (`MeleeData` → "Melee Data"), file name
  `New<ClassName>`; the attribute controls the path (`menuName`), the starting file name
  (`fileName`) and the order. Creation writes `<Name>.asset` (then `<Name> 1.asset`, …) with the
  type's `Reset()` defaults, and the new asset opens in the inspector.
- **Inspector:** double-clicking (or right-click → *Edit in Inspector*) a `.asset` tile opens the
  asset: its name, its type section with every editable property — the same property bridge
  components use, so `[Range]` sliders, `[ColorUsage]` swatches, enums as dropdowns and asset
  references as pickers all work — plus **Save** (write the live values back to the file) and
  **Close**. Editing is undoable in the web editor; picking a scene object or the viewport closes the
  asset again.
- **Drag & drop:** a `.asset` tile drags onto any inspector slot of a compatible reference type, in
  both front ends.

### The `[CreateAssetMenu]` attribute

```csharp
[CreateAssetMenu("Items/Weapon", "NewWeapon", 1)]   // menuName, fileName, order
public class WeaponData : ScriptableObject { }
```

`menuName` is the Create-menu path (folders included), `fileName` the starting file name without
extension, and `order` the sort key among entries sharing a folder. All are optional.

## Honest gaps — what this is not yet

- **Auto-save.** The inspector edits the live instance; the file is rewritten only by **Save** (or
  when a script writes it). Unity keeps asset files current on every edit. Close the editor without
  saving and the in-memory edits are gone.
- **Asset previews.** `.asset` tiles show a generic glyph; there is no per-type icon or
  metadata-driven thumbnail, and no asset thumbnail system beyond scenes.
- **Undo for the file itself.** Undo reverts the in-memory value (web editor); it does not rewrite
  the `.asset` file, and the desktop editor's asset edits are not on the undo stack at all.
- **Sub-asset members.** One class per file. Unity's "multiple asset types in one file" (with
  sub-asset guids) is not modeled.
- **Versioning/migration.** A changed property layout loads what it can and warns per property;
  there is no `m_Script`-style versioned migration path for a renamed type.
- **Play-mode writes.** Edits made while Play mode runs are applied to the shared instance and, if
  saved, to the file — there is no edit/play isolation for assets.
