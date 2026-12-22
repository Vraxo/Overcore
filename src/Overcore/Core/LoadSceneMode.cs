namespace Overcore.Core;

/// <summary>How <see cref="SceneManager.LoadSceneAsync(string, LoadSceneMode, CancellationToken)"/>
/// opens a scene: replacing the active world or adding to it.</summary>
public enum LoadSceneMode
{
    /// <summary>Close the currently active scene and its objects before opening the new one.</summary>
    Single,

    /// <summary>Keep every open scene and add the new one on top; it ticks and renders alongside them.</summary>
    Additive
}
