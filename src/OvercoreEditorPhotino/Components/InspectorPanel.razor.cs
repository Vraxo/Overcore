using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Overcore.Components;
using Overcore.Projects;
using Overcore.Scripting;
using OvercoreEditorPhotino;
using OvercoreEditorPhotino.Services;
using OvercoreEditorPhotino.Shared;
using OvercoreEditorSession;
using OvercoreEditorSession.Host;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// Code-behind for <see cref="InspectorPanel"/>: the inspector's edit state and commands.
/// The markup lives in <c>InspectorPanel.razor</c>; this file is the panel's own wiring — its lifecycle, the
/// component and transform edits that are the panel's job, and one-line forwards to the collaborators that
/// hold the rest: <see cref="InspectorFieldEdits"/>, <see cref="InspectorAddMenu"/>,
/// <see cref="InspectorAssetCommands"/>, <see cref="InspectorPrefabOverrides"/> and
/// <see cref="InspectorFormatting"/>.
/// </summary>
public partial class InspectorPanel
{
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private readonly PendingComponentToggles _pendingToggles = new();
    private ElementReference _searchBox;
    private bool _disposed;

    private InspectorFieldEdits? _edits;
    private InspectorAddMenu? _addMenu;
    private InspectorAssetCommands? _assets;
    private InspectorPrefabOverrides? _overrides;
    private InspectorComponentCommands? _commands;

    private InspectorFieldEdits Edits => _edits ??= new InspectorFieldEdits();
    private InspectorAddMenu AddMenu => _addMenu ??= new InspectorAddMenu(Host);
    private InspectorAssetCommands Assets => _assets ??= new InspectorAssetCommands(Host, Edits);
    private InspectorPrefabOverrides Overrides => _overrides ??= new InspectorPrefabOverrides(Host);

    /// <summary>What has been typed into the Add Component search box; the markup binds it directly.</summary>
    private string _search
    {
        get => AddMenu.Query;
        set => AddMenu.Query = value;
    }

    /// <summary>Which object's Overrides dropdown is open (Unity's), or null; the markup reads it directly.</summary>
    private Guid? _overridesFor => Overrides.MenuFor;

    private SceneNodeSnapshot? SelectedNode
    {
        get
        {
            if (Selection.SelectedId is not Guid id || Store.Current is not SceneSnapshot scene)
            {
                return null;
            }

            return scene.Nodes.FirstOrDefault(node => node.Id == id);
        }
    }

    /// <summary>True while a session is running to apply an edit to.</summary>
    private bool CanEdit => Host.State == EditorSessionState.Running;

    // ---- edit tracking, forwarded to the tracker ----

    private string KeyFor(string field) => Edits.KeyFor(field);

    private void Touched(params string[] fields) => Edits.Touched(fields);

    private static string PropertyKey(SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property) =>
        InspectorFieldEdits.PropertyKey(node, component, property);

    private bool ResetState(string key, bool snapshotCanReset) => Edits.ResetState(key, snapshotCanReset);

    /// <summary>The frame of the newest snapshot the panel has, which every edit is made against.</summary>
    private long CurrentFrame => Store.Current?.Frame ?? -1;

    private string DisplayText(string key, PropertySnapshot property) => Edits.DisplayText(key, property);

    private string DisplayAxisText(string key, PropertySnapshot property, int axis) =>
        Edits.DisplayAxisText(key, property, axis);

    private string DisplayTransformText(string key, TransformRow row, int axis) =>
        Edits.DisplayTransformText(key, row, axis);

    private string DisplayChoiceText(string key, PropertySnapshot property) => Edits.DisplayChoiceText(key, property);

    private bool DisplayIsOn(string key, PropertySnapshot property) => Edits.DisplayIsOn(key, property);

    private string DisplayHex(string key, PropertySnapshot property) => Edits.DisplayHex(key, property);

    /// <summary>
    /// Notes that a reset edit has run on the render thread, so snapshots from before it stop overriding the
    /// button. Runs on the render thread; the panel is marshalled back to the renderer.
    /// </summary>
    private void AcknowledgeReset(string key, long revision, long frame)
    {
        _ = InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            Edits.Acknowledge(key, revision, frame, Store.Current?.Frame);

            // The render that follows shows what the engine now holds, without the user's guess standing in
            // front of it: the arrow and the field both come from the snapshot again.
            StateHasChanged();
        });
    }

    // ---- formatting, forwarded to the static helpers ----

    private static string Format(float value) => InspectorFormatting.Format(value);

    private static string DisplayName(string name) => InspectorFormatting.DisplayName(name);

    private static string IconClass(string typeName) => InspectorFormatting.IconClass(typeName);

    private static string IconClass(Type componentType) => InspectorFormatting.IconClass(componentType);

    private static string IconColorClass(string typeName) => InspectorFormatting.IconColorClass(typeName);

    private static string IconColorClass(Type componentType) => InspectorFormatting.IconColorClass(componentType);

    private static string RangeText(float? bound) => InspectorFormatting.RangeText(bound);

    // ---- the add-component menu ----

    private string AddTitle => CanEdit
        ? "Add a component to this object"
        : "No render session is running";

    private bool IsAddMenuOpen(Guid objectId) => AddMenu.IsOpen(objectId, CanEdit);

    private void ToggleAddMenu(Guid objectId)
    {
        if (IsAddMenuOpen(objectId))
        {
            CloseAddMenu();
            return;
        }

        if (!CanEdit)
        {
            return;
        }

        AddMenu.Open(objectId);
    }

    private void CloseAddMenu() => AddMenu.Close();

    private void Search(string? text) => AddMenu.Query = text ?? string.Empty;

    private IReadOnlyList<ComponentCatalog.Entry> Matches(SceneNodeSnapshot node) => AddMenu.Matches(node);

    private bool CanAddScript() => AddMenu.CanAddScript(CanEdit);

    private string ScriptLabel(string query, string? scriptName, ScriptKind kind) =>
        AddMenu.ScriptLabel(query, scriptName, kind);

    private string ScriptTitle(string query, string? scriptName, ScriptKind kind) =>
        AddMenu.ScriptTitle(query, scriptName, kind);

    /// <summary>True when the named section is folded shut. The key is the object and the component type.</summary>
    private bool IsCollapsed(string key) => _collapsed.Contains(key);

    /// <summary>Folds or unfolds a section, the way a Unity foldout header does.</summary>
    private void ToggleSection(string key)
    {
        if (!_collapsed.Remove(key))
        {
            _collapsed.Add(key);
        }
    }

    /// <summary>
    /// A number field lost the focus: the drag is over, so the next edit starts its own undo step, and the field
    /// is rebuilt from the snapshot — which is what puts a refused value back to what the engine holds.
    /// </summary>
    private void Blurred(string field)
    {
        Host.EndLiveEdit();
        Touched(field);
    }

    /// <summary>Ends a drag without rebuilding: a keystroke means the next typed value is its own step.</summary>
    private void EndLiveEdit() => Host.EndLiveEdit();

    /// <summary>
    /// Enter takes the first match, or the Lua script suggestion when nothing matched — the first row, which is what
    /// the menu shows; Escape closes.
    /// </summary>
    private void OnSearchKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            CloseAddMenu();
            return;
        }

        if (e.Key != "Enter" || SelectedNode is not { } node || !IsAddMenuOpen(node.Id))
        {
            return;
        }

        IReadOnlyList<ComponentCatalog.Entry> matches = Matches(node);

        if (matches.Count > 0)
        {
            AddComponent(node, matches[0]);
        }
        else if (CanAddScript() && ScriptTemplate.Normalize(_search) is not null)
        {
            AddScript(node, ScriptKind.Lua);
        }
    }

    private void AddScript(SceneNodeSnapshot node, ScriptKind kind)
    {
        if (ScriptTemplate.Normalize(_search) is not { } name)
        {
            return;
        }

        CloseAddMenu();

        if (kind == ScriptKind.CSharp)
        {
            Host.AddCSharpScript(node.Id, name);
        }
        else
        {
            Host.AddScript(node.Id, name);
        }
    }

    private void AddComponent(SceneNodeSnapshot node, ComponentCatalog.Entry entry)
    {
        CloseAddMenu();
        Host.AddComponent(node.Id, entry.DisplayName);
    }

    private void Rename(SceneNodeSnapshot node, string? name)
    {
        if (name is null || String.Equals(name, node.Name, StringComparison.Ordinal))
        {
            return;
        }

        Host.RenameObject(node.Id, name);
        Touched(node.Id.ToString() + ":name");
    }

    /// <summary>Takes the focus once the box is on screen: an inline menu cannot use the autofocus attribute.</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!AddMenu.TakeFocusRequest())
        {
            return;
        }

        try
        {
            await _searchBox.FocusAsync();
        }
        catch (Exception exception) when (exception is InvalidOperationException or JSDisconnectedException)
        {
            // No element to focus and no browser to focus it in; the menu still works with the mouse.
        }
    }

    // ---- data assets, forwarded to the asset editor ----

    private static readonly IReadOnlyList<string> Vector4Axes = ["X", "Y", "Z", "W"];

    private static string AssetKey(ScriptableObjectSnapshot asset) => InspectorAssetCommands.AssetKey(asset);

    private void RenameAsset(ScriptableObjectSnapshot asset, string? name) => Assets.Rename(asset, name);

    private void SaveAsset(ScriptableObjectSnapshot asset) => Assets.Save(asset);

    private void CloseAsset() => Assets.Close();

    private void OnAssetPropertyChanged(ScriptableObjectSnapshot asset, PropertySnapshot property, string? text) =>
        Assets.OnPropertyChanged(asset, property, text);

    private void OnAssetPropertyChangedLive(ScriptableObjectSnapshot asset, PropertySnapshot property, string? text) =>
        Assets.OnPropertyChangedLive(asset, property, text);

    private void OnAssetVectorChangedLive(
        ScriptableObjectSnapshot asset, PropertySnapshot property, int axis, string? text) =>
        Assets.OnVectorChangedLive(asset, property, axis, text);

    private void OnAssetColourChanged(ScriptableObjectSnapshot asset, PropertySnapshot property, string? hex) =>
        Assets.OnColourChanged(asset, property, hex);

    private void ResetAssetProperty(ScriptableObjectSnapshot asset, PropertySnapshot property) =>
        Assets.ResetProperty(asset, property);

    // ---- prefab overrides, forwarded to the override commands ----

    private static bool IsOverridden(SceneNodeSnapshot node, string propertyPath) =>
        InspectorPrefabOverrides.IsOverridden(node, propertyPath);

    private void ToggleOverridesMenu(SceneNodeSnapshot node) => Overrides.ToggleMenu(node);

    private void CloseOverridesMenu() => Overrides.CloseMenu();

    private void RevertOverride(SceneNodeSnapshot node, PrefabOverrideSnapshot entry) => Overrides.Revert(node, entry);

    private void ApplyOverride(SceneNodeSnapshot node, PrefabOverrideSnapshot entry) => Overrides.Apply(node, entry);

    private void RevertAllOverrides(SceneNodeSnapshot node) => Overrides.RevertAll(node);

    private void ApplyAllOverrides(SceneNodeSnapshot node) => Overrides.ApplyAll(node);

    // ---- component and transform edits ----

    private InspectorComponentCommands Commands => _commands ??= new InspectorComponentCommands(Host, Edits);

    private void ResetProperty(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property) =>
        Commands.ResetProperty(node, component, property, CurrentFrame, AcknowledgeReset);

    private void ResetTransform(Guid objectId, TransformRow row) =>
        Commands.ResetTransform(objectId, row, CurrentFrame, AcknowledgeReset);

    private void OnTransformChanged(SceneNodeSnapshot node, TransformRow row, int axis, string? text) =>
        Commands.OnTransformChanged(node, row, axis, text, CurrentFrame, AcknowledgeReset);

    private void OnPropertyChanged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, string? text) =>
        Commands.OnPropertyChanged(node, component, property, text, CurrentFrame, AcknowledgeReset);

    private void OnPropertyDragged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, string? text) =>
        Commands.OnPropertyDragged(node, component, property, text, CurrentFrame, AcknowledgeReset);

    private void OnVectorChanged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, int axis, string? text) =>
        Commands.OnVectorChanged(node, component, property, axis, text, CurrentFrame, AcknowledgeReset);

    private void OnColourChanged(
        SceneNodeSnapshot node, ComponentSnapshot component, PropertySnapshot property, string? hex) =>
        Commands.OnColourChanged(node, component, property, hex, CurrentFrame, AcknowledgeReset);

    /// <summary>
    /// The header checkbox: show the user's choice immediately, then use the first snapshot made after the
    /// command completed. This prevents an older snapshot from briefly undoing the click on screen.
    /// </summary>
    /// <param name="node">The object that owns the component.</param>
    /// <param name="component">The component.</param>
    /// <param name="enabled">Where the checkbox went.</param>
    private void SetComponentEnabled(SceneNodeSnapshot node, ComponentSnapshot component, bool enabled)
    {
        long revision = _pendingToggles.Begin(node.Id, component.TypeName, enabled);
        if (!Host.SetComponentEnabled(node.Id, component.TypeName, enabled, frame =>
        {
            _ = InvokeAsync(() =>
            {
                if (_disposed)
                {
                    return;
                }
                _pendingToggles.Acknowledge(node.Id, component.TypeName, revision, frame);
                if (Store.Current is { } snapshot)
                {
                    _pendingToggles.Reconcile(snapshot.Frame);
                }
                StateHasChanged();
            });
        }))
        {
            _pendingToggles.Cancel(node.Id, component.TypeName, revision);
            // Force the browser's changed checkbox back to the unchanged snapshot if enqueueing failed.
            Touched(node.Id.ToString() + ":" + component.TypeName + ":enabled");
        }
    }

    protected override void OnInitialized()
    {
        Store.Changed += OnSceneChanged;
        Selection.Changed += OnSceneChanged;
    }

    private void OnSceneChanged()
    {
        _ = InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            // Selecting an object in the hierarchy or the viewport closes the asset the inspector has open,
            // the way picking a GameObject does in Unity.
            if (Selection.SelectedId is not null && Host.SelectedAssetPath is not null)
            {
                Host.SelectAsset(null);
            }

            if (Store.Current is { } snapshot)
            {
                _pendingToggles.Reconcile(snapshot.Frame);
                Edits.Reconcile(snapshot.Frame);
            }
            StateHasChanged();
        });
    }

    public void Dispose()
    {
        _disposed = true;
        Store.Changed -= OnSceneChanged;
        Selection.Changed -= OnSceneChanged;
    }
}
