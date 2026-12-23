using Overcore.Attributes;
using Overcore.Core;
using System.Numerics;

namespace Overcore.Components;

/// <summary>
/// The host scene's streaming driver (docs/render-pipeline.md §4.7): one per world, it supplies the focus point
/// and the per-frame load/unload budgets the scene's streaming step spends on that scene's
/// <see cref="StreamingCell"/>s. Cells without a manager in their scene are inert.
/// </summary>
/// <remarks>
/// The step runs after <c>LateUpdate</c> in started scenes only, so editing a host scene never opens or closes
/// additive fragments under the author. Disabling the manager (or its object) pauses streaming with loaded
/// scenes left as they are. When several managers are active in one scene, the first in scene order drives it —
/// the same first-enabled-wins rule <c>Volume</c> and <c>Shadows</c> use at scene scope.
/// </remarks>
public sealed class StreamingManager : Component
{
    /// <summary>The object the cells measure their distances from (usually the player). Null means the scene's
    /// main camera.</summary>
    public GameObject? Focus { get; set; }

    /// <summary>How many cells may *start* loading per frame, nearest first. Loads are async, so this budgets
    /// the arrival spike, not the waiting. 0 pauses new loads. Default 1.</summary>
    [Range(0f, 64f, 1f)]
    public int MaxLoadsPerFrame { get; set; } = 1;

    /// <summary>How many loaded cells may unload per frame, farthest first. Unloads are synchronous scene
    /// teardowns, so the budget is what keeps a teleport from hitching. 0 keeps every loaded scene. Default 1.</summary>
    [Range(0f, 64f, 1f)]
    public int MaxUnloadsPerFrame { get; set; } = 1;

    /// <summary>Test seam: replaces the Addressables loader the step hands to cells. Internal, never serialized.</summary>
    internal Func<string, CancellationToken, Task<IDisposable?>>? SceneLoaderOverride { get; set; }

    internal int EffectiveMaxLoadsPerFrame => Math.Max(0, MaxLoadsPerFrame);
    internal int EffectiveMaxUnloadsPerFrame => Math.Max(0, MaxUnloadsPerFrame);
    internal Func<string, CancellationToken, Task<IDisposable?>> Loader =>
        SceneLoaderOverride ?? StreamingCell.LoadSceneWithAddressablesAsync;

    /// <summary>The focus point for a step: <see cref="Focus"/> when assigned and alive, else the scene's main
    /// camera. False when neither exists — the step then leaves every cell exactly as it is.</summary>
    internal bool TryGetFocusPosition(Scene scene, out Vector3 position)
    {
        GameObject? focusObject = Focus is { IsDestroyed: false }
            ? Focus
            : scene.MainCamera?.GameObject;

        if (focusObject is null)
        {
            position = default;
            return false;
        }

        position = focusObject.Transform.WorldPosition;
        return true;
    }
}
