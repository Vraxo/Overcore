namespace Overcore.InputSystem;

/// <summary>Shared editor file operations: project containment, validation, atomic saves, and external-edit detection.</summary>
public static class InputActionAssetFile
{
    public const int MaximumEditorCharacters = 1024 * 1024;

    public static string Resolve(string projectRoot, string path)
    {
        string root = Path.GetFullPath(projectRoot);
        string full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        string relative = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || !full.EndsWith(InputActionAsset.Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an .inputactions file inside the open project.", nameof(path));
        return full;
    }

    public static string Read(string projectRoot, string path)
    {
        string full = Resolve(projectRoot, path);
        if (new FileInfo(full).Length > MaximumEditorCharacters * 4L) throw new IOException("Input asset is too large for the editor.");
        string text = File.ReadAllText(full);
        if (text.Length > MaximumEditorCharacters) throw new IOException("Input asset is too large for the editor.");
        return text;
    }

    /// <summary>Null expectedText creates a new file only. An existing file must still match the text the editor opened.</summary>
    public static string Save(string projectRoot, string path, string yaml, string? expectedText)
    {
        string full = Resolve(projectRoot, path);
        if (yaml.Length > MaximumEditorCharacters) throw new ArgumentException("Input asset is too large for the editor.", nameof(yaml));
        using InputActionAsset asset = InputActionAsset.FromYaml(yaml);
        if (expectedText is null ? File.Exists(full) : !File.Exists(full) || Read(projectRoot, path) != expectedText)
            throw new IOException("The input asset changed on disk. Reload it before saving; no file was overwritten.");
        asset.Save(full);
        return File.ReadAllText(full);
    }

    public static string Create(string projectRoot, string path)
    {
        using InputActionAsset asset = InputActionDefaults.Create(Path.GetFileNameWithoutExtension(path));
        return Save(projectRoot, path, asset.ToYaml(), expectedText: null);
    }
}
