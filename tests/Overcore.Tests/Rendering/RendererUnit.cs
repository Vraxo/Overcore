namespace Overcore.Tests.Rendering;

/// <summary>
/// The scene renderers were split into single-responsibility files (shaders, pipelines, render pass, …), but the
/// source-inspection tests pin behaviour against "the renderer's source" as a whole. This reads every file of a
/// renderer unit, so a behaviour can move between the unit's files without the test losing track of it.
/// </summary>
internal static class RendererUnit
{
    /// <summary>The Veldrid renderer: every <c>SceneRenderer*.cs</c> file in the rendering directory.</summary>
    internal static string Veldrid(string root) =>
        ReadAll(Path.Combine(root, "src", "Overcore", "Rendering"), "SceneRenderer*.cs");

    /// <summary>The OpenTK renderer: every <c>OpenGLScene*.cs</c> file, the extracted program included.</summary>
    internal static string OpenGl(string root) =>
        ReadAll(Path.Combine(root, "src", "Overcore", "Rendering", "OpenTK"), "OpenGLScene*.cs");

    private static string ReadAll(string directory, string pattern) =>
        string.Join('\n', Directory.GetFiles(directory, pattern)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(File.ReadAllText));
}
