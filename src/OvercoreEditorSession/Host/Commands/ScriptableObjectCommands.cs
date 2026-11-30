using Overcore.Components;
using Overcore.Core;
using Overcore.Serialization;

namespace OvercoreEditorSession.Host;

/// <summary>
/// Creates a new <c>.asset</c> file holding a default instance of a data-asset type, as the Content
/// Browser's Create menu sends.
/// </summary>
/// <param name="MenuPath">The Create-menu path, e.g. <c>"Items/Weapon"</c>.</param>
/// <param name="RelativePath">Where the asset goes, project-relative, e.g. <c>"Items/NewWeapon.asset"</c>.</param>
public sealed class CreateScriptableObjectCommand(string menuPath, string relativePath) : IEditorCommand
{
    /// <inheritdoc />
    public string Describe => $"create {menuPath}";

    /// <inheritdoc />
    public string? Execute(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ProjectRoot is null)
        {
            return $"[editor] could not {Describe}: no project is open.";
        }

        Type? assetType = ScriptableObjectCatalog.ForAssetTypes(ScriptableObjectRegistry.AllTypes)
            .FirstOrDefault(entry => String.Equals(entry.MenuPath, menuPath, StringComparison.Ordinal))
            ?.AssetType;

        if (assetType is null)
        {
            return $"[editor] could not {Describe}: no data asset is named '{menuPath}'.";
        }

        string fullPath = Path.GetFullPath(Path.Combine(context.ProjectRoot, relativePath));
        if (File.Exists(fullPath))
        {
            return $"[editor] could not {Describe}: '{relativePath}' already exists.";
        }

        ScriptableObjectAsset.Create(assetType, relativePath, context.ProjectRoot);
        return $"[editor] created {relativePath} ({assetType.Name}).";
    }
}

/// <summary>
/// Writes one property of one data asset, as the inspector's fields send.
/// </summary>
/// <param name="AssetPath">The project-relative path of the <c>.asset</c> file.</param>
/// <param name="PropertyName">The property's name.</param>
/// <param name="Text">The new value, in the inspector's text format.</param>
public sealed class SetScriptableObjectPropertyCommand(
    string assetPath,
    string propertyName,
    string text) : IUndoableCommand
{
    private string _text = text;
    private string? _before;
    private string? _after;
    private bool _recorded;

    /// <summary>The value to write. The UI thread swaps this while a drag feeds the same command again.</summary>
    public string Text
    {
        get => Volatile.Read(ref _text);
        set => Volatile.Write(ref _text, value ?? string.Empty);
    }

    /// <inheritdoc />
    public string Describe => $"set {assetPath}.{propertyName}";

    /// <inheritdoc />
    public string? Execute(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (LoadAsset(context) is not { } asset)
        {
            return $"[editor] could not {Describe}: the asset is gone.";
        }

        if (!ScriptableObjectProperties.TryReadText(asset, propertyName, out string before))
        {
            return $"[editor] could not {Describe}: no such property.";
        }

        if (!ScriptableObjectProperties.TryApply(asset, propertyName, Text, out string? error))
        {
            return $"[editor] could not {Describe}: {error}";
        }

        ScriptableObjectProperties.TryReadText(asset, propertyName, out string after);

        if (String.Equals(before, after, StringComparison.Ordinal))
        {
            return null;
        }

        bool first = !_recorded;
        if (first)
        {
            _before = before;
            _recorded = true;
            context.History.Record(this);
        }

        _after = after;
        return first ? $"[editor] {assetPath}.{propertyName} = {after}" : null;
    }

    /// <inheritdoc />
    public string? Undo(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Apply(context, _before, "restored");
    }

    /// <inheritdoc />
    public string? Redo(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Apply(context, _after, "set");
    }

    private string? Apply(EditorCommandContext context, string? value, string verb)
    {
        if (value is null || LoadAsset(context) is not { } asset)
        {
            return null;
        }

        if (!ScriptableObjectProperties.TryApply(asset, propertyName, value, out string? error))
        {
            return $"[editor] could not {verb} {Describe}: {error}";
        }

        return $"[editor] {verb} {assetPath}.{propertyName} = {value}";
    }

    private ScriptableObject? LoadAsset(EditorCommandContext context)
    {
        ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(assetPath, context.ProjectRoot);
        return handle.Load();
    }
}

/// <summary>
/// Writes a data asset's live values back to its file, as the inspector's Save button sends.
/// </summary>
/// <param name="AssetPath">The project-relative path of the <c>.asset</c> file.</param>
public sealed class SaveScriptableObjectCommand(string assetPath) : IEditorCommand
{
    /// <inheritdoc />
    public string Describe => $"save {assetPath}";

    /// <inheritdoc />
    public string? Execute(EditorCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ProjectRoot is null)
        {
            return $"[editor] could not {Describe}: no project is open.";
        }

        ScriptableObjectAsset handle = ScriptableObjectAsset.FromPath(assetPath, context.ProjectRoot);
        if (handle.Load() is not { } asset)
        {
            return $"[editor] could not {Describe}: the asset is gone.";
        }

        string fullPath = Path.GetFullPath(Path.Combine(context.ProjectRoot, assetPath));
        new ScriptableObjectSerializer().Save(asset, fullPath);

        return $"[editor] saved {assetPath}.";
    }
}
