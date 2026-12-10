using System;
using System.Linq;
using OvercoreEditorSession;
using OvercoreEditorPhotino.Services;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// The Overrides dropdown: which object's menu is open, whether a value has drifted from its prefab source, and
/// the four commands that revert or apply one value or all of them.
/// </summary>
internal sealed class InspectorPrefabOverrides
{
    private readonly EditorHostService _host;
    private Guid? _menuFor;

    public InspectorPrefabOverrides(EditorHostService host) => _host = host;

    /// <summary>The object whose Overrides dropdown is open, or null. The markup reads this directly.</summary>
    public Guid? MenuFor => _menuFor;

    /// <summary>Whether one value of this object has drifted from its prefab source.</summary>
    public static bool IsOverridden(SceneNodeSnapshot node, string propertyPath) =>
        node.Overrides.Any(entry => String.Equals(entry.PropertyPath, propertyPath, StringComparison.Ordinal));

    public void ToggleMenu(SceneNodeSnapshot node) => _menuFor = _menuFor == node.Id ? null : node.Id;

    public void CloseMenu() => _menuFor = null;

    public void Revert(SceneNodeSnapshot node, PrefabOverrideSnapshot entry)
    {
        CloseMenu();
        _host.RevertOverride(node.Id, entry.PropertyPath);
    }

    public void Apply(SceneNodeSnapshot node, PrefabOverrideSnapshot entry)
    {
        CloseMenu();
        _host.ApplyOverride(node.Id, entry.PropertyPath);
    }

    public void RevertAll(SceneNodeSnapshot node)
    {
        CloseMenu();
        _host.RevertAllOverrides(node.Id, node.Name);
    }

    public void ApplyAll(SceneNodeSnapshot node)
    {
        CloseMenu();
        _host.ApplyAllOverrides(node.Id, node.Name);
    }
}
