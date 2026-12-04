using Overcore.Components;
using System.Collections.Immutable;

namespace OvercoreEditor.UI.Inspector;

public class ComponentTypeMenuBuilder
{
    public record MenuEntry(string DisplayName, Type ComponentType);

    public delegate void ScriptCreationHandler(string scriptName);

    private readonly List<MenuEntry> _builtInEntries = [];

    public bool IsInEditMode { get; set; }
    public ScriptCreationHandler? ScriptCreator { get; set; }

    public ComponentTypeMenuBuilder()
    {
        RegisterBuiltInComponents();
    }

    private void RegisterBuiltInComponents()
    {
        // Keep the desktop Add Component menu in step with the shared catalog both other front ends use. This
        // menu predates the catalog and cannot reference it (it lives in the editor assembly), so the names and
        // order are mirrored here.
        foreach (ComponentCatalog.Entry entry in ComponentCatalog.BuiltIn)
        {
            Register(entry.DisplayName, entry.ComponentType);
        }
    }

    public void Register(string displayName, Type componentType)
    {
        if (!typeof(Component).IsAssignableFrom(componentType))
        {
            throw new ArgumentException($"Type {componentType.Name} must inherit from Component");
        }

        _builtInEntries.Add(new MenuEntry(displayName, componentType));
    }

    public ImmutableArray<MenuEntry> GetBuiltInEntries()
    {
        return _builtInEntries.ToImmutableArray();
    }
}