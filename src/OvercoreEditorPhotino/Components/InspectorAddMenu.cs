using System;
using System.Collections.Generic;
using System.Linq;
using Overcore.Components;
using Overcore.Scripting;
using OvercoreEditorSession;
using OvercoreEditorPhotino.Services;

namespace OvercoreEditorPhotino.Components;

/// <summary>
/// The Add Component menu: whether it is open, what has been typed into it, which catalog entries and script
/// suggestions the query matches, and what each suggestion promises before it is taken.
/// </summary>
internal sealed class InspectorAddMenu
{
    private readonly EditorHostService _host;
    private string _search = string.Empty;
    private bool _focusPending;

    public InspectorAddMenu(EditorHostService host) => _host = host;

    /// <summary>The object whose menu is open, or null.</summary>
    public Guid? OpenFor { get; private set; }

    /// <summary>What has been typed into the search box. The markup binds this directly.</summary>
    public string Query
    {
        get => _search;
        set => _search = value ?? string.Empty;
    }

    public bool IsOpen(Guid objectId, bool canEdit) => canEdit && OpenFor == objectId;

    /// <summary>Opens the menu on an object with an empty query, and asks for the box to be focused after the render.</summary>
    public void Open(Guid objectId)
    {
        OpenFor = objectId;
        _search = string.Empty;

        // The box does not exist until the menu has rendered, so the focus is taken after the render.
        _focusPending = true;
    }

    public void Close()
    {
        OpenFor = null;
        _search = string.Empty;
        _focusPending = false;
    }

    /// <summary>True once, when the last render opened a menu whose box still needs the focus.</summary>
    public bool TakeFocusRequest()
    {
        if (!_focusPending)
        {
            return false;
        }

        _focusPending = false;
        return true;
    }

    /// <summary>The entries this object could take whose name contains the search text.</summary>
    public IReadOnlyList<ComponentCatalog.Entry> Matches(SceneNodeSnapshot node)
    {
        string query = _search.Trim();

        return AddableTypes(node)
            .Where(entry => query.Length == 0 ||
                entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    /// <summary>The catalog entries this object does not have yet: an object holds one of each type.</summary>
    /// <remarks>
    /// The list comes from the host rather than from the catalog: a project's C# scripts are components too, and
    /// they only exist once the session has compiled them.
    /// </remarks>
    public IReadOnlyList<ComponentCatalog.Entry> AddableTypes(SceneNodeSnapshot node) =>
        _host.ComponentTypes
            .Where(entry => !node.Components.Any(component =>
                String.Equals(component.TypeName, entry.ComponentType.Name, StringComparison.Ordinal)))
            .ToArray();

    /// <summary>True when the typed name could become a script the render thread would write into the project.</summary>
    public bool CanAddScript(bool canEdit) => canEdit && _host.HasProject;

    public string ScriptLabel(string query, string? scriptName, ScriptKind kind)
    {
        string language = ScriptTemplate.DisplayName(kind);

        if (scriptName is null)
        {
            return "New " + language + " script: \"" + query + "\"";
        }

        return _host.ScriptExists(scriptName, kind)
            ? "Script: \"" + scriptName + "\" (already in this project)"
            : "New " + language + " script: \"" + scriptName + "\"";
    }

    public string ScriptTitle(string query, string? scriptName, ScriptKind kind)
    {
        if (scriptName is null)
        {
            return $"\"{query}\" cannot name a script: start with a letter or underscore, then use letters, " +
                "digits and underscores.";
        }

        if (!_host.HasProject)
        {
            return "Open a project to create scripts: they live in the project's Scripts folder.";
        }

        string path = ScriptTemplate.RelativePath(scriptName, kind);

        if (_host.ScriptExists(scriptName, kind))
        {
            return "Attach the existing " + path + " to this object.";
        }

        return kind == ScriptKind.CSharp
            ? "Create " + path + ", compile it, and attach the component it declares to this object."
            : "Create " + path + " with an empty start() and update(), then attach it to this object.";
    }
}
